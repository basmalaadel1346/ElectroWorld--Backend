using Microsoft.Extensions.Logging.Abstractions;
using Shared.Content;
using Shared.Gamification;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;
using TutoringBL.DTOs;
using TutoringBL.Services;
using TutoringBL.Services.CircuitLab;

namespace Tutoring.Tests;

/// <summary>
/// Every home card's button must do what the card says. A lab card used to fall through to
/// <c>start_challenge</c>; these tests make any activity type without its own next action —
/// on any of the three paths (shared rules, local fallback, the check on the FastAPI
/// answer) — a failing test.
/// </summary>
public class HomeCardContractTests
{
    private static readonly DateTime Now = new(2026, 10, 5, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void EveryActivityTypeHasItsOwnNextAction()
    {
        var pairs = AiHomeActivityTypes.All
            .Select(a => (Activity: a, Next: AiHomeActivityTypes.NextActionFor(a)))
            .ToList();

        Assert.All(pairs, p => Assert.Contains(p.Next, AiHomeNextActions.All));
        // One-to-one: two activities sharing a button is how lab ended up starting a challenge.
        Assert.Equal(pairs.Count, pairs.Select(p => p.Next).Distinct().Count());
        Assert.Equal(AiHomeNextActions.All.Count, AiHomeActivityTypes.All.Count);
        Assert.Equal(AiHomeNextActions.StartLab, AiHomeActivityTypes.NextActionFor(AiHomeActivityTypes.Lab));
        Assert.Null(AiHomeActivityTypes.NextActionFor("arcade"));
    }

    public static TheoryData<string> Contexts => new() { "empty", "lesson", "resume", "gap", "signal", "lab", "lab+gap+resume" };

    private static AiLearningContext Context(string name) => name switch
    {
        "lesson" => new AiLearningContext { CurrentLesson = "الدائرة المغلقة" },
        "resume" => new AiLearningContext { CurrentLesson = "الدائرة المغلقة", LessonProgress = "3/5" },
        "gap" => new AiLearningContext { KnowledgeGaps = ["المقاومة"] },
        "signal" => new AiLearningContext { Signals = [new AiLearningSignal { Concept = "التوازي", Correct = false }] },
        "lab" => new AiLearningContext { LabErrors = ["short_circuit"] },
        "lab+gap+resume" => new AiLearningContext
        {
            CurrentLesson = "الدائرة المغلقة", LessonProgress = "3/5", KnowledgeGaps = ["المقاومة"], LabErrors = ["short_circuit"]
        },
        _ => new AiLearningContext()
    };

    [Theory]
    [MemberData(nameof(Contexts))]
    public void TheSharedRulesPairEveryCardCorrectly(string name)
    {
        var result = HomeRecommendationRules.Apply(new AiHomeRecommendationRequest { Context = Context(name) });

        AssertPaired(result.ContinueLearning.ActivityType, result.ContinueLearning.NextAction);
        AssertPaired(result.DailyMission.ActivityType, result.DailyMission.NextAction);
    }

    private static LearnerSnapshot Snapshot(bool lessonInProgress = false) => new(
        Guid.NewGuid(), "ar", 10, 1,
        lessonInProgress
            ? new LearnerJourney([], new LessonSummary(6, 2, "الدائرة المغلقة", 1), 2, 5, 3)
            : LearnerJourney.Empty,
        [], LearnerRewardsSnapshot.None, AiAudienceHint.ForChild);

    private static CircuitLabContext Lab(params string[] codes) =>
        CircuitLabContext.Build(
            codes.Select((c, i) => new LabErrorOccurrence(10 + i, "LED", c, Now.AddHours(-1), false)),
            CircuitCatalogueSnapshot.Fallback(), Now, null, null, 30, TimeSpan.FromHours(72));

    private static LearnerEvidence Evidence(CircuitLabContext? lab = null) => new([], [], [], lab ?? CircuitLabContext.Empty);

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, false)]
    [InlineData(false, "المقاومة", false)]
    [InlineData(true, "المقاومة", true)]
    [InlineData(false, null, true)]
    public void TheLocalFallbackPairsEveryCardCorrectly(bool lessonInProgress, string? gap, bool lab)
    {
        var home = RecommendationService.LocalHome(
            Snapshot(lessonInProgress), Evidence(lab ? Lab("short_circuit") : null), gap, "ar");

        AssertPaired(home.ContinueLearning.ActivityType, home.ContinueLearning.NextAction);
        AssertPaired(home.DailyMission.ActivityType, home.DailyMission.NextAction);
    }

    // ------------------------------------------------------------ the check on the FastAPI answer

    private static HomeCardDto? Rewrite(AiHomeRecommendation card, LearnerEvidence evidence, bool isMission = true) =>
        RecommendationService.Rewrite(card, Snapshot(), evidence, gap: "المقاومة", "ar", isMission, NullLogger.Instance);

    [Fact]
    public void ALabCardFromTheServiceGetsStartLab_AndTheStoredFaultAsItsTarget()
    {
        // What the service actually sends back: its documented next actions have no start_lab.
        var card = Rewrite(
            new AiHomeRecommendation
            {
                Action = "daily_mission", ActivityType = "lab", NextAction = "start_challenge", TargetConcept = "المقاومة"
            },
            Evidence(Lab("reversed_polarity", "missing_resistor")))!;

        Assert.Equal(AiHomeActivityTypes.Lab, card.ActivityType);
        Assert.Equal(AiHomeNextActions.StartLab, card.NextAction);
        Assert.Equal("missing_resistor", card.TargetErrorCode);    // High beats Medium
        Assert.Equal("current limiting", card.TargetConcept);       // the fault, not the gap
        Assert.Equal(CircuitErrorSeverities.High, card.TargetErrorSeverity);
        Assert.Equal(11, card.TargetAttemptId);
        Assert.Contains("مقاومة", card.TargetErrorTitle);
    }

    [Fact]
    public void AMismatchedNextActionIsReplacedByTheOneTheActivityImplies()
    {
        var card = Rewrite(
            new AiHomeRecommendation { ActivityType = "game", NextAction = "start_lab", TargetConcept = "المقاومة" },
            Evidence())!;

        Assert.Equal(AiHomeNextActions.PlayGame, card.NextAction);
        Assert.Null(card.TargetErrorCode);
    }

    [Fact]
    public void AnUnknownActivityTypeIsRefused_SoTheLocalCardIsUsed() =>
        Assert.Null(Rewrite(new AiHomeRecommendation { ActivityType = "arcade", NextAction = "play" }, Evidence()));

    [Fact]
    public void ALabCardWithNothingRelevantToTargetIsRefused() =>
        // battery_empty once is Low and under the threshold: the service should not have
        // chosen lab, and a lab card with no fault to name would be a dead end.
        Assert.Null(Rewrite(new AiHomeRecommendation { ActivityType = "lab" }, Evidence(Lab("battery_empty"))));

    [Fact]
    public void AnUppercaseActivityFromTheServiceIsStillRecognised()
    {
        var card = Rewrite(new AiHomeRecommendation { ActivityType = "Practice" }, Evidence(), isMission: false)!;

        Assert.Equal(AiHomeActivityTypes.Practice, card.ActivityType);
        Assert.Equal(AiHomeNextActions.Practice, card.NextAction);
    }

    private static void AssertPaired(string activityType, string nextAction) =>
        Assert.Equal(AiHomeActivityTypes.NextActionFor(activityType), nextAction);
}
