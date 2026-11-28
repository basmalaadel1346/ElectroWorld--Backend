using System.Reflection;
using System.Text.RegularExpressions;

namespace Architecture.Tests;

/// <summary>
/// Code-wide rules that are cheap to keep and expensive to rediscover: what may leave the
/// API, how time and output are handled, and how async code waits.
/// </summary>
public sealed class CodeHygieneTests
{
    private static readonly string[] LogicAssemblies =
        ["UsersBL", "ContentBL", "AssessmentBL", "GamificationBL", "TutoringBL", "ElectroWorld", "Shared"];

    /// <summary>Property names that only ever hold a secret or its hash.</summary>
    private static readonly string[] SecretProperties =
        ["PasswordHash", "EncryptedKey", "ApiKey", "TokenHash", "Otphash", "OtpHash", "OTPHash", "ResetTokenHash", "SecretKey", "ServiceAccountKeyJson"];

    [Fact]
    public void TheRulesSeeTheCode()
    {
        Assert.True(ResponseTypes().Count() > 50);
        Assert.True(Repo.Sources().Count() > 200);
    }

    [Fact]
    public void NoResponseCarriesASecret()
    {
        var problems = ResponseTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => SecretProperties.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                .Select(p => $"{t.FullName}.{p.Name}"))
            .ToList();

        Assert.True(problems.Count == 0, "Response types exposing a secret:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void ResponsesAreDtosNotEntities()
    {
        // An entity in a response leaks every column added to it later, and ties the API
        // to the database's shape.
        var dataAssemblies = Repo.Projects.Where(p => p.EndsWith("DA")).ToHashSet();

        var problems = ResponseTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => TypesIn(p.PropertyType).Any(x => dataAssemblies.Contains(x.Assembly.GetName().Name!)))
                .Select(p => $"{t.FullName}.{p.Name} is a {p.PropertyType.Name} from data access."))
            .ToList();

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void TimeIsAlwaysUtc()
    {
        // The server's local clock differs between a laptop and production; every stored
        // time is UTC (and testable code takes IDateTimeProvider).
        Assert.Empty(Offending(@"\bDateTime(Offset)?\.Now\b"));
    }

    [Fact]
    public void NothingWritesToTheConsole()
    {
        // Console output skips log levels and filtering — it is how a reset code ended up
        // in production output. ILogger only.
        Assert.Empty(Offending(@"\bConsole\.(Write|WriteLine|Error)\b"));
    }

    [Fact]
    public void AsyncCodeNeverBlocksOrFiresAndForgetsBlindly()
    {
        Assert.Empty(Offending(@"\basync\s+void\b"));
        Assert.Empty(Offending(@"\.GetAwaiter\(\)\.GetResult\(\)|\.Wait\(\)"));
    }

    private static IEnumerable<Type> ResponseTypes() =>
        LogicAssemblies.Select(Repo.AssemblyOf)
            .SelectMany(a => a.GetTypes())
            .Where(t => t.IsPublic && (t.Name.EndsWith("Response") || t.Name.EndsWith("Dto")));

    private static IEnumerable<Type> TypesIn(Type type)
    {
        yield return type;

        if (type.IsArray)
            foreach (var inner in TypesIn(type.GetElementType()!))
                yield return inner;

        if (type.IsGenericType)
            foreach (var argument in type.GetGenericArguments())
            foreach (var inner in TypesIn(argument))
                yield return inner;
    }

    private static List<string> Offending(string pattern)
    {
        var regex = new Regex(pattern);

        return Repo.Sources()
            .SelectMany(s => Repo.WithoutComments(s.Text).Split('\n')
                .Select((line, i) => (s.Path, Line: i + 1, Text: line)))
            .Where(l => regex.IsMatch(l.Text))
            .Select(l => $"{l.Path}:{l.Line}: {l.Text.Trim()}")
            .ToList();
    }
}
