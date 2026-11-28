using AIIntegration;

namespace Tutoring.Tests;

/// <summary>
/// The tutoring base URL and the deadlines around it.
///
/// The URL check is a security control: the payloads carry a child's own words, so
/// a plain-http endpoint would put them on the wire in clear text. It is enforced
/// by refusing the configuration rather than by trusting whoever wrote it.
/// </summary>
public class AiSettingsTests
{
    private static AiSettings With(string url, bool requireHttps = true) =>
        new() { TutorBaseUrl = url, RequireHttpsForTutor = requireHttps };

    [Fact]
    public void AnHttpsUrlIsAccepted()
        => Assert.NotNull(With("https://ai.example.internal").ResolveTutorBaseUrl());

    [Fact]
    public void PlainHttpIsRefused()
    {
        // Refused rather than warned about: a child's question in clear text is not
        // something to allow with a log line.
        Assert.Null(With("http://ai.example.internal").ResolveTutorBaseUrl());
    }

    [Theory]
    [InlineData("http://localhost:8000")]
    [InlineData("http://127.0.0.1:8000")]
    public void LoopbackOverHttpIsAllowed_BecauseThatIsHowItRunsLocally(string url)
        => Assert.NotNull(With(url).ResolveTutorBaseUrl());

    [Fact]
    public void TheHttpsRequirementCanBeTurnedOffDeliberately()
        => Assert.NotNull(With("http://ai.internal", requireHttps: false).ResolveTutorBaseUrl());

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-url")]
    [InlineData("/api/tutor")]
    [InlineData("ftp://ai.example.internal")]
    [InlineData("file:///etc/passwd")]
    public void AnythingUnusableResolvesToNull_WhichDisablesTheFeature(string url)
    {
        // Null rather than an exception: a misconfigured deployment should run
        // degraded, not refuse to start — the learning app works without a tutor.
        Assert.Null(With(url).ResolveTutorBaseUrl());
    }

    [Fact]
    public void TheTutorDeadlineSitsAboveTheServicesOwnModelTimeout()
    {
        // The service's LLM_TIMEOUT_MS is 30 s and it returns its OWN documented
        // fallback when that expires. Cutting the call off first would turn a handled
        // failure into an unhandled one.
        Assert.True(new AiSettings().TutorTimeout > TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void TheRuleBasedEndpointsWaitMuchLessThanTheModelBackedOnes()
    {
        var settings = new AiSettings();

        // No model runs behind the recommendation endpoints, so a slow answer means
        // the service is in trouble and waiting longer buys nothing.
        Assert.True(settings.RecommendationTimeout < settings.TutorTimeout);
        Assert.True(settings.HealthTimeout < settings.RecommendationTimeout);
    }

    [Fact]
    public void MisconfiguredDeadlinesAreClamped()
    {
        var settings = new AiSettings
        {
            TutorTimeoutSeconds = 0,
            RecommendationTimeoutSeconds = 9_999,
            HealthTimeoutSeconds = -1,
            MaxTutorTextLength = 1
        };

        Assert.Equal(TimeSpan.FromSeconds(5), settings.TutorTimeout);
        Assert.Equal(TimeSpan.FromSeconds(60), settings.RecommendationTimeout);
        Assert.Equal(TimeSpan.FromSeconds(1), settings.HealthTimeout);
        Assert.Equal(200, settings.EffectiveMaxTutorTextLength);
    }
}

/// <summary>
/// The quotas. They are the only thing between an authenticated account and an
/// unbounded bill, so a misconfiguration must not be able to remove them.
/// </summary>
public class TutoringSettingsTests
{
    [Fact]
    public void DefaultsAreSizedForAPersonRatherThanAScript()
    {
        var settings = new TutoringBL.TutoringSettings();

        Assert.Equal(6, settings.EffectiveCallsPerMinute);
        Assert.Equal(200, settings.EffectiveCallsPerDay);
        Assert.Equal(10, settings.EffectiveMaxConversationTurns);
        Assert.Equal(25, settings.EffectiveMaxRefusalsPerDay);
    }

    [Fact]
    public void ZeroDoesNotMeanUnlimited()
    {
        // The whole point: a limit accidentally set to 0 must clamp UP to a real
        // limit, never open the tap.
        var settings = new TutoringBL.TutoringSettings
        {
            CallsPerMinute = 0,
            CallsPerDay = 0,
            MaxRefusalsPerDay = 0,
            MaxConversationTurns = 0
        };

        Assert.True(settings.EffectiveCallsPerMinute >= 1);
        Assert.True(settings.EffectiveCallsPerDay >= 1);
        Assert.True(settings.EffectiveMaxRefusalsPerDay >= 3);
        Assert.True(settings.EffectiveMaxConversationTurns >= 2);
    }

    [Fact]
    public void AbsurdlyHighValuesAreCappedToo()
    {
        var settings = new TutoringBL.TutoringSettings
        {
            CallsPerMinute = 1_000_000,
            CallsPerDay = 1_000_000,
            MaxConversationTurns = 500
        };

        Assert.Equal(120, settings.EffectiveCallsPerMinute);
        Assert.Equal(5_000, settings.EffectiveCallsPerDay);
        // The AI service itself rejects a turn above 10, so our cap cannot exceed it.
        Assert.Equal(10, settings.EffectiveMaxConversationTurns);
    }

    [Fact]
    public void TheConversationTurnCapNeverExceedsWhatTheServiceAccepts()
    {
        // turn is 1–10 on the wire; a cap of 11 would make the last turn a 422.
        Assert.True(new TutoringBL.TutoringSettings { MaxConversationTurns = 99 }
            .EffectiveMaxConversationTurns <= 10);
    }

    [Fact]
    public void HistoryLimitsNeverExceedWhatTheServiceReads()
    {
        // The conversation endpoint accepts only 5 history items; sending more is a 422.
        var settings = new TutoringBL.TutoringSettings { LessonHistoryItems = 50, MistakeItems = 50 };

        Assert.Equal(5, settings.EffectiveLessonHistoryItems);
        Assert.Equal(5, settings.EffectiveMistakeItems);
    }
}
