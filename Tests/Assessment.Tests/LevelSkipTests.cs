using AssessmentBL;
using AssessmentBL.Services;
using AssessmentBL.Services.Constants;

namespace Assessment.Tests;

/// <summary>
/// The sampling rule of the level-skip challenge. Round-robin across the level's
/// lessons is the whole point: a child who only knows lesson one must not be able
/// to skip the level.
/// </summary>
public class LevelSkipSamplingTests
{
    private static readonly int[][] ThreeLessons =
    [
        [101, 102, 103, 104],
        [201, 202, 203, 204],
        [301, 302, 303, 304]
    ];

    private static List<int> Take(int count, int rotation = 0) =>
        LevelSkipEngine.TakeRoundRobin(
            ThreeLessons.Select(p => (IReadOnlyList<int>)p).ToList(), count, rotation);

    [Fact]
    public void Questions_AreSpreadAcrossLessons_NotTakenLessonByLesson()
    {
        // The first three picks come from three different lessons.
        Assert.Equal(new[] { 101, 201, 301 }, Take(3).ToArray());

        // And ten picks cover all three lessons rather than draining the first.
        var ten = Take(10);
        Assert.Equal(10, ten.Count);
        Assert.Equal(4, ten.Count(id => id < 200));
        Assert.Equal(3, ten.Count(id => id is >= 200 and < 300));
        Assert.Equal(3, ten.Count(id => id >= 300));
    }

    [Fact]
    public void ARetake_DrawsADifferentPaper()
    {
        var first = Take(3);
        var second = Take(3, rotation: 1);

        Assert.Equal(new[] { 101, 201, 301 }, first.ToArray());
        Assert.Equal(new[] { 102, 202, 302 }, second.ToArray());
    }

    [Fact]
    public void ARotation_LargerThanAPool_Wraps()
    {
        // Four questions per lesson, rotated five: wraps back to the second.
        Assert.Equal(new[] { 102, 202, 302 }, Take(3, rotation: 5).ToArray());
    }

    [Fact]
    public void AskingForMoreThanExists_ReturnsEverythingOnce()
    {
        var all = Take(100);

        Assert.Equal(12, all.Count);
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void UnevenLessons_DoNotStallOnTheShortOne()
    {
        var pools = new List<IReadOnlyList<int>> { new[] { 101 }, new[] { 201, 202, 203 } };

        // Lesson one runs out after its single question; the rest come from two.
        Assert.Equal(new[] { 101, 201, 202, 203 }, LevelSkipEngine.TakeRoundRobin(pools, 10).ToArray());
    }

    [Fact]
    public void NoPools_YieldNothing()
        => Assert.Empty(LevelSkipEngine.TakeRoundRobin([], 10));

    // The approved rule: a full paper or none. Published lessons that can supply only nine
    // questions do not make a nine-question challenge — the challenge is not offered.
    [Fact]
    public void FullPaper_IsEmptyWhenThePublishedLessonsCannotFillIt()
    {
        var pools = new List<IReadOnlyList<int>> { new[] { 1, 2, 3, 4, 5 }, new[] { 6, 7, 8, 9 } };

        Assert.Empty(LevelSkipEngine.FullPaper(pools, required: 10));
    }

    [Fact]
    public void FullPaper_TakesExactlyTheRequiredCount()
    {
        var exact = new List<IReadOnlyList<int>> { new[] { 1, 2, 3, 4, 5 }, new[] { 6, 7, 8, 9, 10 } };
        var plenty = new List<IReadOnlyList<int>> { Enumerable.Range(1, 8).ToArray(), Enumerable.Range(11, 8).ToArray() };

        Assert.Equal(10, LevelSkipEngine.FullPaper(exact, required: 10).Count);
        Assert.Equal(10, LevelSkipEngine.FullPaper(plenty, required: 10).Count);
    }
}

/// <summary>The terms the challenge is played on, and that only it is timed.</summary>
public class QuizPlayRuleTests
{
    private static QuizPlayRules RulesFor(string quizType) =>
        new QuizRules(null!, Microsoft.Extensions.Options.Options.Create(new AssessmentSettings())).For(quizType);

    [Fact]
    public void ALevelSkipChallenge_RunsOnAClockAndHearts()
    {
        var rules = RulesFor(QuizTypes.LevelSkip);

        Assert.Equal(180, rules.TimeLimitSeconds);
        Assert.Equal((byte)3, rules.Hearts);
    }

    [Theory]
    [InlineData(QuizTypes.LessonQuiz)]
    [InlineData(QuizTypes.LevelAssessment)]
    [InlineData(QuizTypes.Placement)]
    [InlineData(QuizTypes.Standalone)]
    [InlineData(QuizTypes.LessonReview)]
    public void EveryOtherQuiz_IsUntimedAndHeartless(string quizType)
    {
        var rules = RulesFor(quizType);

        Assert.Null(rules.TimeLimitSeconds);
        Assert.Null(rules.Hearts);
        Assert.False(rules.HasRunOut(DateTime.UtcNow.AddYears(-1), DateTime.UtcNow));
    }

    [Fact]
    public void ATimedAttempt_RunsOutExactlyAtItsDeadline()
    {
        var rules = RulesFor(QuizTypes.LevelSkip);
        var startedAt = new DateTime(2026, 9, 21, 12, 0, 0, DateTimeKind.Utc);

        Assert.Equal(startedAt.AddSeconds(180), rules.ExpiresAt(startedAt));
        Assert.False(rules.HasRunOut(startedAt, startedAt.AddSeconds(180)));
        Assert.True(rules.HasRunOut(startedAt, startedAt.AddSeconds(181)));
    }

    [Fact]
    public void MisconfiguredValues_AreClamped()
    {
        var settings = new AssessmentSettings
        {
            LevelSkipQuestionCount = 0,
            LevelSkipTimeLimitSeconds = 1,
            LevelSkipHearts = 0,
            LevelSkipPassPercentage = 500
        };

        Assert.Equal(3, settings.EffectiveLevelSkipQuestionCount);
        Assert.Equal(30, settings.EffectiveLevelSkipTimeLimitSeconds);
        Assert.Equal((byte)1, settings.EffectiveLevelSkipHearts);
        Assert.Equal(100m, settings.EffectiveLevelSkipPassPercentage);
    }

    [Fact]
    public void Defaults_AreTenQuestionsThreeMinutesThreeHearts()
    {
        var settings = new AssessmentSettings();

        Assert.Equal(10, settings.EffectiveLevelSkipQuestionCount);
        Assert.Equal(180, settings.EffectiveLevelSkipTimeLimitSeconds);
        Assert.Equal((byte)3, settings.EffectiveLevelSkipHearts);
    }
}

/// <summary>
/// The status says WHY it is Unavailable, in fields an app or an author can read without
/// parsing Arabic — and says nothing extra when it is available.
/// </summary>
public class LevelSkipStatusShapeTests
{
    private static readonly System.Text.Json.JsonSerializerOptions ApiJson = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        // The API's own setting (Program.cs): a null field is left out.
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [Fact]
    public void NotEnoughQuestions_SaysHowManyOfHowMany()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new AssessmentBL.DTOs.LevelSkip.LevelSkipStatusDto
        {
            LevelId = 4,
            Status = AssessmentBL.DTOs.LevelSkip.LevelSkipStatuses.Unavailable,
            UnavailableReason = AssessmentBL.DTOs.LevelSkip.LevelSkipUnavailableReasons.NotEnoughQuestions,
            AvailableQuestions = 7,
            RequiredQuestions = 10
        }, ApiJson);

        Assert.Contains("\"unavailableReason\":\"NotEnoughQuestions\"", json);
        Assert.Contains("\"availableQuestions\":7", json);
        Assert.Contains("\"requiredQuestions\":10", json);
    }

    [Fact]
    public void AnAvailableChallengeCarriesNoReason()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new AssessmentBL.DTOs.LevelSkip.LevelSkipStatusDto
        {
            LevelId = 4,
            Status = AssessmentBL.DTOs.LevelSkip.LevelSkipStatuses.Available,
            QuestionCount = 10
        }, ApiJson);

        Assert.DoesNotContain("unavailableReason", json);
        Assert.DoesNotContain("availableQuestions", json);
        Assert.DoesNotContain("requiredQuestions", json);
    }

    [Fact]
    public void AnEmptyPaperRemembersWhatItNeeded()
    {
        var paper = LevelSkipPaper.Empty(visibleLessons: 3, required: 10);

        Assert.Empty(paper.QuestionIds);
        Assert.Equal(0, paper.AvailableQuestions);
        Assert.Equal(10, paper.RequiredQuestions);
        Assert.Equal(3, paper.VisibleLessons);
    }
}
