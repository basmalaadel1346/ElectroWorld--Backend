using System.Text.Json;
using System.Text.RegularExpressions;
using AIIntegration;
using AIIntegration.Routing;
using Microsoft.Extensions.Configuration;
using Shared.Tutoring.Contracts;
using UsersBL;

namespace Architecture.Tests;

/// <summary>
/// The settings files that ship with the code: no secrets in them, and the defaults they
/// set keep the product rules — who the AI routes may serve, the age ranges, the key ring.
/// </summary>
public sealed class ConfigurationTests
{
    private static readonly string[] SettingsFiles = Directory.GetFiles(Repo.PathOf("ElectroWorld"), "appsettings*.json");

    /// <summary>Settings that hold a credential: the value comes from user secrets or the environment, never the file.</summary>
    private static readonly Regex SecretName = new(
        @"(^|:)(ApiKey|SecretKey|Secret|ClientSecret|Password|SenderPassword|ServiceAccountKeyJson|PrivateKey|AccessKey)$",
        RegexOptions.IgnoreCase);

    [Fact]
    public void NoSettingsFileHoldsASecret()
    {
        var problems = new List<string>();

        foreach (var file in SettingsFiles)
        foreach (var (path, value) in Leaves(file))
        {
            var name = Path.GetFileName(file);

            if (SecretName.IsMatch(path) && !string.IsNullOrEmpty(value))
                problems.Add($"{name} {path} holds a value: credentials go in user secrets or environment variables.");

            if (path.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(value ?? "", @"(Password|Pwd)\s*=", RegexOptions.IgnoreCase))
                problems.Add($"{name} {path} contains a password.");

            if (Regex.IsMatch(value ?? "", @"\b(sk-ant-|sk-[A-Za-z0-9]{20,}|AIza[0-9A-Za-z_\-]{30,}|-----BEGIN [A-Z ]*PRIVATE KEY-----)"))
                problems.Add($"{name} {path} looks like a real API key or private key.");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void TheShippedAiRoutesKeepTheAudienceRules()
    {
        var plan = AiRoutePlan.From(Section<AiSettings>(AiSettings.SectionName));

        Assert.True(plan.Problems.Count == 0, string.Join("\n", plan.Problems));

        // University students: the free model only — never the children's FastAPI service.
        Assert.Equal([AiProviders.Gemini], plan.University);

        // Children: the FastAPI service first, with a free model to fall back on.
        Assert.Equal(AiProviders.FastApi, plan.Child[0]);
        Assert.Contains(AiProviders.Gemini, plan.Child.Skip(1));
    }

    [Fact]
    public void TheAudienceRulesAreCodeNotConfiguration()
    {
        // Whatever a settings file lists, these are filtered out before routing.
        var university = AiAudiencePolicy.Allowed(AiAudiences.UniversityStudent);
        Assert.DoesNotContain(AiProviders.FastApi, university);
        Assert.DoesNotContain(AiProviders.Direct, university);

        var hostile = new AiSettings();
        hostile.Routing.University = [AiProviders.FastApi, AiProviders.Direct, AiProviders.Gemini];
        Assert.Equal([AiProviders.Gemini], AiRoutePlan.From(hostile).University);
    }

    [Fact]
    public void NoSettingsListIsPreFilled()
    {
        // The configuration binder APPENDS to a list that already holds items. A default
        // written into a settings property therefore can never be removed or reordered by
        // a settings file: "Ai:Routing:Child": ["Gemini"] once bound as FastApi, Gemini,
        // Gemini — the children's route could not drop the FastAPI service. Defaults belong
        // in code that applies when the list is absent (see AiRoutingSettings.ChildRoute).
        var settingsTypes = new[] { "Shared", "AIIntegration", "UsersBL", "ContentBL", "AssessmentBL", "GamificationBL", "TutoringBL", "ElectroWorld" }
            .Select(Repo.AssemblyOf)
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.Name.EndsWith("Settings") && t.GetConstructor(Type.EmptyTypes) is not null)
            .ToList();

        Assert.True(settingsTypes.Count >= 8, $"Only {settingsTypes.Count} settings classes found.");

        var problems = new List<string>();

        foreach (var type in settingsTypes)
        {
            var instance = Activator.CreateInstance(type)!;

            foreach (var property in type.GetProperties().Where(p => p.CanWrite && p.GetSetMethod() is not null && p.GetIndexParameters().Length == 0))
            {
                var isList = property.PropertyType.IsArray
                    || (property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() is var g
                        && (g == typeof(List<>) || g == typeof(IList<>) || g == typeof(ICollection<>) || g == typeof(IEnumerable<>) || g == typeof(IReadOnlyList<>)));

                if (isList && property.GetValue(instance) is System.Collections.IEnumerable items && items.Cast<object>().Any())
                    problems.Add($"{type.Name}.{property.Name} is pre-filled; a settings file could only append to it.");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void AConfiguredRouteReplacesTheDefault()
    {
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Ai:Routing:Child:0"] = "Gemini" })
            .Build()
            .GetSection(AiSettings.SectionName).Get<AiSettings>()!;

        Assert.Equal([AiProviders.Gemini], AiRoutePlan.From(settings).Child);

        // And with nothing configured, the defaults.
        var defaults = AiRoutePlan.From(new AiSettings());
        Assert.Equal([AiProviders.FastApi, AiProviders.Gemini], defaults.Child);
        Assert.Equal([AiProviders.Gemini], defaults.University);
    }

    [Fact]
    public void ChildrenCannotBringTheirOwnAiKeyByDefault()
    {
        Assert.False(Section<AiSettings>(AiSettings.SectionName).UserKeys.AllowChildAccounts);
    }

    [Fact]
    public void TheShippedAgeRangesLeaveNoAgeOut()
    {
        var users = Section<UsersSettings>(UsersSettings.SectionName);

        Assert.Empty(users.ConfigurationErrors());
        Assert.False(users.LogResetCodeWhenEmailFails, "appsettings.json must not log password-reset codes; only appsettings.Development.json may.");
    }

    [Fact]
    public void DevelopmentOnlySwitchesStayOutOfProduction()
    {
        foreach (var file in SettingsFiles.Where(f => !f.EndsWith("appsettings.Development.json", StringComparison.OrdinalIgnoreCase)))
        {
            var leaves = Leaves(file).ToDictionary(l => l.Path, l => l.Value, StringComparer.OrdinalIgnoreCase);
            Assert.False(leaves.TryGetValue("Users:LogResetCodeWhenEmailFails", out var value) && value == "True",
                $"{Path.GetFileName(file)} turns on Users:LogResetCodeWhenEmailFails.");
        }
    }

    [Fact]
    public void TheDataProtectionKeyRingIsPersisted()
    {
        // Pro-mode AI keys are encrypted with it. An in-memory key ring — the default when
        // nothing is configured — is lost on restart, and every stored key with it.
        var program = Repo.WithoutComments(File.ReadAllText(Repo.PathOf("ElectroWorld", "Program.cs")));

        Assert.Contains("AddDataProtection()", program);
        Assert.Contains("PersistKeysToFileSystem", program);
        Assert.False(string.IsNullOrWhiteSpace(new ConfigurationBuilder().AddJsonFile(Repo.PathOf("ElectroWorld", "appsettings.json")).Build()["DataProtection:KeysPath"]));
    }

    private static T Section<T>(string name) where T : new() =>
        new ConfigurationBuilder().AddJsonFile(Repo.PathOf("ElectroWorld", "appsettings.json")).Build()
            .GetSection(name).Get<T>() ?? new T();

    private static IEnumerable<(string Path, string? Value)> Leaves(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var leaves = new List<(string, string?)>();
        Walk(document.RootElement, "");
        return leaves;

        void Walk(JsonElement element, string path)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                        Walk(property.Value, path.Length == 0 ? property.Name : $"{path}:{property.Name}");
                    break;
                case JsonValueKind.Array:
                    var i = 0;
                    foreach (var item in element.EnumerateArray())
                        Walk(item, $"{path}:{i++}");
                    break;
                case JsonValueKind.True or JsonValueKind.False:
                    leaves.Add((path, element.GetBoolean() ? "True" : "False"));
                    break;
                case JsonValueKind.Null:
                    leaves.Add((path, null));
                    break;
                default:
                    leaves.Add((path, element.ToString()));
                    break;
            }
        }
    }
}
