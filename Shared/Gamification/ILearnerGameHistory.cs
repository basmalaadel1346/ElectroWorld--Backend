namespace Shared.Gamification;

/// <summary>
/// The games a learner played recently — what the recommendation endpoints need to
/// stop offering the same game twice in a row, and to know what was just practised.
///
/// In Shared for the same reason as <see cref="ILearnerRewardsReader"/>: Tutoring builds
/// the AI's picture of a learner and must not reference GamificationBL to do it. When
/// the Gamification module is absent, <see cref="NullLearnerGameHistory"/> answers
/// "nothing played" and the recommendations simply have less to go on.
/// </summary>
public interface ILearnerGameHistory
{
    /// <summary>Most recent first, finished sessions only, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<LearnerGamePlayed>> GetRecentAsync(
        Guid userId, int limit, CancellationToken cancellationToken = default);
}

/// <param name="GameType">One of the AI's game types (matching, memory, sort …).</param>
/// <param name="Mode">game | practice — how the session was started.</param>
/// <param name="Concept">The concept it drilled, or null.</param>
/// <param name="ScorePercentage">0–100.</param>
/// <param name="FinishedAt">UTC.</param>
public sealed record LearnerGamePlayed(
    string GameType,
    string Mode,
    string? Concept,
    int ScorePercentage,
    DateTime FinishedAt);

public sealed class NullLearnerGameHistory : ILearnerGameHistory
{
    public static readonly NullLearnerGameHistory Instance = new();

    public Task<IReadOnlyList<LearnerGamePlayed>> GetRecentAsync(
        Guid userId, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<LearnerGamePlayed>>([]);
}
