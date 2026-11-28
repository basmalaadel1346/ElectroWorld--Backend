namespace Shared.Gamification;

/// <summary>
/// The learner's gamification standing, for modules that need to DESCRIBE it
/// rather than change it — a tutoring prompt mentioning a streak, a home card
/// showing a balance.
///
/// Separate from <see cref="ILearningRewards"/>, which grants: a module that only
/// wants to read a streak should not be holding the thing that can extend one.
/// </summary>
public interface ILearnerRewardsReader
{
    /// <summary>
    /// The learner's standing, or <see cref="LearnerRewardsSnapshot.None"/> when
    /// they have earned nothing yet or the module is not configured. Never throws:
    /// a tutoring answer must not fail because a streak could not be read.
    /// </summary>
    Task<LearnerRewardsSnapshot> GetSnapshotAsync(
        Guid userId, CancellationToken cancellationToken = default);
}

/// <param name="SparksBalance">Spendable Sparks.</param>
/// <param name="LifetimeSparks">Every Spark ever earned — the closest thing to "XP".</param>
/// <param name="CurrentStreakDays">Consecutive active days.</param>
public sealed record LearnerRewardsSnapshot(
    int SparksBalance,
    int LifetimeSparks,
    int CurrentStreakDays)
{
    public static LearnerRewardsSnapshot None { get; } = new(0, 0, 0);
}

/// <summary>Used when the Gamification module is not registered.</summary>
public sealed class NullLearnerRewardsReader : ILearnerRewardsReader
{
    public static readonly NullLearnerRewardsReader Instance = new();

    public Task<LearnerRewardsSnapshot> GetSnapshotAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(LearnerRewardsSnapshot.None);
}
