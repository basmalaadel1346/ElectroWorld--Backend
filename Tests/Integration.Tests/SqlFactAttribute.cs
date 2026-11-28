namespace Integration.Tests;

/// <summary>
/// A test that needs a real SQL Server. Skipped — not failed — unless
/// <c>VOLT_TEST_SQL</c> holds a connection string to a THROWAWAY server, because the
/// fixture drops and rebuilds <c>VoltDB</c> on it. See README "Integration tests".
/// </summary>
public sealed class SqlFactAttribute : FactAttribute
{
    public const string Variable = "VOLT_TEST_SQL";

    public SqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Set {Variable} to a throwaway SQL Server (master) connection string to run integration tests.";
    }
}
