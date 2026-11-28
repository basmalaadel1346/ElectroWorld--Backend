using Microsoft.Data.SqlClient;
using Volt.SchemaScripts;

namespace Integration.Tests;

/// <summary>
/// db/schema (the whole database as CREATE statements, for building an empty VoltDB in
/// one go) against db/migrations (how an existing VoltDB gets there step by step).
///
/// Both are built side by side on the test server and compared through SQL Server's own
/// catalog — every column, type, default, key, check, foreign key and index, by name.
/// If a migration is added without regenerating the scripts, this fails and says what
/// differs.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SchemaScriptsTests
{
    private const string FromMigrations = "VoltDB_Check_Migrations";
    private const string FromScratch = "VoltDB_Check_Scratch";

    /// <summary>Rows the scripts insert, compared without the "when was it written" columns.</summary>
    private static readonly string[] ReferenceTables =
        ["Assessment.Languages", "Gamification.ShopItems", "LearningContent.Tracks", "Tutoring.CircuitErrorTypes"];

    [SqlFact]
    public async Task TheFromScratchScriptsBuildExactlyWhatTheMigrationsBuild()
    {
        try
        {
            var migrated = await TestDatabase.BuildAsync(FromMigrations, TestDatabase.MigrationScripts());
            var scratch = await TestDatabase.BuildAsync(FromScratch, [TestDatabase.FromScratchScript()]);

            var expected = await DescribeAsync(migrated);
            AssertSame(expected, await DescribeAsync(scratch),
                "db/schema no longer matches db/migrations. Regenerate it: see db/schema/README.md.");

            foreach (var table in ReferenceTables)
                Assert.Equal(await RowsAsync(migrated, table), await RowsAsync(scratch, table));

            // The content types the original database had before the first migration.
            Assert.Equal(["Image", "Text", "TextAndImage"],
                (await RowsAsync(scratch, "LearningContent.ContentTypes", "Name")).Order(StringComparer.Ordinal));

            // A database built from scratch is already at the newest migration: running the
            // migrations on it (001 on — 000 makes no re-run promise) must change nothing.
            await using (var connection = new SqlConnection(scratch))
            {
                await connection.OpenAsync();
                foreach (var migration in TestDatabase.MigrationScripts().Where(s => s.Contains("migrations") && !s.EndsWith("000_AssessmentSchema.sql")))
                    await TestDatabase.RunScriptAsync(connection, migration, FromScratch);
            }

            AssertSame(expected, await DescribeAsync(scratch),
                "Running the migrations on a from-scratch database changed its schema.");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await TestDatabase.DropAsync(FromMigrations);
            await TestDatabase.DropAsync(FromScratch);
        }
    }

    [SqlFact]
    public async Task TheScriptsRefuseADatabaseThatAlreadyHasTables()
    {
        const string name = "VoltDB_Check_Twice";
        try
        {
            var built = await TestDatabase.BuildAsync(name, [TestDatabase.FromScratchScript()]);
            var before = await DescribeAsync(built);

            await using (var connection = new SqlConnection(built))
            {
                await connection.OpenAsync();
                var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    TestDatabase.RunScriptAsync(connection, TestDatabase.FromScratchScript(), name));
                Assert.Contains("already has tables", refused.Message);
            }

            Assert.Equal(before, await DescribeAsync(built));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await TestDatabase.DropAsync(name);
        }
    }

    private static async Task<IReadOnlyList<string>> DescribeAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        return (await SchemaCatalog.ReadAsync(connection)).Describe();
    }

    private static async Task<List<string>> RowsAsync(string connectionString, string table, string? onlyColumn = null)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        var parts = table.Split('.');
        var columns = new List<string>();
        await using (var command = new SqlCommand("""
            SELECT c.name
              FROM sys.columns AS c
              LEFT JOIN sys.default_constraints AS d ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
             WHERE c.object_id = OBJECT_ID(@table)
               AND c.is_computed = 0
               AND NOT (d.definition IS NOT NULL AND (d.definition LIKE '%date%' OR d.definition LIKE '%time%'))
             ORDER BY c.column_id
            """, connection))
        {
            command.Parameters.AddWithValue("@table", $"[{parts[0]}].[{parts[1]}]");
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                columns.Add(reader.GetString(0));
        }

        if (onlyColumn is not null)
            columns = [onlyColumn];

        var rows = new List<string>();
        await using (var command = new SqlCommand($"SELECT {string.Join(", ", columns.Select(c => $"[{c}]"))} FROM [{parts[0]}].[{parts[1]}]", connection))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                rows.Add(onlyColumn is null
                    ? string.Join(" | ", Enumerable.Range(0, columns.Count).Select(i => SqlText.Literal(reader.GetValue(i))))
                    : Convert.ToString(reader.GetValue(0))!);
        }

        rows.Sort(StringComparer.Ordinal);
        return rows;
    }

    private static void AssertSame(IReadOnlyList<string> expected, IReadOnlyList<string> actual, string message)
    {
        var missing = expected.Except(actual).ToList();
        var extra = actual.Except(expected).ToList();

        Assert.True(missing.Count == 0 && extra.Count == 0,
            $"{message}\nOnly in the migrated database:\n  {string.Join("\n  ", missing)}\nOnly in the from-scratch database:\n  {string.Join("\n  ", extra)}");
    }
}
