using System.Text.RegularExpressions;
using AIIntegration;
using AssessmentBL;
using ContentBL;
using GamificationBL;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shared;
using Shared.Common.Abstractions;
using TutoringBL;
using UsersBL;

namespace Integration.Tests;

/// <summary>
/// Builds <c>VoltDB</c> from the repository — the test baseline, then every migration
/// in order — once per test run, and hands out service providers wired exactly the way
/// <c>Program.cs</c> wires the modules. So these tests check three things at once: the
/// migrations run, the EF models match what they create, and the DI graph resolves.
///
/// With <c>VOLT_TEST_BUILD=scratch</c> the database is built from db/schema instead (the
/// from-scratch CREATE scripts), and the same suite proves the application runs on a
/// database built that way.
/// </summary>
public sealed class TestDatabase : IAsyncLifetime
{
    private static readonly Regex GoSeparator = new(@"^\s*GO\s*;?\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>Set to "scratch" to build the test database from db/schema/VoltDB_FromScratch.sql.</summary>
    public const string BuildVariable = "VOLT_TEST_BUILD";

    public string ConnectionString { get; private set; } = string.Empty;

    public bool BuiltFromScratch { get; } =
        string.Equals(Environment.GetEnvironmentVariable(BuildVariable), "scratch", StringComparison.OrdinalIgnoreCase);

    public TestClock Clock { get; } = new();

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlFactAttribute.Variable)))
            return;   // every test is skipped; nothing to build

        ConnectionString = await BuildAsync("VoltDB", BuiltFromScratch ? [FromScratchScript()] : MigrationScripts());
    }

    /// <summary>The test baseline, then db/migrations 000 … in order.</summary>
    public static IReadOnlyList<string> MigrationScripts()
    {
        var root = FindRepositoryRoot();
        var scripts = new List<string> { Path.Combine(root, "db", "test", "000_baseline_users_learningcontent.sql") };
        scripts.AddRange(Directory.GetFiles(Path.Combine(root, "db", "migrations"), "*.sql").OrderBy(f => f, StringComparer.Ordinal));
        return scripts;
    }

    /// <summary>db/schema/VoltDB_FromScratch.sql: the whole database as CREATE statements.</summary>
    public static string FromScratchScript() => Path.Combine(FindRepositoryRoot(), "db", "schema", "VoltDB_FromScratch.sql");

    /// <summary>
    /// Drops and creates <paramref name="database"/> on the test server, runs the scripts in
    /// it batch by batch, and returns its connection string. The scripts name VoltDB; for
    /// any other name their USE and CREATE DATABASE lines are pointed at it.
    /// </summary>
    public static async Task<string> BuildAsync(string database, IEnumerable<string> scripts)
    {
        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlFactAttribute.Variable))
        {
            InitialCatalog = "master",
            TrustServerCertificate = true
        };

        await using (var connection = new SqlConnection(builder.ConnectionString))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection, $"""
                IF DB_ID('{database}') IS NOT NULL
                BEGIN
                    ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                    DROP DATABASE [{database}];
                END;
                CREATE DATABASE [{database}];
                ALTER DATABASE [{database}] SET AUTO_CLOSE OFF;
                """);
        }

        builder.InitialCatalog = database;

        await using var db = new SqlConnection(builder.ConnectionString);
        await db.OpenAsync();

        foreach (var script in scripts)
            await RunScriptAsync(db, script, database);

        return builder.ConnectionString;
    }

    /// <summary>Drops a database <see cref="BuildAsync"/> made.</summary>
    public static async Task DropAsync(string database)
    {
        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlFactAttribute.Variable))
        {
            InitialCatalog = "master",
            TrustServerCertificate = true
        };

        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"""
            IF DB_ID('{database}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{database}];
            END;
            """);
    }

    /// <summary>Runs one script file against an open connection, batch by batch.</summary>
    public static async Task RunScriptAsync(SqlConnection db, string script, string database = "VoltDB")
    {
        var text = await File.ReadAllTextAsync(script);

        if (database != "VoltDB")
            text = text.Replace("USE VoltDB;", $"USE [{database}];")
                       .Replace("[VoltDB]", $"[{database}]")
                       .Replace("N'VoltDB'", $"N'{database}'");

        foreach (var batch in GoSeparator.Split(text))
        {
            if (string.IsNullOrWhiteSpace(batch))
                continue;

            try
            {
                await ExecuteAsync(db, batch);
            }
            catch (SqlException ex)
            {
                throw new InvalidOperationException($"{Path.GetFileName(script)} failed: {ex.Message}", ex);
            }
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>
    /// Runs one script of <c>db/migrations</c> again, batch by batch — the re-run every
    /// migration promises to survive, and the way a test puts legacy-shaped data in front of
    /// a conversion.
    /// </summary>
    public async Task RunMigrationAsync(string fileName)
    {
        var path = Path.Combine(FindRepositoryRoot(), "db", "migrations", fileName);

        await using var db = new SqlConnection(ConnectionString);
        await db.OpenAsync();

        foreach (var batch in GoSeparator.Split(await File.ReadAllTextAsync(path)))
            if (!string.IsNullOrWhiteSpace(batch))
                await ExecuteAsync(db, batch);
    }

    /// <summary>One ad-hoc statement against the test database.</summary>
    public async Task ExecuteAsync(string sql)
    {
        await using var db = new SqlConnection(ConnectionString);
        await db.OpenAsync();
        await ExecuteAsync(db, sql);
    }

    /// <summary>The first column of the first row of a query, or null.</summary>
    public async Task<object?> ScalarAsync(string sql)
    {
        await using var db = new SqlConnection(ConnectionString);
        await db.OpenAsync();
        await using var command = new SqlCommand(sql, db) { CommandTimeout = 120 };
        var value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    /// <summary>A provider with every module registered, the test clock, and the test database.</summary>
    public ServiceProvider Services(Action<IServiceCollection>? customize = null, IDictionary<string, string?>? settings = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = ConnectionString,
            ["Jwt:SecretKey"] = "integration-tests-secret-key-that-is-long-enough-1234567890",
            ["Jwt:Issuer"] = "ElectroWorld",
            ["Jwt:Audience"] = "ElectroWorld.Clients"
        };

        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            values[key] = value;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);

        services.AddShared(configuration);
        services.AddUsersModule(configuration);
        services.AddContentModule(configuration);
        services.AddAssessmentModule(configuration);
        services.AddGamificationModule(configuration);
        services.AddTutoringModule(configuration);
        services.AddAiIntegration(configuration);

        services.RemoveAll<IDateTimeProvider>();
        services.AddSingleton<IDateTimeProvider>(Clock);

        customize?.Invoke(services);

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }

    internal static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "db", "migrations")))
                return dir.FullName;

        throw new InvalidOperationException("Could not find the repository root (a folder containing db/migrations).");
    }
}

/// <summary>A clock the tests move by hand.</summary>
public sealed class TestClock : IDateTimeProvider
{
    private DateTime _now = new(2026, 10, 5, 9, 0, 0, DateTimeKind.Utc);

    public DateTime UtcNow => _now;

    public void Set(DateTime utc) => _now = DateTime.SpecifyKind(utc, DateTimeKind.Utc);

    public void Advance(TimeSpan by) => _now = _now.Add(by);
}

[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<TestDatabase>
{
    public const string Name = "database";
}
