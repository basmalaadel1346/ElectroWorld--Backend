using System.Text.RegularExpressions;
using AssessmentDA.Context;
using ContentDA.Context;
using GamificationDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using TutoringDA.Context;
using UsersDA.Context;

namespace Architecture.Tests;

/// <summary>
/// The database side of the module boundaries, and the EF models against the schema.
///
/// The schema comes from db/schema — the whole database as CREATE statements, which an
/// integration test proves identical to what the migrations build — so these checks run
/// without a SQL Server: a model that names a column the database does not have, or
/// reads a nullable column into an int, fails here instead of on the first request.
/// </summary>
public sealed class DataModelTests
{
    private static readonly Lazy<IReadOnlyDictionary<string, ScriptTable>> Schema = new(ScriptTable.ReadAll);

    public static TheoryData<string> Contexts() => Repo.Theory(ContextsByModule.Keys);

    private static readonly Dictionary<string, (string Schema, Func<DbContext> Create)> ContextsByModule = new()
    {
        ["Users"] = ("Users", () => new UsersDbContext(Options<UsersDbContext>())),
        ["Content"] = ("LearningContent", () => new ContentDbContext(Options<ContentDbContext>())),
        ["Assessment"] = ("Assessment", () => new AssessmentDbContext(Options<AssessmentDbContext>())),
        ["Gamification"] = ("Gamification", () => new GamificationDbContext(Options<GamificationDbContext>())),
        ["Tutoring"] = ("Tutoring", () => new TutoringDbContext(Options<TutoringDbContext>()))
    };

    [Theory]
    [MemberData(nameof(Contexts))]
    public void AModuleMapsOnlyTablesOfItsOwnSchema(string module)
    {
        var (schema, create) = ContextsByModule[module];
        using var context = create();

        Assert.NotEmpty(Tables(context));
        var foreign = Tables(context).Where(t => t.Schema != schema).Select(t => $"{t.Schema}.{t.Name}").ToList();

        Assert.True(foreign.Count == 0,
            $"The {module} module maps {string.Join(", ", foreign)}: another module's data is reached through its Shared interface, never its tables.");
    }

    [Fact]
    public void EveryTableHasExactlyOneOwningModule()
    {
        var owners = new Dictionary<string, List<string>>();

        foreach (var (module, (_, create)) in ContextsByModule)
        {
            using var context = create();
            foreach (var table in Tables(context))
            {
                var key = $"{table.Schema}.{table.Name}";
                if (!owners.TryGetValue(key, out var list))
                    owners[key] = list = [];
                list.Add(module);
            }
        }

        var problems = Schema.Value.Keys
            .Where(t => !owners.ContainsKey(t))
            .Select(t => $"{t} is in the database but no module maps it.")
            .Concat(owners.Where(o => o.Value.Count > 1).Select(o => $"{o.Key} is mapped by {string.Join(" and ", o.Value)}."))
            .ToList();

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Theory]
    [MemberData(nameof(Contexts))]
    public void TheModelMatchesTheDatabaseSchema(string module)
    {
        using var context = ContextsByModule[module].Create();
        var problems = new List<string>();

        foreach (var entity in context.Model.GetEntityTypes().Where(e => e.GetTableName() is not null && !e.IsOwned()))
        {
            var key = $"{entity.GetSchema()}.{entity.GetTableName()}";
            if (!Schema.Value.TryGetValue(key, out var table))
            {
                problems.Add($"{entity.ClrType.Name} maps {key}, which db/schema does not create.");
                continue;
            }

            var store = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var property in entity.GetProperties())
            {
                var columnName = property.GetColumnName(store);
                if (columnName is null)
                    continue;

                mapped.Add(columnName);
                var at = $"{entity.ClrType.Name}.{property.Name} → {key}.{columnName}";

                if (!table.Columns.TryGetValue(columnName, out var column))
                {
                    problems.Add($"{at}: no such column.");
                    continue;
                }

                if (column.IsComputed)
                    continue;

                // A NULL read into a non-nullable int, bool or Guid throws on materialisation.
                if (column.IsNullable && property.ClrType.IsValueType && Nullable.GetUnderlyingType(property.ClrType) is null)
                    problems.Add($"{at}: the column allows NULL but the property is a non-nullable {property.ClrType.Name}.");

                var modelType = BaseType(property.GetColumnType());
                if (!Compatible(modelType, column.BaseType))
                    problems.Add($"{at}: the model says {property.GetColumnType()}, the database has {column.Type}.");

                // Longer than the column: SQL Server refuses the write ("would be truncated").
                if (property.GetMaxLength() is int length && column.Length is int columnLength && length > columnLength)
                    problems.Add($"{at}: the model allows {length} characters, the column {columnLength}.");
            }

            // A NOT NULL column with no default the model does not know cannot be inserted into.
            foreach (var column in table.Columns.Values.Where(c => !c.IsNullable && !c.HasDefault && !c.IsIdentity && !c.IsComputed && c.BaseType != "rowversion"))
                if (!mapped.Contains(column.Name))
                    problems.Add($"{key}.{column.Name} is NOT NULL without a default, and {entity.ClrType.Name} does not map it: inserts would fail.");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void NoForeignKeyCrossesASchemaBoundary()
    {
        Assert.Contains(Schema.Value.Values, t => t.ForeignKeys.Count > 0);

        // One schema per module, so a foreign key across schemas is a dependency between
        // modules in the one place nothing else would notice it.
        var crossing = Schema.Value.Values
            .SelectMany(t => t.ForeignKeys.Where(f => f.ReferencedSchema != t.Schema)
                .Select(f => $"{t.Schema}.{t.Name}.{f.Name} → {f.ReferencedSchema}.{f.ReferencedTable}"))
            .ToList();

        Assert.True(crossing.Count == 0, "Cross-module foreign keys:\n" + string.Join("\n", crossing));
    }

    [Fact]
    public void TheSchemaHasOnlyTheModuleSchemas()
    {
        var schemas = Schema.Value.Values.Select(t => t.Schema).Distinct().OrderBy(s => s).ToList();
        Assert.Equal(Repo.Modules.Select(m => m.Schema).OrderBy(s => s), schemas);
    }

    private static IEnumerable<(string Schema, string Name)> Tables(DbContext context) =>
        context.Model.GetEntityTypes()
            .Where(e => e.GetTableName() is not null)
            .Select(e => (e.GetSchema() ?? "dbo", e.GetTableName()!))
            .Distinct();

    private static DbContextOptions<T> Options<T>() where T : DbContext =>
        new DbContextOptionsBuilder<T>().UseSqlServer("Server=architecture-tests-never-connect").Options;

    private static string BaseType(string? storeType) =>
        (storeType ?? string.Empty).Split('(')[0].Trim().ToLowerInvariant() switch
        {
            "timestamp" => "rowversion",
            var t => t
        };

    private static bool Compatible(string model, string database) =>
        model == database
        || (model, database) is ("nvarchar", "nchar") or ("varchar", "char") or ("datetime2", "datetime") or ("numeric", "decimal") or ("decimal", "numeric");

    private sealed record ScriptColumn(string Name, string Type, string BaseType, int? Length, bool IsNullable, bool HasDefault, bool IsIdentity, bool IsComputed);

    private sealed record ScriptForeignKey(string Name, string ReferencedSchema, string ReferencedTable);

    private sealed record ScriptTable(string Schema, string Name, IReadOnlyDictionary<string, ScriptColumn> Columns, IReadOnlyList<ScriptForeignKey> ForeignKeys)
    {
        private static readonly Regex CreateTable = new(@"^CREATE TABLE \[(?<s>[^\]]+)\]\.\[(?<t>[^\]]+)\] \(\n(?<body>.*?)\n\);", RegexOptions.Multiline | RegexOptions.Singleline);
        private static readonly Regex ColumnLine = new(@"^\[(?<n>[^\]]+)\]\s+(?:AS (?<computed>.+)|(?<type>[a-z0-9]+(?:\([^)]*\))?)(?<rest>.*))$");
        private static readonly Regex ForeignKeyLine = new(@"^CONSTRAINT \[(?<n>[^\]]+)\] FOREIGN KEY .*? REFERENCES \[(?<rs>[^\]]+)\]\.\[(?<rt>[^\]]+)\]");

        /// <summary>The tables of db/schema/01…05 — written by db/tools/SchemaScripts, so the format is fixed.</summary>
        public static IReadOnlyDictionary<string, ScriptTable> ReadAll()
        {
            var tables = new Dictionary<string, ScriptTable>(StringComparer.Ordinal);
            var files = Directory.GetFiles(Repo.PathOf("db", "schema"), "0*.sql").Where(f => !Path.GetFileName(f).StartsWith("00_")).ToList();
            Assert.Equal(Repo.Modules.Length, files.Count);

            foreach (var file in files)
            foreach (Match match in CreateTable.Matches(File.ReadAllText(file).Replace("\r\n", "\n")))
            {
                var columns = new Dictionary<string, ScriptColumn>(StringComparer.OrdinalIgnoreCase);
                var foreignKeys = new List<ScriptForeignKey>();

                foreach (var raw in match.Groups["body"].Value.Split('\n'))
                {
                    var line = raw.Trim().TrimEnd(',');

                    if (line.StartsWith("CONSTRAINT ", StringComparison.Ordinal))
                    {
                        if (ForeignKeyLine.Match(line) is { Success: true } fk)
                            foreignKeys.Add(new ScriptForeignKey(fk.Groups["n"].Value, fk.Groups["rs"].Value, fk.Groups["rt"].Value));
                        continue;
                    }

                    var column = ColumnLine.Match(line);
                    if (!column.Success)
                        throw new InvalidOperationException($"{Path.GetFileName(file)}: cannot read the line '{line}'.");

                    var name = column.Groups["n"].Value;
                    if (column.Groups["computed"].Success)
                    {
                        columns[name] = new ScriptColumn(name, "computed", "computed", null, true, false, false, true);
                        continue;
                    }

                    var type = column.Groups["type"].Value;
                    var rest = column.Groups["rest"].Value;
                    var beforeDefault = rest.Split(" CONSTRAINT ")[0];
                    var length = Regex.Match(type, @"^n?(?:var)?char\((?<l>\d+)\)$") is { Success: true } m ? int.Parse(m.Groups["l"].Value) : (int?)null;

                    columns[name] = new ScriptColumn(name, type, type.Split('(')[0], length,
                        IsNullable: !beforeDefault.Contains("NOT NULL"),
                        HasDefault: rest.Contains(" DEFAULT "),
                        IsIdentity: beforeDefault.Contains("IDENTITY("),
                        IsComputed: false);
                }

                var table = new ScriptTable(match.Groups["s"].Value, match.Groups["t"].Value, columns, foreignKeys);
                tables[$"{table.Schema}.{table.Name}"] = table;
            }

            return tables;
        }
    }
}
