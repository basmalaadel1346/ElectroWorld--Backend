using GamificationBL.DTOs;
using GamificationBL.Services;

namespace Gamification.Tests;

/// <summary>
/// The pure half of game sessions: how a reported result becomes a score. The reward
/// rules (daily cap, minimum play time, idempotent finish) need the database and are
/// covered by Tests/Integration.Tests.
/// </summary>
public class GameSessionRuleTests
{
    [Fact]
    public void AnExplicitPercentageIsTakenAsIs()
    {
        var (score, correct, total) = GameSessionService.ResolveResult(new FinishGameSessionRequestDto { ScorePercentage = 70 });

        Assert.Equal(70, score);
        Assert.Null(correct);
        Assert.Null(total);
    }

    [Fact]
    public void ThePercentageIsComputedFromCountsWhenNotSent()
    {
        var (score, correct, total) = GameSessionService.ResolveResult(
            new FinishGameSessionRequestDto { CorrectAnswers = 2, TotalQuestions = 3 });

        Assert.Equal(67, score);   // 66.67, rounded half away from zero
        Assert.Equal(2, correct);
        Assert.Equal(3, total);
    }

    [Theory]
    [InlineData(101, null, null)]
    [InlineData(-1, null, null)]
    [InlineData(null, 5, 4)]       // more right answers than questions
    [InlineData(null, 1, 0)]       // zero questions
    [InlineData(null, null, null)] // nothing to score
    public void AnImpossibleResultIsRejected_NotQuietlyFixed(int? score, int? correct, int? total) =>
        Assert.Throws<ArgumentException>(() => GameSessionService.ResolveResult(
            new FinishGameSessionRequestDto { ScorePercentage = score, CorrectAnswers = correct, TotalQuestions = total }));

    [Theory]
    [InlineData(365, 365)]
    [InlineData(0, 0)]        // keep forever
    [InlineData(-5, 0)]
    [InlineData(1, 7)]        // never inside the window the daily cap and the recent games read
    [InlineData(99_999, 3_650)]
    public void TheRetentionPeriodIsClamped_AndZeroMeansKeep(int configured, int effective) =>
        Assert.Equal(effective, new GamificationBL.GamificationSettings { GameSessionRetentionDays = configured }
            .EffectiveGameSessionRetentionDays);

    [Fact]
    public void TheDefaultsKeepAYear_AndSweepHourly()
    {
        var settings = new GamificationBL.GamificationSettings();

        Assert.Equal(365, settings.EffectiveGameSessionRetentionDays);
        Assert.Equal(TimeSpan.FromHours(1), settings.GameSessionSweepInterval);
        Assert.Equal(TimeSpan.FromMinutes(5), new GamificationBL.GamificationSettings { GameSessionSweepIntervalMinutes = 0 }.GameSessionSweepInterval);
    }
}
