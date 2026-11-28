using System.Text;
using Microsoft.Data.SqlClient;
using Volt.SchemaScripts;

// Usage (from the repository root):
//   db/test/run-all.sh volt-sql-test        # a throwaway VoltDB built by the migrations
//   dotnet run --project db/tools/SchemaScripts -- "Server=localhost,14333;Database=VoltDB;User Id=sa;Password=...;TrustServerCertificate=True"
//
// Point it only at a database built from the migrations alone: the reference rows are
// read from it, and development seed data would end up in the scripts.
//
//   dotnet run --project db/tools/SchemaScripts -- describe "<connection string>"
// prints the schema one fact per line, sorted — diff two databases with it.

if (args is ["describe", var describeConnection])
{
    await using var describe = new SqlConnection(describeConnection);
    await describe.OpenAsync();
    foreach (var line in (await SchemaCatalog.ReadAsync(describe)).Describe())
        Console.WriteLine(line);
    return 0;
}

if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("usage: SchemaScripts <connection string to a migrated VoltDB> [output folder, default db/schema]");
    Console.Error.WriteLine("       SchemaScripts describe <connection string>");
    return 2;
}

var root = FindRepositoryRoot();
var output = args.Length == 2 ? Path.GetFullPath(args[1]) : Path.Combine(root, "db", "schema");
var latest = Path.GetFileName(Directory.GetFiles(Path.Combine(root, "db", "migrations"), "*.sql").OrderBy(f => f, StringComparer.Ordinal).Last());

await using var connection = new SqlConnection(args[0]);
await connection.OpenAsync();

var catalog = await SchemaCatalog.ReadAsync(connection);
var unknown = catalog.Tables.Select(t => t.Schema).Distinct().Except(SchemaCatalog.Schemas).ToList();
if (unknown.Count > 0)
{
    Console.Error.WriteLine($"Schemas the scripts do not know about: {string.Join(", ", unknown)}. Add them to SchemaCatalog.Schemas.");
    return 1;
}

var writer = new SchemaScriptWriter(catalog, $"db/test/000_baseline_users_learningcontent.sql + db/migrations 000 … {latest}");
await writer.LoadReferenceDataAsync(connection);

Directory.CreateDirectory(output);

// With a byte-order mark: SSMS then reads the Arabic in the reference rows correctly.
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
void Write(string name, string text) => File.WriteAllText(Path.Combine(output, name), text, utf8);

Write("00_CreateDatabase.sql", writer.CreateDatabaseScript());
for (var i = 0; i < SchemaCatalog.Schemas.Length; i++)
    Write($"{i + 1:00}_{SchemaCatalog.Schemas[i]}.sql", writer.SchemaScript(SchemaCatalog.Schemas[i], i + 1));
Write("VoltDB_FromScratch.sql", writer.AllInOneScript());

Console.WriteLine($"{catalog.Tables.Count} tables written to {output} (up to {latest}).");
return 0;

static string FindRepositoryRoot()
{
    for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        if (Directory.Exists(Path.Combine(dir.FullName, "db", "migrations")))
            return dir.FullName;

    throw new InvalidOperationException("Run from inside the repository (a folder containing db/migrations).");
}
