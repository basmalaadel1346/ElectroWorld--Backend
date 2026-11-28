using AssessmentBL;
using AssessmentBL.Services;

namespace Assessment.Tests;

/// <summary>
/// How one placement stage is scored, and what makes a level "mastered".
///
/// These rules used to live inside the exhaustive placement engine, which also wrote
/// rows. They moved to <see cref="PlacementStageScoring"/> when the test became
/// adaptive — the rule that decides where a child starts learning should be readable
/// on its own.
/// </summary>
public class PlacementStageScoringTests
{
    private const decimal Pass = 75m;

    private static PlacementStageScore Grade(
        IReadOnlyDictionary<int, int> points, params int[] wrong) =>
        PlacementStageScoring.Grade(points, wrong.ToHashSet(), Pass);

    private static Dictionary<int, int> OnePointEach(params int[] questionIds) =>
        questionIds.ToDictionary(id => id, _ => 1);

    [Fact]
    public void EverythingRight_MastersTheLevel()
    {
        var score = Grade(OnePointEach(1, 2, 3, 4));

        Assert.True(score.Mastered);
        Assert.Equal(100m, score.ScorePercentage);
        Assert.Equal(4, score.CorrectAnswers);
        Assert.Equal(4, score.EarnedPoints);
    }

    [Fact]
    public void TheThresholdIsInclusive()
    {
        // 3 of 4 is exactly 75%, and 75% passes. An exclusive comparison here would
        // make the documented "3 of 4" quietly wrong.
        var score = Grade(OnePointEach(1, 2, 3, 4), wrong: 4);

        Assert.Equal(75m, score.ScorePercentage);
        Assert.True(score.Mastered);
    }

    [Fact]
    public void JustBelowTheThreshold_DoesNotMaster()
    {
        var score = Grade(OnePointEach(1, 2, 3, 4), 3, 4);

        Assert.Equal(50m, score.ScorePercentage);
        Assert.False(score.Mastered);
    }

    [Fact]
    public void QuestionsAreWeighedByPoints_NotCounted()
    {
        // Wrong on the three 1-point questions but right on the 9-point one: 1 of 4
        // questions, yet 9 of 12 points — 75%, mastered. Counting questions naively
        // would give the same 75% for the opposite (and much weaker) performance.
        var points = new Dictionary<int, int> { [1] = 1, [2] = 1, [3] = 1, [4] = 9 };

        var score = Grade(points, 1, 2, 3);

        Assert.Equal(75m, score.ScorePercentage);
        Assert.True(score.Mastered);
        Assert.Equal(1, score.CorrectAnswers);
        Assert.Equal(9, score.EarnedPoints);
        Assert.Equal(12, score.TotalPoints);
    }

    [Fact]
    public void GettingOnlyTheLightQuestionsRight_DoesNotMaster()
    {
        // The mirror image: 3 of 4 questions but 3 of 12 points.
        var points = new Dictionary<int, int> { [1] = 1, [2] = 1, [3] = 1, [4] = 9 };

        var score = Grade(points, wrong: 4);

        Assert.Equal(25m, score.ScorePercentage);
        Assert.False(score.Mastered);
    }

    [Fact]
    public void AStageWithNoQuestions_CannotBeMastered()
    {
        // Same rule that makes a level without an assessment a wall: nothing was
        // demonstrated, so nothing may be concluded, and the learner is not advanced
        // past it.
        var score = PlacementStageScoring.Grade(new Dictionary<int, int>(), new HashSet<int>(), Pass);

        Assert.False(score.Mastered);
        Assert.Equal(0m, score.ScorePercentage);
    }

    [Fact]
    public void EverythingWrong_ScoresZero_AndIsStillAGradedStage()
    {
        var score = Grade(OnePointEach(1, 2, 3), 1, 2, 3);

        Assert.Equal(0m, score.ScorePercentage);
        Assert.Equal(0, score.CorrectAnswers);
        Assert.False(score.Mastered);
        Assert.Equal(3, score.QuestionsAsked);
    }

    [Fact]
    public void TheScoreIsRoundedToTwoPlaces_AwayFromZero()
    {
        // 1 of 3 is 33.333…; the stored column is decimal(5,2).
        Assert.Equal(33.33m, Grade(OnePointEach(1, 2, 3), 2, 3).ScorePercentage);

        // 2 of 3 is 66.666…
        Assert.Equal(66.67m, Grade(OnePointEach(1, 2, 3), wrong: 3).ScorePercentage);
    }
}

/// <summary>The placement settings, above all the cap the adaptive test exists to honour.</summary>
public class PlacementSettingsTests
{
    [Fact]
    public void Defaults_CapTheTestAtTwentyQuestions()
    {
        var settings = new AssessmentSettings();

        // THE number. The old exhaustive test had no cap at all: 40 levels × 4
        // questions was 160 questions before a learner could enter the app.
        Assert.Equal(20, settings.EffectivePlacementMaxQuestions);
        Assert.Equal(3, settings.EffectivePlacementQuestionsPerStage);
        Assert.Equal(75m, settings.EffectivePlacementPassPercentage);
        Assert.Equal(4, settings.EffectivePlacementQuestionsPerLevel);
        Assert.Equal(4000, settings.EffectiveEssayAnswerMaxLength);
    }

    [Fact]
    public void MisconfiguredValues_AreClamped()
    {
        var settings = new AssessmentSettings
        {
            PlacementQuestionsPerLevel = 0,
            PlacementPassPercentage = 500,
            PlacementMaxQuestions = 0,
            PlacementQuestionsPerStage = 0,
            EssayAnswerMaxLength = -1
        };

        Assert.Equal(1, settings.EffectivePlacementQuestionsPerLevel);
        Assert.Equal(100m, settings.EffectivePlacementPassPercentage);
        // A cap of 0 would mean a test that can ask nothing, so it clamps UP.
        Assert.Equal(3, settings.EffectivePlacementMaxQuestions);
        Assert.Equal(1, settings.EffectivePlacementQuestionsPerStage);
        Assert.Equal(100, settings.EffectiveEssayAnswerMaxLength);
    }

    [Fact]
    public void AStageCanNeverBeBiggerThanTheWholeBudget()
    {
        var settings = new AssessmentSettings { PlacementMaxQuestions = 5, PlacementQuestionsPerStage = 50 };

        Assert.True(settings.EffectivePlacementQuestionsPerStage <= settings.EffectivePlacementMaxQuestions);
    }

    [Fact]
    public void AnAbsurdlyHighCapIsStillBounded()
        => Assert.Equal(200, new AssessmentSettings { PlacementMaxQuestions = 100_000 }
            .EffectivePlacementMaxQuestions);
}
