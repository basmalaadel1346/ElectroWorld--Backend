using System.Text;
using Microsoft.Data.SqlClient;

namespace Volt.SchemaScripts;

/// <summary>
/// Writes db/schema: the whole VoltDB as plain CREATE statements, for building an empty
/// database in one go. Every key, default, check and foreign key is declared inside its
/// CREATE TABLE, and tables come in foreign-key order, so the scripts never ALTER anything
/// — they can be pasted into SSMS and run top to bottom.
/// </summary>
public sealed class SchemaScriptWriter
{
    public const string DatabaseName = "VoltDB";

    /// <summary>
    /// The rows the application needs before anyone signs in: inserted by the migrations
    /// (languages, the shop, the tracks, the circuit-lab error catalogue)…
    /// </summary>
    private static readonly string[] ReferenceTables =
    [
        "Assessment.Languages",
        "Gamification.ShopItems",
        "LearningContent.Tracks",
        "Tutoring.CircuitErrorTypes"
    ];

    /// <summary>
    /// …plus the lesson content types, which the original VoltDB already had before the
    /// first migration (so no migration inserts them) and lesson authoring cannot do without.
    /// </summary>
    private static readonly (string Table, string Column, string[] Values)[] OriginalReferenceRows =
    [
        ("LearningContent.ContentTypes", "Name", ["Text", "Image", "TextAndImage"])
    ];

    private readonly SchemaCatalog _catalog;
    private readonly string _sourceLabel;
    private readonly Dictionary<string, List<string>> _referenceData = new(StringComparer.Ordinal);

    public SchemaScriptWriter(SchemaCatalog catalog, string sourceLabel)
    {
        _catalog = catalog;
        _sourceLabel = sourceLabel;
    }

    /// <summary>Reads the reference rows from the migrated database the catalog came from.</summary>
    public async Task LoadReferenceDataAsync(SqlConnection connection, CancellationToken ct = default)
    {
        foreach (var name in ReferenceTables)
        {
            var table = _catalog.Tables.Single(t => $"{t.Schema}.{t.Name}" == name);
            var columns = table.Columns.Where(IsInsertable).ToList();
            var primaryKey = table.Keys.Single(k => k.IsPrimary).Columns.Select(k => SqlText.Quote(k.Column));

            var rows = new List<string>();
            await using (var command = new SqlCommand(
                $"SELECT {string.Join(", ", columns.Select(c => SqlText.Quote(c.Name)))} FROM {table.QuotedName} ORDER BY {string.Join(", ", primaryKey)}",
                connection))
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    rows.Add("(" + string.Join(", ", Enumerable.Range(0, columns.Count).Select(i => SqlText.Literal(reader.GetValue(i)))) + ")");
            }

            if (rows.Count == 0)
                throw new InvalidOperationException($"{name} is empty: build the source database with db/test/run-all.sh before generating.");

            Add(table, InsertStatement(table, columns, rows));
        }

        foreach (var (name, column, values) in OriginalReferenceRows)
        {
            var table = _catalog.Tables.Single(t => $"{t.Schema}.{t.Name}" == name);
            var insert = new StringBuilder()
                .Line($"INSERT INTO {table.QuotedName} ({SqlText.Quote(column)})")
                .Line("VALUES")
                .Line(string.Join(",\n", values.Select(v => $"    ({SqlText.Literal(v)})")) + ";");

            Add(table, insert.ToString());
        }

        void Add(CatalogTable table, string sql)
        {
            if (!_referenceData.TryGetValue(table.Schema, out var list))
                _referenceData[table.Schema] = list = [];
            list.Add(sql);
        }
    }

    public string CreateDatabaseScript() => new StringBuilder()
        .Line(Header("00 — the database", "Creates the empty VoltDB database, when it does not exist yet.",
            "Run this first (or let the all-in-one script do it), then 01 … 05 in order."))
        .Line("USE [master];")
        .Line("GO")
        .Line()
        .Line($"IF DB_ID(N'{DatabaseName}') IS NULL")
        .Line($"    CREATE DATABASE [{DatabaseName}] COLLATE SQL_Latin1_General_CP1_CI_AS;")
        .Line("GO")
        .ToString();

    /// <summary>One file per schema: on its own it refuses to touch a schema that already has tables.</summary>
    public string SchemaScript(string schema, int number)
    {
        var tables = TablesOf(schema);

        return new StringBuilder()
            .Line(Header($"{number:00} — the {schema} schema",
                $"Creates the {schema} schema from nothing: {tables.Count} tables with their keys, defaults, checks and foreign keys, their indexes, and the reference rows the application needs.",
                $"Run 00_CreateDatabase.sql first, then 01 … 05 in order. Tables: {string.Join(", ", tables.Select(t => t.Name))}."))
            .Line($"USE [{DatabaseName}];")
            .Line("GO")
            .Line()
            .Line("SET ANSI_NULLS ON;")
            .Line("SET QUOTED_IDENTIFIER ON;")
            .Line("SET NOCOUNT ON;")
            .Line("GO")
            .Line()
            .Append(Guard([schema]))
            .Append(Body(schema))
            .Line("SET NOEXEC OFF;")
            .Line("GO")
            .ToString();
    }

    /// <summary>Everything in one file, for a single copy-paste into SSMS.</summary>
    public string AllInOneScript()
    {
        var builder = new StringBuilder()
            .Line(Header("VoltDB — the whole database from scratch",
                $"Creates the VoltDB database and all {SchemaCatalog.Schemas.Length} schemas ({string.Join(", ", SchemaCatalog.Schemas)}): {_catalog.Tables.Count} tables, their indexes and the reference rows.",
                "Paste it into SSMS (or run: sqlcmd -S <server> -E -i VoltDB_FromScratch.sql) against a server without a VoltDB, or with an empty one."))
            .Line("USE [master];")
            .Line("GO")
            .Line()
            .Line($"IF DB_ID(N'{DatabaseName}') IS NULL")
            .Line($"    CREATE DATABASE [{DatabaseName}] COLLATE SQL_Latin1_General_CP1_CI_AS;")
            .Line("GO")
            .Line()
            .Line($"USE [{DatabaseName}];")
            .Line("GO")
            .Line()
            .Line("SET ANSI_NULLS ON;")
            .Line("SET QUOTED_IDENTIFIER ON;")
            .Line("SET NOCOUNT ON;")
            .Line("GO")
            .Line()
            .Append(Guard(SchemaCatalog.Schemas));

        foreach (var schema in SchemaCatalog.Schemas)
            builder.Append(Body(schema));

        return builder
            .Line("SET NOEXEC OFF;")
            .Line($"PRINT N'VoltDB is ready: {_catalog.Tables.Count} tables.';")
            .Line("GO")
            .ToString();
    }

    private IReadOnlyList<CatalogTable> TablesOf(string schema) =>
        InForeignKeyOrder(_catalog.Tables.Where(t => t.Schema == schema).ToList());

    private string Body(string schema)
    {
        var builder = new StringBuilder()
            .Line($"/* {new string('=', 74)}")
            .Line($"   {schema}")
            .Line($"   {new string('=', 74)} */")
            .Line()
            .Line($"IF SCHEMA_ID(N'{schema}') IS NULL EXEC(N'CREATE SCHEMA {SqlText.Quote(schema)}');")
            .Line("GO")
            .Line();

        foreach (var table in TablesOf(schema))
        {
            builder.Append(CreateTable(table)).Line("GO").Line();

            if (table.Indexes.Count > 0)
            {
                foreach (var index in table.Indexes)
                    builder.Line(CreateIndex(table, index));
                builder.Line("GO").Line();
            }
        }

        if (_referenceData.TryGetValue(schema, out var inserts))
        {
            builder.Line($"-- Reference rows for {schema}.");
            foreach (var insert in inserts)
                builder.Append(insert).Line("GO").Line();
        }

        return builder.ToString();
    }

    private string CreateTable(CatalogTable table)
    {
        var lines = new List<string>();
        var width = table.Columns.Max(c => SqlText.Quote(c.Name).Length);

        foreach (var c in table.Columns)
        {
            var name = SqlText.Quote(c.Name).PadRight(width);

            if (c.Computed is not null)
            {
                lines.Add($"{name} AS {c.Computed}{(c.IsPersisted ? " PERSISTED" : "")}{(c.IsPersisted && !c.IsNullable ? " NOT NULL" : "")}");
                continue;
            }

            var definition = new StringBuilder($"{name} {c.Type}");
            if (c.Collation is not null)
                definition.Append($" COLLATE {c.Collation}");
            if (c.Identity is not null)
                definition.Append($" IDENTITY({c.Identity})");
            definition.Append(c.IsNullable ? " NULL" : " NOT NULL");
            if (c.Default is not null)
                definition.Append($" CONSTRAINT {SqlText.Quote(DefaultName(table, c))} DEFAULT {c.Default}");

            lines.Add(definition.ToString());
        }

        foreach (var k in table.Keys)
            lines.Add($"CONSTRAINT {SqlText.Quote(k.Name)} {(k.IsPrimary ? "PRIMARY KEY" : "UNIQUE")} {(k.IsClustered ? "CLUSTERED" : "NONCLUSTERED")} ({SchemaCatalog.Keys(k.Columns)})");

        foreach (var f in table.ForeignKeys)
        {
            var line = $"CONSTRAINT {SqlText.Quote(f.Name)} FOREIGN KEY ({string.Join(", ", f.Columns.Select(SqlText.Quote))}) " +
                       $"REFERENCES {SqlText.Quote(f.ReferencedSchema)}.{SqlText.Quote(f.ReferencedTable)} ({string.Join(", ", f.ReferencedColumns.Select(SqlText.Quote))})";
            if (f.OnDelete != "NO_ACTION")
                line += $" ON DELETE {f.OnDelete.Replace('_', ' ')}";
            if (f.OnUpdate != "NO_ACTION")
                line += $" ON UPDATE {f.OnUpdate.Replace('_', ' ')}";
            lines.Add(line);
        }

        foreach (var c in table.Checks)
            lines.Add($"CONSTRAINT {SqlText.Quote(c.Name)} CHECK {c.Definition}");

        return new StringBuilder()
            .Line($"CREATE TABLE {table.QuotedName} (")
            .Line(string.Join(",\n", lines.Select(l => "    " + l)))
            .Line(");")
            .ToString();
    }

    private static string CreateIndex(CatalogTable table, CatalogIndex index) =>
        $"CREATE {(index.IsUnique ? "UNIQUE " : "")}{(index.IsClustered ? "CLUSTERED" : "NONCLUSTERED")} INDEX {SqlText.Quote(index.Name)} " +
        $"ON {table.QuotedName} ({SchemaCatalog.Keys(index.Columns)})" +
        (index.Included.Count == 0 ? "" : $" INCLUDE ({string.Join(", ", index.Included.Select(SqlText.Quote))})") +
        (index.Filter is null ? "" : $" WHERE {index.Filter}") + ";";

    /// <summary>
    /// The old baseline left a few defaults unnamed, so SQL Server made names up (DF__Users__Creat__3B75D760)
    /// that differ in every database. A fresh database gets readable ones instead.
    /// </summary>
    private string DefaultName(CatalogTable table, CatalogColumn column)
    {
        if (!column.DefaultIsSystemNamed)
            return column.DefaultName!;

        var name = $"DF_{table.Name}_{column.Name}";
        var taken = _catalog.Tables.Where(t => t.Schema == table.Schema)
            .SelectMany(t => t.Columns.Where(c => !c.DefaultIsSystemNamed && c.DefaultName is not null).Select(c => c.DefaultName!)
                .Concat(t.Keys.Select(k => k.Name)).Concat(t.Checks.Select(k => k.Name)).Concat(t.ForeignKeys.Select(k => k.Name)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return taken.Contains(name) ? $"{name}_Default" : name;
    }

    /// <summary>
    /// Referenced tables first, so every foreign key can be declared inside its CREATE TABLE.
    /// A cycle would need an ALTER to close, which these scripts promise never to use — so it fails loudly.
    /// </summary>
    private static IReadOnlyList<CatalogTable> InForeignKeyOrder(IReadOnlyList<CatalogTable> tables)
    {
        var byName = tables.ToDictionary(t => $"{t.Schema}.{t.Name}", StringComparer.Ordinal);
        var pending = new SortedDictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var (name, table) in byName)
        {
            pending[name] = table.ForeignKeys
                .Select(f => $"{f.ReferencedSchema}.{f.ReferencedTable}")
                .Where(r => r != name && byName.ContainsKey(r))
                .ToHashSet(StringComparer.Ordinal);

            var elsewhere = table.ForeignKeys.FirstOrDefault(f => f.ReferencedSchema != table.Schema
                && Array.IndexOf(SchemaCatalog.Schemas, f.ReferencedSchema) >= Array.IndexOf(SchemaCatalog.Schemas, table.Schema));
            if (elsewhere is not null)
                throw new InvalidOperationException($"{name}.{elsewhere.Name} references {elsewhere.ReferencedSchema}, which is created later.");
        }

        var ordered = new List<CatalogTable>();
        while (pending.Count > 0)
        {
            var ready = pending.FirstOrDefault(p => p.Value.Count == 0).Key
                ?? throw new InvalidOperationException($"Foreign-key cycle among: {string.Join(", ", pending.Keys)}.");

            ordered.Add(byName[ready]);
            pending.Remove(ready);
            foreach (var dependencies in pending.Values)
                dependencies.Remove(ready);
        }

        return ordered;
    }

    private static bool IsInsertable(CatalogColumn column) =>
        column.Computed is null
        && column.Type != "rowversion"
        // "When was this row written" belongs to the new database, not to the one the rows were read from.
        && !(column.Default is { } d && (d.Contains("date", StringComparison.OrdinalIgnoreCase) || d.Contains("time", StringComparison.OrdinalIgnoreCase)));

    private static string InsertStatement(CatalogTable table, IReadOnlyList<CatalogColumn> columns, IReadOnlyList<string> rows)
    {
        var identity = columns.Any(c => c.Identity is not null);
        var builder = new StringBuilder();

        if (identity)
            builder.Line($"SET IDENTITY_INSERT {table.QuotedName} ON;");

        builder
            .Line($"INSERT INTO {table.QuotedName} ({string.Join(", ", columns.Select(c => SqlText.Quote(c.Name)))})")
            .Line("VALUES")
            .Line(string.Join(",\n", rows.Select(r => "    " + r)) + ";");

        if (identity)
            builder.Line($"SET IDENTITY_INSERT {table.QuotedName} OFF;");

        return builder.ToString();
    }

    /// <summary>
    /// Stops before anything is created when the database already has these tables:
    /// RAISERROR alone does not stop SSMS from running the next batch, NOEXEC does.
    /// </summary>
    private static string Guard(IReadOnlyCollection<string> schemas)
    {
        var list = string.Join(", ", schemas.Select(s => $"N'{s}'"));
        return new StringBuilder()
            .Line("-- Built for an EMPTY database. An existing VoltDB is upgraded with db/migrations instead.")
            .Line($"IF EXISTS (SELECT 1 FROM sys.tables WHERE SCHEMA_NAME(schema_id) IN ({list}))")
            .Line("BEGIN")
            .Line($"    RAISERROR(N'VoltDB already has tables in {string.Join(", ", schemas)}. These scripts build an empty database from scratch; upgrade an existing one with db/migrations. Nothing was changed.', 16, 1);")
            .Line("    SET NOEXEC ON;")
            .Line("END")
            .Line("GO")
            .Line()
            .ToString();
    }

    /// <summary>A comment paragraph at the header's width.</summary>
    private static string Wrap(string text)
    {
        var lines = new List<string>();
        var line = new StringBuilder();

        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > 76)
            {
                lines.Add("   " + line);
                line.Clear();
            }

            line.Append(line.Length == 0 ? word : " " + word);
        }

        if (line.Length > 0)
            lines.Add("   " + line);

        return string.Join("\n", lines);
    }

    private string Header(string title, string what, string how) => new StringBuilder()
        .Line($"/* {new string('=', 76)}")
        .Line($"   {title}")
        .Line($"   {new string('-', 76)}")
        .Line(Wrap(what))
        .Line()
        .Line(Wrap(how))
        .Line()
        .Line("   Plain CREATE statements only: every key, default, check and foreign key")
        .Line("   is declared inside its CREATE TABLE, tables are created in foreign-key")
        .Line("   order, and nothing is ALTERed.")
        .Line()
        .Line(Wrap($"Generated from {_sourceLabel}."))
        .Line("   Do not edit by hand: change the schema with a new migration, then")
        .Line("   regenerate (db/schema/README.md). An integration test compares a database")
        .Line("   built from these scripts with one built by the migrations.")
        .Line($"   {new string('=', 76)} */")
        .ToString();
}
