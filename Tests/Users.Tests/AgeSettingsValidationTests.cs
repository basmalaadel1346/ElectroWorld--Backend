using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UsersBL;

namespace Users.Tests;

/// <summary>
/// The startup check on the Users age settings. A gap between the Child and University
/// Student ranges fails no request — registration accepts the age and the chooser then
/// refuses both types — so it is refused where it can be seen: when the server starts.
/// </summary>
public class AgeSettingsValidationTests
{
    private static UsersSettings With(int childMin = 6, int childMax = 15, int universityMin = 16, int maxAge = 100) =>
        new() { ChildMinAge = childMin, ChildMaxAge = childMax, UniversityMinAge = universityMin, MaxAge = maxAge };

    [Fact]
    public void TheDefaults_AreValid() => Assert.Empty(new UsersSettings().ConfigurationErrors());

    [Fact]
    public void TheOldDefault_LeftAge15Out_AndIsRefused()
    {
        var error = Assert.Single(With(childMax: 14).ConfigurationErrors());

        Assert.Contains("Age 15 fits no account type", error);
        Assert.Contains("Users:ChildMaxAge", error);
    }

    [Fact]
    public void AWiderGap_NamesEveryAgeLeftOut()
    {
        var error = Assert.Single(With(childMax: 12, universityMin: 16).ConfigurationErrors());

        Assert.Contains("Ages 13–15 fit no account type", error);
    }

    [Theory]
    [InlineData(15, 16)]   // adjacent: the shipped decision
    [InlineData(16, 16)]   // overlapping by one: a 16-year-old may choose either
    [InlineData(18, 16)]
    public void AdjacentOrOverlappingRanges_AreValid(int childMax, int universityMin) =>
        Assert.Empty(With(childMax: childMax, universityMin: universityMin).ConfigurationErrors());

    [Fact]
    public void AGap_IsFoundWhicheverRangeComesFirst()
    {
        // University range 3–4 below a Child range 6–15: age 5 fits neither.
        var error = Assert.Single(With(childMin: 6, childMax: 15, universityMin: 3, maxAge: 4).ConfigurationErrors());

        Assert.Contains("Age 5 fits no account type", error);
    }

    [Fact]
    public void AnInvertedChildRange_IsRefused() =>
        Assert.Contains(With(childMin: 10, childMax: 8).ConfigurationErrors(),
            e => e.Contains("Users:ChildMinAge (10) is above Users:ChildMaxAge (8)"));

    [Fact]
    public void AnInvertedUniversityRange_IsRefused() =>
        Assert.Contains(With(universityMin: 120, maxAge: 100).ConfigurationErrors(),
            e => e.Contains("Users:UniversityMinAge (120) is above Users:MaxAge (100)"));

    [Theory]
    [InlineData(0, 16)]
    [InlineData(6, 0)]
    [InlineData(-3, 16)]
    public void AMinimumBelowOne_IsRefused(int childMin, int universityMin) =>
        Assert.Contains(With(childMin: childMin, universityMin: universityMin).ConfigurationErrors(),
            e => e.Contains("must be at least 1"));

    [Fact]
    public void AnInvertedRange_IsReportedAlone_NotAsAGapToo()
    {
        // A gap between ranges that are not ranges would be noise on top of the real error.
        var errors = With(childMin: 10, childMax: 8, universityMin: 16).ConfigurationErrors();

        Assert.Single(errors);
    }

    [Fact]
    public void TheValidator_PassesTheErrorsOn()
    {
        var validator = new UsersSettingsValidator();

        Assert.True(validator.Validate(null, new UsersSettings()).Succeeded);

        var failed = validator.Validate(null, With(childMax: 14));
        Assert.True(failed.Failed);
        Assert.Contains("Age 15", failed.FailureMessage);
    }

    // ---------------------------------------------------------------- wiring

    private static ServiceProvider ModuleWith(IDictionary<string, string?> users)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(users).Build();
        var services = new ServiceCollection();

        services.AddUsersModule(configuration);

        return services.BuildServiceProvider();
    }

    [Fact]
    public void TheModule_RefusesAGapAtStartup()
    {
        using var provider = ModuleWith(new Dictionary<string, string?> { ["Users:ChildMaxAge"] = "13" });

        // ValidateOnStart registers the check the host runs before it serves anything.
        var startup = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.Contains("Ages 14–15 fit no account type", startup.Message);

        // And nothing can read the settings past it either.
        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<UsersSettings>>().Value);
    }

    [Fact]
    public void TheModule_StartsWithTheDefaults()
    {
        using var provider = ModuleWith(new Dictionary<string, string?>());

        provider.GetRequiredService<IStartupValidator>().Validate();
        Assert.Equal(15, provider.GetRequiredService<IOptions<UsersSettings>>().Value.ChildMaxAge);
    }

    [Fact]
    public void TheShippedAppSettings_MatchTheDefaults_AndHaveNoGap()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "ElectroWorld", "appsettings.json")))
            root = Path.GetDirectoryName(root);

        Assert.NotNull(root);

        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "ElectroWorld", "appsettings.json")));
        var users = json.RootElement.GetProperty("Users");

        var shipped = With(
            users.GetProperty("ChildMinAge").GetInt32(),
            users.GetProperty("ChildMaxAge").GetInt32(),
            users.GetProperty("UniversityMinAge").GetInt32(),
            users.GetProperty("MaxAge").GetInt32());

        Assert.Empty(shipped.ConfigurationErrors());
        Assert.Equal(new UsersSettings().AgeRange(null), shipped.AgeRange(null));
        Assert.Equal(15, shipped.ChildMaxAge);
        Assert.Equal(16, shipped.UniversityMinAge);
    }
}
