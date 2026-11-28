using Shared.Tutoring;
using Shared.Tutoring.Contracts;

namespace Tutoring.Tests;

/// <summary>
/// The home screen is the screen a learner sees most, and it is the one place in the
/// AI surface where no model runs at all — the documented endpoint is a handful of
/// if-statements over the learner context.
///
/// That is why these rules live in Shared and are tested here: the direct path
/// applies them itself rather than paying a model to re-derive "they have a lesson in
/// progress, so offer to resume it". Both paths therefore produce the same four
/// fields that matter, and nothing downstream can tell which one answered.
/// </summary>
public class HomeRecommendationRuleTests
{
    private static AiHomeRecommendationResponse Apply(
        AiLearningContext context, int dailyGoalRemaining = 1) =>
        HomeRecommendationRules.Apply(new AiHomeRecommendationRequest
        {
            Context = context,
            DailyGoalRemaining = dailyGoalRemaining
        });

    [Fact]
    public void ALessonInProgressBecomesAResumeCard()
    {
        var result = Apply(new AiLearningContext
        {
            CurrentLesson = "الدائرة المغلقة",
            LessonProgress = "3/5"
        });

        Assert.Equal("continue_learning", result.ContinueLearning.Action);
        Assert.Equal(AiHomeActivityTypes.Lesson, result.ContinueLearning.ActivityType);
        Assert.Equal("continue", result.ContinueLearning.NextAction);
        Assert.Equal("الدائرة المغلقة", result.ContinueLearning.TargetConcept);
    }

    [Fact]
    public void ALessonWithNoProgressIsAContinueNotAResume()
    {
        var result = Apply(new AiLearningContext { CurrentLesson = "الدائرة المغلقة" });

        // A lesson with no progress label is one they have not started. Calling that
        // "resume" would quote a position they never reached.
        Assert.Equal(AiHomeActivityTypes.Lesson, result.ContinueLearning.ActivityType);
        Assert.DoesNotContain("Resume", result.ContinueLearning.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void WithNoLessonButAKnownGapTheCardBecomesPractice()
    {
        var result = Apply(new AiLearningContext { KnowledgeGaps = ["المقاومة"] });

        Assert.Equal(AiHomeActivityTypes.Practice, result.ContinueLearning.ActivityType);
        Assert.Equal("practice", result.ContinueLearning.NextAction);
        Assert.Equal("المقاومة", result.ContinueLearning.TargetConcept);
    }

    [Fact]
    public void AResumableLessonOutranksAGap()
    {
        var result = Apply(new AiLearningContext
        {
            CurrentLesson = "الدائرة المغلقة",
            LessonProgress = "3/5",
            KnowledgeGaps = ["المقاومة"]
        });

        // Finishing something already started beats starting something new. The gap
        // still drives the daily mission below.
        Assert.Equal(AiHomeActivityTypes.Lesson, result.ContinueLearning.ActivityType);
        Assert.Equal(AiHomeActivityTypes.Game, result.DailyMission.ActivityType);
        Assert.Equal("المقاومة", result.DailyMission.TargetConcept);
    }

    [Fact]
    public void AnExplicitGapBeatsOneDerivedFromSignals()
    {
        var result = Apply(new AiLearningContext
        {
            KnowledgeGaps = ["المقاومة"],
            Signals = [new AiLearningSignal { Concept = "التوازي", Correct = false }]
        });

        // An explicit gap is computed from the whole history; a signal is one answer.
        Assert.Equal("المقاومة", result.ContinueLearning.TargetConcept);
    }

    [Fact]
    public void WithNoExplicitGapTheFirstWrongAnswerBecomesOne()
    {
        var result = Apply(new AiLearningContext
        {
            Signals =
            [
                new AiLearningSignal { Concept = "البطارية", Correct = true },
                new AiLearningSignal { Concept = "التوازي", Correct = false }
            ]
        });

        Assert.Equal("التوازي", result.ContinueLearning.TargetConcept);
        Assert.Equal(AiHomeActivityTypes.Practice, result.ContinueLearning.ActivityType);
    }

    [Fact]
    public void ACorrectAnswerIsNeverMistakenForAGap()
    {
        var result = Apply(new AiLearningContext
        {
            Signals = [new AiLearningSignal { Concept = "البطارية", Correct = true }]
        });

        Assert.Equal(AiHomeActivityTypes.Lesson, result.ContinueLearning.ActivityType);
        Assert.Equal(AiHomeActivityTypes.Challenge, result.DailyMission.ActivityType);
    }

    [Fact]
    public void LabErrorsSendTheMissionBackToTheLab()
    {
        var result = Apply(new AiLearningContext
        {
            KnowledgeGaps = ["المقاومة"],
            LabErrors = ["SHORT_CIRCUIT"]
        });

        // Presence of lab_errors still decides it on the wire — but the Tutoring module only
        // puts errors there that passed the relevance threshold, so presence now means
        // "a relevant lab error" (see LabErrorRelevanceTests).
        Assert.Equal(AiHomeActivityTypes.Lab, result.DailyMission.ActivityType);
        Assert.Equal(AiHomeNextActions.StartLab, result.DailyMission.NextAction);
    }

    [Fact]
    public void ALabMissionTargetsTheFaultsConcept_NotTheGap()
    {
        var result = Apply(new AiLearningContext
        {
            KnowledgeGaps = ["المقاومة"],
            LabErrors = ["reversed_polarity"],
            LabErrorDetails = [new AiLabError { Code = "reversed_polarity", Concept = "polarity", Severity = "Medium" }]
        });

        Assert.Equal("polarity", result.DailyMission.TargetConcept);
    }

    [Fact]
    public void AFinishedDailyGoalOnlyChangesTheWordingNotTheActivity()
    {
        var withGoal = Apply(new AiLearningContext { KnowledgeGaps = ["المقاومة"] }, dailyGoalRemaining: 1);
        var goalDone = Apply(new AiLearningContext { KnowledgeGaps = ["المقاومة"] }, dailyGoalRemaining: 0);

        Assert.Equal(withGoal.DailyMission.ActivityType, goalDone.DailyMission.ActivityType);
        Assert.NotEqual(withGoal.DailyMission.Reason, goalDone.DailyMission.Reason);
        Assert.Contains("just for fun", goalDone.DailyMission.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ABrandNewLearnerStillGetsTwoUsableCards()
    {
        var result = Apply(new AiLearningContext());

        // Nothing known at all is the state a first-run home screen is in, and it must
        // not render blank.
        Assert.Equal("continue_learning", result.ContinueLearning.Action);
        Assert.Equal("daily_mission", result.DailyMission.Action);
        Assert.NotEmpty(result.ContinueLearning.NextAction);
        Assert.NotEmpty(result.DailyMission.NextAction);
    }

    [Fact]
    public void ThePseudonymIsEchoedBackUntouched()
    {
        var result = Apply(new AiLearningContext { LearnerId = "a1b2c3" });

        // Echoed, never derived: it is the only learner identifier in the payload and
        // it is a pseudonym we minted.
        Assert.Equal("a1b2c3", result.LearnerId);
    }

    [Fact]
    public void EveryActivityTypeGetsACoherentNextAction()
    {
        Assert.Equal("play_game", HomeRecommendationRules.DefaultNextAction(AiHomeActivityTypes.Game));
        Assert.Equal("practice", HomeRecommendationRules.DefaultNextAction(AiHomeActivityTypes.Practice));
        Assert.Equal("continue", HomeRecommendationRules.DefaultNextAction(AiHomeActivityTypes.Lesson));
        Assert.Equal("start_challenge", HomeRecommendationRules.DefaultNextAction(AiHomeActivityTypes.Challenge));
        // Fixed 2026-10-05: lab used to fall through to start_challenge.
        Assert.Equal("start_lab", HomeRecommendationRules.DefaultNextAction(AiHomeActivityTypes.Lab));
    }

    [Fact]
    public void WhitespaceIsNotAConcept()
    {
        var result = Apply(new AiLearningContext
        {
            CurrentLesson = "   ",
            KnowledgeGaps = ["  ", "المقاومة"]
        });

        // A blank string would otherwise become the card's title.
        Assert.Equal("المقاومة", result.ContinueLearning.TargetConcept);
    }
}
