using System.Text.RegularExpressions;

namespace Architecture.Tests;

/// <summary>
/// The two ways the database is built, and the promises each makes.
/// db/migrations upgrades an existing VoltDB step by step; db/schema builds an empty one
/// in one go, with CREATE statements only. (That the two end up identical is checked
/// against a real SQL Server by Integration.Tests/SchemaScriptsTests.)
/// </summary>
public sealed class DatabaseScriptTests
{
    private static readonly string[] Migrations = Directory.GetFiles(Repo.PathOf("db", "migrations"), "*.sql")
        .Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).ToArray()!;

    private static readonly string[] SchemaScripts = Directory.GetFiles(Repo.PathOf("db", "schema"), "*.sql")
        .OrderBy(f => f, StringComparer.Ordinal).ToArray();

    [Fact]
    public void TheFromScratchScriptsNeverAlterAnything()
    {
        // The promise made to whoever pastes them into SSMS: plain CREATEs, nothing
        // patched afterwards — every constraint lives inside its CREATE TABLE.
        var forbidden = new Regex(@"\b(ALTER|DROP|TRUNCATE|DELETE|UPDATE|MERGE|sp_rename)\b", RegexOptions.IgnoreCase);
        var problems = new List<string>();

        foreach (var script in SchemaScripts)
        {
            var code = Repo.WithoutComments(File.ReadAllText(script), sql: true);
            // Text inside string literals (an error message, an Arabic description) is not code.
            code = Regex.Replace(code, @"N?'(?:[^']|'')*'", "''");
            // A foreign key's ON DELETE / ON UPDATE is part of its declaration, not a statement.
            code = Regex.Replace(code, @"\bON\s+(DELETE|UPDATE)\b", "ON", RegexOptions.IgnoreCase);

            foreach (Match match in forbidden.Matches(code))
                problems.Add($"{Path.GetFileName(script)}: {match.Value} at line {code[..match.Index].Count(c => c == '\n') + 1}");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void TheFromScratchScriptsAreComplete()
    {
        var names = SchemaScripts.Select(Path.GetFileName).ToList();

        Assert.Contains("00_CreateDatabase.sql", names);
        Assert.Contains("VoltDB_FromScratch.sql", names);
        for (var i = 0; i < Repo.Modules.Length; i++)
            Assert.Contains($"{i + 1:00}_{Repo.Modules[i].Schema}.sql", names);
    }

    [Fact]
    public void TheFromScratchScriptsAreRegeneratedWithEveryMigration()
    {
        // The header names the newest migration the scripts were generated from: a new
        // migration without regenerated scripts fails here, before anyone builds a database
        // that is one migration behind.
        var newest = Migrations[^1];

        foreach (var script in SchemaScripts.Where(s => !Path.GetFileName(s).StartsWith("00_")))
            Assert.True(File.ReadAllText(script).Contains(newest),
                $"{Path.GetFileName(script)} was not generated from {newest}. Regenerate db/schema (see db/schema/README.md).");
    }

    [Fact]
    public void TheAllInOneScriptIsExactlyTheSchemaFiles()
    {
        var all = File.ReadAllText(Repo.PathOf("db", "schema", "VoltDB_FromScratch.sql"));

        foreach (var (_, schema) in Repo.Modules)
            Assert.Contains($"IF SCHEMA_ID(N'{schema}') IS NULL EXEC(N'CREATE SCHEMA [{schema}]');", all);

        var tablesInParts = SchemaScripts.Where(s => Regex.IsMatch(Path.GetFileName(s), @"^0[1-9]_"))
            .Sum(s => Regex.Matches(File.ReadAllText(s), @"^CREATE TABLE ", RegexOptions.Multiline).Count);
        Assert.Equal(tablesInParts, Regex.Matches(all, @"^CREATE TABLE ", RegexOptions.Multiline).Count);
    }

    [Fact]
    public void MigrationsAreNumberedWithoutGapsOrDuplicates()
    {
        var pattern = new Regex(@"^(?<n>\d{3})_[A-Za-z0-9_]+\.sql$");

        for (var i = 0; i < Migrations.Length; i++)
        {
            var match = pattern.Match(Migrations[i]);
            Assert.True(match.Success, $"{Migrations[i]} is not named NNN_description.sql.");
            Assert.True(int.Parse(match.Groups["n"].Value) == i, $"{Migrations[i]} should be number {i:000}: migrations run in name order, so a gap or a duplicate number reorders them.");
        }
    }

    [Theory]
    [MemberData(nameof(MigrationFiles))]
    public void AMigrationTargetsVoltDbAndExplainsItself(string migration)
    {
        var text = File.ReadAllText(Repo.PathOf("db", "migrations", migration));

        Assert.Matches(new Regex(@"^USE VoltDB;", RegexOptions.Multiline), text);

        // 000 predates the convention; every later one starts with why it exists.
        if (migration != "000_AssessmentSchema.sql")
            Assert.True(text.TrimStart('﻿').StartsWith("/*"), $"{migration} should start with a header comment saying why it exists.");
    }

    [Theory]
    [MemberData(nameof(MigrationFiles))]
    public void AMigrationRunsItsPartsInTransactions(string migration)
    {
        // From 006 on, each part is all-or-nothing: a half-applied part is what makes a
        // re-run unsafe.
        if (string.CompareOrdinal(migration, "006") < 0 || migration.StartsWith("004_") || migration.StartsWith("005_"))
            return;

        var code = Repo.WithoutComments(File.ReadAllText(Repo.PathOf("db", "migrations", migration)), sql: true);
        Assert.Contains("SET XACT_ABORT ON", code);
        Assert.Matches(new Regex(@"BEGIN TRAN(SACTION)?\b", RegexOptions.IgnoreCase), code);
        Assert.Matches(new Regex(@"\bCOMMIT\b", RegexOptions.IgnoreCase), code);
    }

    [Theory]
    [MemberData(nameof(MigrationFiles))]
    public void AMigrationNeverDropsTheDatabaseOrEmptiesATable(string migration)
    {
        var code = Repo.WithoutComments(File.ReadAllText(Repo.PathOf("db", "migrations", migration)), sql: true);

        Assert.DoesNotMatch(new Regex(@"\bDROP\s+DATABASE\b", RegexOptions.IgnoreCase), code);
        Assert.DoesNotMatch(new Regex(@"\bTRUNCATE\s+TABLE\b", RegexOptions.IgnoreCase), code);
    }

    public static TheoryData<string> MigrationFiles() => Repo.Theory(Migrations);
}
