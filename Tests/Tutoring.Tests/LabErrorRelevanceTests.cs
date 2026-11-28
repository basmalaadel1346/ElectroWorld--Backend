using Shared.Tutoring;
using TutoringBL;
using TutoringBL.Services.CircuitLab;

namespace Tutoring.Tests;

/// <summary>
/// The relevance score that decides whether a lab error earns the daily mission. It replaced
/// "any recent lab error wins", so these tests pin both directions: what still sends a
/// learner back to the lab, and what no longer does.
/// </summary>
public class LabErrorRelevanceTests
{
    private static readonly DateTime Now = new(2026, 10, 5, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan HalfLife = TimeSpan.FromHours(72);

    private static int Score(
        string severity = CircuitErrorSeverities.High,
        int occurrences = 1,
        double hoursAgo = 0,
        bool unresolved = true,
        bool related = false) =>
        LabErrorRelevance.Score(
            new LabErrorSignals(severity, occurrences, Now.AddHours(-hoursAgo), unresolved, related), Now, HalfLife);

    // ------------------------------------------------------------ the factors

    [Fact]
    public void MoreSevereFaultsScoreHigher()
    {
        Assert.True(Score(CircuitErrorSeverities.High) > Score(CircuitErrorSeverities.Medium));
        Assert.True(Score(CircuitErrorSeverities.Medium) > Score(CircuitErrorSeverities.Low));
    }

    [Fact]
    public void RecencyHalvesEveryHalfLife_AndAFutureTimestampCountsAsNow()
    {
        Assert.Equal(1.0, LabErrorRelevance.Recency(TimeSpan.Zero, HalfLife));
        Assert.Equal(0.5, LabErrorRelevance.Recency(HalfLife, HalfLife), 6);
        Assert.Equal(0.25, LabErrorRelevance.Recency(HalfLife * 2, HalfLife), 6);
        Assert.Equal(1.0, LabErrorRelevance.Recency(TimeSpan.FromHours(-5), HalfLife));

        Assert.True(Score(hoursAgo: 1) > Score(hoursAgo: 48));
    }

    [Fact]
    public void AFixedFaultIsWorthAQuarterOfAnUnresolvedOne()
    {
        Assert.Equal(48, Score(unresolved: true));
        Assert.Equal(12, Score(unresolved: false));
    }

    [Fact]
    public void RepetitionRaisesTheScore_UpToTheThirdTime()
    {
        Assert.Equal(0.6, LabErrorRelevance.Frequency(1));
        Assert.Equal(0.8, LabErrorRelevance.Frequency(2), 6);
        Assert.Equal(1.0, LabErrorRelevance.Frequency(3));
        Assert.Equal(1.0, LabErrorRelevance.Frequency(30));
    }

    [Fact]
    public void AFaultOnTheLessonTheyAreOnCountsMore()
    {
        Assert.True(Score(related: true) > Score(related: false));
    }

    // ------------------------------------------------------------ the documented outcomes

    [Theory]
    [InlineData(CircuitErrorSeverities.High, 1, false, 48)]    // one fresh High fault: lab
    [InlineData(CircuitErrorSeverities.Medium, 1, false, 36)]  // one fresh Medium fault: lab
    [InlineData(CircuitErrorSeverities.Low, 1, false, 24)]     // one fresh Low slip: NOT lab
    [InlineData(CircuitErrorSeverities.Low, 1, true, 30)]      // …unless it is on the current lesson
    [InlineData(CircuitErrorSeverities.Low, 2, false, 32)]     // …or it happened twice
    public void TheExamplesInTheClassSummaryHold(string severity, int occurrences, bool related, int expected) =>
        Assert.Equal(expected, Score(severity, occurrences, related: related));

    [Fact]
    public void AFixedFaultNeverReachesTheDefaultThreshold()
    {
        var best = Score(CircuitErrorSeverities.High, occurrences: 5, unresolved: false, related: true);

        Assert.True(best < new TutoringSettings().EffectiveLabErrorRelevanceThreshold, $"scored {best}");
    }

    [Fact]
    public void ASingleHighFaultStopsWinningAfterAboutTwoDays()
    {
        var threshold = new TutoringSettings().EffectiveLabErrorRelevanceThreshold;

        Assert.True(Score(hoursAgo: 40) >= threshold);
        Assert.True(Score(hoursAgo: 60) < threshold);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-10, 1)]
    [InlineData(30, 30)]
    [InlineData(500, 100)]
    public void TheThresholdIsClamped_AndNeverZero(int configured, int effective) =>
        Assert.Equal(effective, new TutoringSettings { LabErrorRelevanceThreshold = configured }.EffectiveLabErrorRelevanceThreshold);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(72, 72)]
    [InlineData(100_000, 720)]
    public void TheHalfLifeIsClamped(int configured, int effectiveHours) =>
        Assert.Equal(TimeSpan.FromHours(effectiveHours), new TutoringSettings { LabErrorHalfLifeHours = configured }.LabErrorHalfLife);

    // ------------------------------------------------------------ closeness to current work

    [Fact]
    public void AFaultIsRelatedWhenItsConceptIsInTheCurrentLessonOrGap()
    {
        Assert.True(LabErrorRelevance.IsRelatedToCurrentWork("polarity", [], "LED polarity basics", null));
        Assert.True(LabErrorRelevance.IsRelatedToCurrentWork("polarity", [], null, "Polarity"));
    }

    [Fact]
    public void AFaultIsRelatedWhenItWasHitWhileBuildingTheCurrentLesson()
    {
        // The app sends the lesson title as the attempt's concept; that is the common case
        // for an Arabic lesson title that no English catalogue concept would ever match.
        Assert.True(LabErrorRelevance.IsRelatedToCurrentWork("polarity", ["الدائرة المغلقة"], "الدائرة المغلقة", null));
    }

    [Fact]
    public void WithNothingCurrentNothingIsRelated()
    {
        Assert.False(LabErrorRelevance.IsRelatedToCurrentWork("polarity", ["polarity"], null, null));
        Assert.False(LabErrorRelevance.IsRelatedToCurrentWork("polarity", [], "Ohm's law", "resistance"));
    }

    // ------------------------------------------------------------ the aggregated context

    private static LabErrorOccurrence Hit(long attempt, string code, double hoursAgo, bool resolved = false, string concept = "LED") =>
        new(attempt, concept, code, Now.AddHours(-hoursAgo), resolved);

    private static CircuitLabContext Build(params LabErrorOccurrence[] history) =>
        CircuitLabContext.Build(history, CircuitCatalogueSnapshot.Fallback(), Now, null, null, threshold: 30, HalfLife);

    [Fact]
    public void OccurrencesAreAggregatedPerCode_AndTheLatestDecidesUnresolved()
    {
        var lab = Build(
            Hit(1, "reversed_polarity", 30, resolved: true),
            Hit(2, "reversed_polarity", 5, resolved: false),
            Hit(3, "missing_resistor", 3, resolved: false),
            Hit(4, "missing_resistor", 1, resolved: true));

        var polarity = lab.Find("reversed_polarity")!;
        Assert.Equal(2, polarity.Occurrences);
        Assert.True(polarity.Unresolved);
        Assert.Equal(2, polarity.LatestAttemptId);
        Assert.Equal(5, polarity.HoursSinceLastSeen);

        var resistor = lab.Find("missing_resistor")!;
        Assert.False(resistor.Unresolved);
    }

    [Fact]
    public void TheTargetIsTheMostRelevantError_NotTheMostRecent()
    {
        var lab = Build(
            Hit(1, "switch_open", 0.1),          // newest, but Low
            Hit(2, "short_circuit", 6),          // High
            Hit(3, "short_circuit", 20));

        Assert.Equal("short_circuit", lab.Target!.Error.Code);
        Assert.DoesNotContain(lab.Relevant, e => e.Error.Code == "switch_open");
        Assert.Contains(lab.Errors, e => e.Error.Code == "switch_open");
    }

    [Fact]
    public void CodesTheCatalogueNoLongerHasAreLeftOut()
    {
        var lab = Build(Hit(1, "retired_code", 1), Hit(2, "short_circuit", 1));

        Assert.Single(lab.Errors);
        Assert.Null(lab.Find("retired_code"));
    }

    [Fact]
    public void NothingRelevantMeansNoTarget_AndNoDetailsForNoHistory()
    {
        Assert.Null(Build(Hit(1, "battery_empty", 1)).Target);
        Assert.Null(CircuitLabContext.Empty.Target);
        Assert.Null(CircuitLabContext.Empty.ToWireDetails());
    }

    [Fact]
    public void TheWireDetailsCarryWhatTheScoreWasBuiltFrom()
    {
        var detail = Assert.Single(Build(Hit(7, "overvoltage", 2))!.ToWireDetails()!);

        Assert.Equal("overvoltage", detail.Code);
        Assert.Equal("voltage", detail.Concept);
        Assert.Equal(CircuitErrorSeverities.High, detail.Severity);
        Assert.Equal(1, detail.Occurrences);
        Assert.Equal(2, detail.HoursSinceLastSeen);
        Assert.True(detail.Unresolved);
        Assert.InRange(detail.Relevance, 30, 100);
    }
}
