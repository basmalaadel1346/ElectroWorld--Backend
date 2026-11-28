using GamificationDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Gamification;

namespace GamificationBL.Services;

/// <summary>
/// Reads a learner's standing for modules that only want to mention it — a
/// tutoring prompt that says "you are on a 4-day streak", a home card showing a
/// balance.
///
/// Never throws. Every caller is describing something, not deciding it, and a
/// streak that could not be read must not cost a child their answer.
/// </summary>
public sealed class LearnerRewardsReaderService : ILearnerRewardsReader
{
    private readonly GamificationDbContext _db;
    private readonly ILogger<LearnerRewardsReaderService> _logger;

    public LearnerRewardsReaderService(
        GamificationDbContext db, ILogger<LearnerRewardsReaderService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<LearnerRewardsSnapshot> GetSnapshotAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        try
        {
            var wallet = await _db.LearnerWallets
                .AsNoTracking()
                .Where(w => w.UserId == userId)
                .Select(w => new LearnerRewardsSnapshot(
                    w.SparksBalance, w.LifetimeSparks, w.CurrentStreakDays))
                .FirstOrDefaultAsync(cancellationToken);

            // A learner who has earned nothing has no wallet yet, which is zeros
            // rather than an absence worth reporting.
            return wallet ?? LearnerRewardsSnapshot.None;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "The gamification snapshot for user {UserId} could not be read; reporting zeros.", userId);

            return LearnerRewardsSnapshot.None;
        }
    }
}
