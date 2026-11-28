using GamificationBL.Services.Constants;
using GamificationDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;

namespace GamificationBL.Services;

/// <summary>
/// Housekeeping for <c>Gamification.GameSessions</c>, run by <c>GameSessionSweepWorker</c>.
///
/// Two steps, in this order:
///
/// 1. <b>Close stale sessions.</b> A session still InProgress past
///    <c>Gamification:GameSessionMaxMinutes</c> can never be finished (FinishAsync answers
///    410), but without a sweep it stayed InProgress for ever when the learner never came
///    back — and showed that way in their history. It becomes Abandoned, which is what
///    starting another game or a late finish would have made it anyway.
/// 2. <b>Purge old sessions</b> started more than <c>Gamification:GameSessionRetentionDays</c>
///    ago (0 = keep). Sparks a game paid live in the wallet ledger, keyed "game:{id}" with no
///    foreign key, so deleting the session takes nothing from the learner.
///
/// Both run in small batches so the locks stay short, and both are safe on several
/// instances at once: each statement only matches rows that are still eligible.
/// </summary>
public sealed class GameSessionMaintenanceService
{
    /// <summary>Rows per statement, and batches per step per run. The next run continues.</summary>
    private const int BatchSize = 1_000;
    private const int MaxBatchesPerRun = 50;

    private readonly GamificationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly GamificationSettings _settings;

    public GameSessionMaintenanceService(
        GamificationDbContext db, IDateTimeProvider clock, IOptions<GamificationSettings> settings)
    {
        _db = db;
        _clock = clock;
        _settings = settings.Value;
    }

    public async Task<GameSessionSweepResult> SweepAsync(CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        // Served by IX_GameSessions_InProgress_StartedAt (migration 018): a filtered index
        // over the few open sessions, so the sweep never scans the history.
        var staleCutoff = now - _settings.GameSessionMaxDuration;
        var abandoned = 0;

        for (var i = 0; i < MaxBatchesPerRun; i++)
        {
            var closed = await _db.GameSessions
                .Where(s => s.Status == GameSessionStatuses.InProgress && s.StartedAt < staleCutoff)
                .OrderBy(s => s.Id)
                .Take(BatchSize)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, GameSessionStatuses.Abandoned), cancellationToken);

            abandoned += closed;

            if (closed < BatchSize)
                break;
        }

        var purged = 0;
        var retentionDays = _settings.EffectiveGameSessionRetentionDays;

        if (retentionDays > 0)
        {
            // Oldest first, through IX_GameSessions_StartedAt (migration 018).
            var cutoff = now.AddDays(-retentionDays);

            for (var i = 0; i < MaxBatchesPerRun; i++)
            {
                var deleted = await _db.GameSessions
                    .Where(s => s.StartedAt < cutoff)
                    .OrderBy(s => s.StartedAt)
                    .ThenBy(s => s.Id)
                    .Take(BatchSize)
                    .ExecuteDeleteAsync(cancellationToken);

                purged += deleted;

                if (deleted < BatchSize)
                    break;
            }
        }

        return new GameSessionSweepResult(abandoned, purged);
    }
}

/// <param name="AbandonedSessions">InProgress sessions past the maximum duration, now Abandoned.</param>
/// <param name="PurgedSessions">Sessions deleted for being older than the retention period.</param>
public sealed record GameSessionSweepResult(int AbandonedSessions, int PurgedSessions)
{
    public bool DidAnything => AbandonedSessions + PurgedSessions > 0;
}
