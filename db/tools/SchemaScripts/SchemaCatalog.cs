using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;

namespace Volt.SchemaScripts;

/// <summary>
/// What a VoltDB database is made of, read from SQL Server's own catalog: tables, columns,
/// keys, foreign keys, checks and indexes — the only kinds of object the migrations create.
///
/// Two jobs share it. The generator writes db/schema from it (a database built by the
/// migrations in, scripts out), and the integration test reads a database built FROM those
/// scripts and compares the two descriptions — so the from-scratch scripts cannot drift
/// from the migrations without a test failing.
/// </summary>
public sealed record SchemaCatalog(IReadOnlyList<CatalogTable> Tables)
{
    /// <summary>The application's schemas, in the order the scripts create them.</summary>
    public static readonly string[] Schemas = ["Users", "LearningContent", "Assessment", "Gamification", "Tutoring"];

    public static async Task<SchemaCatalog> ReadAsync(SqlConnection connection, CancellationToken ct = default)
    {
        var tables = new Dictionary<int, TableBuilder>();

        await ForEachAsync(connection, """
            SELECT t.object_id, s.name, t.name
              FROM sys.tables AS t JOIN sys.schemas AS s ON s.schema_id = t.schema_id
             WHERE t.is_ms_shipped = 0
            """, r => tables[r.GetInt32(0)] = new TableBuilder(r.GetString(1), r.GetString(2)), ct);

        await ForEachAsync(connection, """
            SELECT c.object_id, c.column_id, c.name, TYPE_NAME(c.user_type_id), c.max_length, c.precision, c.scale,
                   c.is_nullable, c.collation_name,
                   ic.seed_value, ic.increment_value,
                   cc.definition, cc.is_persisted,
                   dc.name, dc.definition, dc.is_system_named,
                   DATABASEPROPERTYEX(DB_NAME(), 'Collation')
              FROM sys.columns AS c
              LEFT JOIN sys.identity_columns AS ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
              LEFT JOIN sys.computed_columns AS cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
              LEFT JOIN sys.default_constraints AS dc ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
             ORDER BY c.object_id, c.column_id
            """, r =>
        {
            if (!tables.TryGetValue(r.GetInt32(0), out var table))
                return;

            var collation = r.IsDBNull(8) ? null : r.GetString(8);
            var databaseCollation = r.IsDBNull(16) ? null : Convert.ToString(r.GetValue(16));

            table.Columns.Add(new CatalogColumn(
                Id: r.GetInt32(1),
                Name: r.GetString(2),
                Type: RenderType(r.GetString(3), r.GetInt16(4), r.GetByte(5), r.GetByte(6)),
                IsNullable: r.GetBoolean(7),
                // Only a collation that differs from the database's is part of the design.
                Collation: collation is not null && !string.Equals(collation, databaseCollation, StringComparison.OrdinalIgnoreCase) ? collation : null,
                Identity: r.IsDBNull(9) ? null : $"{Convert.ToInt64(r.GetValue(9))},{Convert.ToInt64(r.GetValue(10))}",
                Computed: r.IsDBNull(11) ? null : r.GetString(11),
                IsPersisted: !r.IsDBNull(12) && r.GetBoolean(12),
                DefaultName: r.IsDBNull(13) ? null : r.GetString(13),
                Default: r.IsDBNull(14) ? null : r.GetString(14),
                DefaultIsSystemNamed: !r.IsDBNull(15) && r.GetBoolean(15)));
        }, ct);

        // Index columns serve keys and plain indexes alike.
        var indexColumns = new Dictionary<(int Table, int Index), List<(string Name, bool Desc, bool Included, int KeyOrdinal, int ColumnOrdinal)>>();
        await ForEachAsync(connection, """
            SELECT ic.object_id, ic.index_id, c.name, ic.is_descending_key, ic.is_included_column, ic.key_ordinal, ic.index_column_id
              FROM sys.index_columns AS ic
              JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            """, r =>
        {
            var key = (r.GetInt32(0), r.GetInt32(1));
            if (!indexColumns.TryGetValue(key, out var list))
                indexColumns[key] = list = [];
            list.Add((r.GetString(2), r.GetBoolean(3), r.GetBoolean(4), r.GetByte(5), r.GetInt32(6)));
        }, ct);

        IReadOnlyList<IndexKey> KeysOf(int table, int index) => indexColumns.TryGetValue((table, index), out var list)
            ? list.Where(c => !c.Included).OrderBy(c => c.KeyOrdinal).Select(c => new IndexKey(c.Name, c.Desc)).ToList()
            : [];

        IReadOnlyList<string> IncludesOf(int table, int index) => indexColumns.TryGetValue((table, index), out var list)
            ? list.Where(c => c.Included).OrderBy(c => c.ColumnOrdinal).Select(c => c.Name).ToList()
            : [];

        await ForEachAsync(connection, """
            SELECT i.object_id, i.index_id, i.name, i.type, i.is_unique, i.is_primary_key, i.is_unique_constraint, i.filter_definition
              FROM sys.indexes AS i
             WHERE i.type IN (1, 2)
            """, r =>
        {
            if (!tables.TryGetValue(r.GetInt32(0), out var table))
                return;

            var (tableId, indexId) = (r.GetInt32(0), r.GetInt32(1));
            var name = r.GetString(2);
            var clustered = r.GetByte(3) == 1;

            if (r.GetBoolean(5) || r.GetBoolean(6))
                table.Keys.Add(new CatalogKey(name, IsPrimary: r.GetBoolean(5), clustered, KeysOf(tableId, indexId)));
            else
                table.Indexes.Add(new CatalogIndex(name, r.GetBoolean(4), clustered, KeysOf(tableId, indexId),
                    IncludesOf(tableId, indexId), r.IsDBNull(7) ? null : r.GetString(7)));
        }, ct);

        var foreignKeys = new Dictionary<int, (int Table, string Name, string RefSchema, string RefTable, string OnDelete, string OnUpdate, List<string> Columns, List<string> RefColumns)>();
        await ForEachAsync(connection, """
            SELECT f.object_id, f.parent_object_id, f.name,
                   OBJECT_SCHEMA_NAME(f.referenced_object_id), OBJECT_NAME(f.referenced_object_id),
                   f.delete_referential_action_desc, f.update_referential_action_desc
              FROM sys.foreign_keys AS f
            """, r => foreignKeys[r.GetInt32(0)] = (r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), [], []), ct);

        await ForEachAsync(connection, """
            SELECT fc.constraint_object_id, pc.name, rc.name
              FROM sys.foreign_key_columns AS fc
              JOIN sys.columns AS pc ON pc.object_id = fc.parent_object_id AND pc.column_id = fc.parent_column_id
              JOIN sys.columns AS rc ON rc.object_id = fc.referenced_object_id AND rc.column_id = fc.referenced_column_id
             ORDER BY fc.constraint_object_id, fc.constraint_column_id
            """, r =>
        {
            var key = foreignKeys[r.GetInt32(0)];
            key.Columns.Add(r.GetString(1));
            key.RefColumns.Add(r.GetString(2));
        }, ct);

        foreach (var f in foreignKeys.Values)
            if (tables.TryGetValue(f.Table, out var builder))
                builder.ForeignKeys.Add(new CatalogForeignKey(f.Name, f.Columns, f.RefSchema, f.RefTable, f.RefColumns, f.OnDelete, f.OnUpdate));

        await ForEachAsync(connection, """
            SELECT parent_object_id, name, definition FROM sys.check_constraints
            """, r =>
        {
            if (tables.TryGetValue(r.GetInt32(0), out var table))
                table.Checks.Add(new CatalogCheck(r.GetString(1), r.GetString(2)));
        }, ct);

        return new SchemaCatalog(tables.Values
            .Select(t => t.Build())
            .OrderBy(t => Array.IndexOf(Schemas, t.Schema) is var i && i < 0 ? int.MaxValue : i)
            .ThenBy(t => t.Schema, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToList());
    }

    /// <summary>
    /// One line per fact, sorted, names included — except the names SQL Server made up
    /// itself (unnamed defaults in the old baseline), which differ in every database.
    /// Two databases with the same description have the same schema.
    /// </summary>
    public IReadOnlyList<string> Describe()
    {
        var lines = new List<string>();

        foreach (var t in Tables)
        {
            var at = $"{t.Schema}.{t.Name}";
            lines.Add($"TABLE {at}");

            for (var i = 0; i < t.Columns.Count; i++)
            {
                var c = t.Columns[i];
                lines.Add($"COLUMN {at} #{i + 1} {c.Name} {c.Type}" +
                          (c.IsNullable ? " NULL" : " NOT NULL") +
                          (c.Collation is null ? "" : $" COLLATE {c.Collation}") +
                          (c.Identity is null ? "" : $" IDENTITY({c.Identity})") +
                          (c.Computed is null ? "" : $" AS {c.Computed}{(c.IsPersisted ? " PERSISTED" : "")}") +
                          (c.Default is null ? "" : $" DEFAULT {c.Default}"));
            }

            foreach (var k in t.Keys)
                lines.Add($"{(k.IsPrimary ? "PRIMARY KEY" : "UNIQUE")} {at} {k.Name} {(k.IsClustered ? "CLUSTERED" : "NONCLUSTERED")} ({Keys(k.Columns)})");

            foreach (var f in t.ForeignKeys)
                lines.Add($"FOREIGN KEY {at} {f.Name} ({string.Join(", ", f.Columns)}) -> {f.ReferencedSchema}.{f.ReferencedTable} ({string.Join(", ", f.ReferencedColumns)}) ON DELETE {f.OnDelete} ON UPDATE {f.OnUpdate}");

            foreach (var c in t.Checks)
                lines.Add($"CHECK {at} {c.Name} {c.Definition}");

            foreach (var x in t.Indexes)
                lines.Add($"INDEX {at} {x.Name}{(x.IsUnique ? " UNIQUE" : "")} {(x.IsClustered ? "CLUSTERED" : "NONCLUSTERED")} ({Keys(x.Columns)})" +
                          (x.Included.Count == 0 ? "" : $" INCLUDE ({string.Join(", ", x.Included)})") +
                          (x.Filter is null ? "" : $" WHERE {x.Filter}"));
        }

        return lines.OrderBy(l => l, StringComparer.Ordinal).ToList();
    }

    internal static string Keys(IEnumerable<IndexKey> keys) =>
        string.Join(", ", keys.Select(k => $"[{k.Column}]{(k.Descending ? " DESC" : "")}"));

    private static string RenderType(string type, short maxLength, byte precision, byte scale) => type switch
    {
        "nvarchar" or "nchar" => $"{type}({(maxLength == -1 ? "max" : (maxLength / 2).ToString())})",
        "varchar" or "char" or "varbinary" or "binary" => $"{type}({(maxLength == -1 ? "max" : maxLength.ToString())})",
        "decimal" or "numeric" => $"{type}({precision}, {scale})",
        "datetime2" or "time" or "datetimeoffset" => $"{type}({scale})",
        "float" => precision == 53 ? "float" : $"float({precision})",
        "timestamp" => "rowversion",
        _ => type
    };

    private static async Task ForEachAsync(SqlConnection connection, string sql, Action<SqlDataReader> row, CancellationToken ct)
    {
        await using var command = new SqlCommand(sql, connection)
        {
            // A cold database reopened for the first read can take far longer than the
            // 30s default on a loaded machine; the catalog itself is tiny.
            CommandTimeout = 180
        };
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.Default, ct);
        while (await reader.ReadAsync(ct))
            row(reader);
    }

    private sealed class TableBuilder(string schema, string name)
    {
        public List<CatalogColumn> Columns { get; } = [];
        public List<CatalogKey> Keys { get; } = [];
        public List<CatalogForeignKey> ForeignKeys { get; } = [];
        public List<CatalogCheck> Checks { get; } = [];
        public List<CatalogIndex> Indexes { get; } = [];

        public CatalogTable Build() => new(schema, name,
            Columns.OrderBy(c => c.Id).ToList(),
            Keys.OrderByDescending(k => k.IsPrimary).ThenBy(k => k.Name, StringComparer.Ordinal).ToList(),
            ForeignKeys.OrderBy(k => k.Name, StringComparer.Ordinal).ToList(),
            Checks.OrderBy(c => c.Name, StringComparer.Ordinal).ToList(),
            Indexes.OrderBy(i => i.Name, StringComparer.Ordinal).ToList());
    }
}

public sealed record CatalogTable(
    string Schema, string Name,
    IReadOnlyList<CatalogColumn> Columns,
    IReadOnlyList<CatalogKey> Keys,
    IReadOnlyList<CatalogForeignKey> ForeignKeys,
    IReadOnlyList<CatalogCheck> Checks,
    IReadOnlyList<CatalogIndex> Indexes)
{
    public string QuotedName => $"[{Schema}].[{Name}]";
}

public sealed record CatalogColumn(
    int Id, string Name, string Type, bool IsNullable, string? Collation, string? Identity,
    string? Computed, bool IsPersisted, string? DefaultName, string? Default, bool DefaultIsSystemNamed);

public sealed record IndexKey(string Column, bool Descending);

public sealed record CatalogKey(string Name, bool IsPrimary, bool IsClustered, IReadOnlyList<IndexKey> Columns);

public sealed record CatalogForeignKey(
    string Name, IReadOnlyList<string> Columns, string ReferencedSchema, string ReferencedTable,
    IReadOnlyList<string> ReferencedColumns, string OnDelete, string OnUpdate);

public sealed record CatalogCheck(string Name, string Definition);

public sealed record CatalogIndex(
    string Name, bool IsUnique, bool IsClustered, IReadOnlyList<IndexKey> Columns, IReadOnlyList<string> Included, string? Filter);

/// <summary>Small helpers for the scripts' text.</summary>
public static class SqlText
{
    public static string Quote(string name) => $"[{name.Replace("]", "]]")}]";

    public static string Literal(object? value) => value switch
    {
        null or DBNull => "NULL",
        string s => $"N'{s.Replace("'", "''")}'",
        bool b => b ? "1" : "0",
        Guid g => $"'{g:D}'",
        DateTime d => $"'{d:yyyy-MM-ddTHH:mm:ss.fffffff}'",
        DateTimeOffset d => $"'{d:yyyy-MM-ddTHH:mm:ss.fffffffzzz}'",
        TimeSpan t => $"'{t:hh\\:mm\\:ss\\.fffffff}'",
        byte[] bytes => bytes.Length == 0 ? "0x" : "0x" + Convert.ToHexString(bytes),
        decimal m => m.ToString(System.Globalization.CultureInfo.InvariantCulture),
        double f => f.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        float f => f.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        IFormattable n => n.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new NotSupportedException($"No SQL literal for {value.GetType().Name}.")
    };

    public static string Normalize(string text) => text.Replace("\r\n", "\n");

    public static string Lines(params string[] lines) => string.Join("\n", lines);

    public static StringBuilder Line(this StringBuilder builder, string text = "") => builder.Append(text).Append('\n');
}
