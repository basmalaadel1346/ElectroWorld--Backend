namespace GamificationBL;

/// <summary>
/// What each thing is worth, bound from the "Gamification" configuration
/// section. Every value has a safe default, so the section is optional — and
/// every one of them is a tuning knob a designer will want to turn without a
/// deploy.
/// </summary>
public sealed class GamificationSettings
{
    public const string SectionName = "Gamification";

    /// <summary>Sparks for finishing a lesson.</summary>
    public int LessonCompletedSparks { get; set; } = 5;

    /// <summary>Sparks for the first pass of a quiz. A failed attempt and a repeat pay nothing.</summary>
    public int QuizCompletedSparks { get; set; } = 5;

    /// <summary>Extra Sparks for a quiz answered with no mistakes at all.</summary>
    public int PerfectScoreBonusSparks { get; set; } = 10;

    /// <summary>Sparks for finishing the first-run placement test.</summary>
    public int PlacementCompletedSparks { get; set; } = 20;

    /// <summary>Sparks for passing a level-skip challenge.</summary>
    public int LevelSkipPassedSparks { get; set; } = 25;

    /// <summary>The reward box for keeping a streak this many days.</summary>
    public int StreakMilestoneDays { get; set; } = 7;

    public int StreakMilestoneSparks { get; set; } = 50;

    /// <summary>
    /// Freezes a learner may hold at once. Two is the deliberate ceiling: enough
    /// to survive a bad week, not enough to buy ten and disappear for ten days,
    /// which would turn the streak into something that no longer measures a habit.
    /// </summary>
    public int MaxStreakFreezes { get; set; } = 2;

    /// <summary>
    /// How long after a boost expires an attempt it covered may still be submitted and keep the
    /// multiplier: a quiz that started inside the window is worth what the shop sold it as, even
    /// if the learner finishes a little late. Never a way to carry a boost onto a later quiz.
    /// </summary>
    public int BoostFinishGraceMinutes { get; set; } = 30;

    /// <summary>Sparks for finishing a game session.</summary>
    public int GameCompletedSparks { get; set; } = 3;

    /// <summary>
    /// Finished games per day that pay Sparks. Games are short and the score is the
    /// app's own claim, so without a cap a loop of start/finish would be the cheapest
    /// way to fill a wallet. Past the cap a game still counts — it is recorded and feeds
    /// the recommendations — it just earns nothing.
    /// </summary>
    public int MaxRewardedGamesPerDay { get; set; } = 10;

    /// <summary>
    /// Shortest play time, by the server's clock, that pays. A session finished three
    /// seconds after it started was not played.
    /// </summary>
    public int MinGameSecondsForReward { get; set; } = 20;

    /// <summary>
    /// How long a started session may stay open. Past it the session is Abandoned and
    /// can no longer be finished — a result reported hours later is not about the game
    /// that was started.
    /// </summary>
    public int GameSessionMaxMinutes { get; set; } = 120;

    /// <summary>
    /// Days a game session is kept, counted from when it started. 0 = kept forever.
    /// The history feeds the AI recommendations with the newest few games only, and the
    /// daily cap reads today's; a year covers every honest use while stopping the table
    /// growing by a row per game forever. Sparks already paid live in the wallet ledger
    /// and are not touched.
    /// </summary>
    public int GameSessionRetentionDays { get; set; } = 365;

    /// <summary>
    /// How often the game-session sweep runs: it closes sessions left InProgress past
    /// <see cref="GameSessionMaxMinutes"/> and purges sessions past
    /// <see cref="GameSessionRetentionDays"/>.
    /// </summary>
    public int GameSessionSweepIntervalMinutes { get; set; } = 60;

    public int EffectiveGameCompletedSparks => Math.Clamp(GameCompletedSparks, 0, 10_000);

    public int EffectiveMaxRewardedGamesPerDay => Math.Clamp(MaxRewardedGamesPerDay, 0, 200);

    public TimeSpan MinGameDurationForReward => TimeSpan.FromSeconds(Math.Clamp(MinGameSecondsForReward, 0, 3_600));

    public TimeSpan GameSessionMaxDuration => TimeSpan.FromMinutes(Math.Clamp(GameSessionMaxMinutes, 5, 1_440));

    /// <summary>
    /// 0 (or negative) = keep forever. Otherwise at least 7 days — never inside the window the
    /// daily cap and the recent-games context read — and at most ten years.
    /// </summary>
    public int EffectiveGameSessionRetentionDays =>
        GameSessionRetentionDays <= 0 ? 0 : Math.Clamp(GameSessionRetentionDays, 7, 3_650);

    public TimeSpan GameSessionSweepInterval => TimeSpan.FromMinutes(Math.Clamp(GameSessionSweepIntervalMinutes, 5, 1_440));

    public int EffectiveLessonCompletedSparks => Math.Clamp(LessonCompletedSparks, 0, 10_000);

    public int EffectiveQuizCompletedSparks => Math.Clamp(QuizCompletedSparks, 0, 10_000);

    public int EffectivePerfectScoreBonusSparks => Math.Clamp(PerfectScoreBonusSparks, 0, 10_000);

    public int EffectivePlacementCompletedSparks => Math.Clamp(PlacementCompletedSparks, 0, 10_000);

    public int EffectiveLevelSkipPassedSparks => Math.Clamp(LevelSkipPassedSparks, 0, 10_000);

    public int EffectiveStreakMilestoneDays => Math.Clamp(StreakMilestoneDays, 2, 365);

    public int EffectiveStreakMilestoneSparks => Math.Clamp(StreakMilestoneSparks, 0, 10_000);

    public byte EffectiveMaxStreakFreezes => (byte)Math.Clamp(MaxStreakFreezes, 0, 10);

    public TimeSpan EffectiveBoostFinishGrace => TimeSpan.FromMinutes(Math.Clamp(BoostFinishGraceMinutes, 0, 1_440));
}
