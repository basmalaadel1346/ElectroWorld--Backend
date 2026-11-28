using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using TutoringBL.Services.Constants;
using TutoringDA.Context;

namespace TutoringBL.Services;

/// <summary>
/// Deletes tutoring data past its retention period. Until this existed, the 90-day
/// transcript purge was a comment at the bottom of migration 005 — a stated privacy
/// commitment with no implementation, over the one table that stores a child's own
/// words (<c>TutorConversationTurns.ChildAnswer</c>).
///
/// Three steps, in this order:
///
/// 1. <b>Retire idle dialogues</b> everywhere, not only for the learner who next opens
///    the app. Otherwise a dialogue whose child never came back would stay Active —
///    and an Active dialogue is never purged — so it would be kept forever.
/// 2. <b>Purge transcripts</b>: finished and abandoned dialogues whose end is older than
///    <c>Tutoring:TranscriptRetentionDays</c>. Their turns go with them (ON DELETE
///    CASCADE). An Active dialogue is never touched, however old.
/// 3. <b>Purge circuit attempts</b> older than <c>Tutoring:CircuitAttemptRetentionDays</c>,
///    their faults with them (ON DELETE CASCADE), and unknown-code counters not seen for
///    as long — a code no simulator has sent in six months is not a to-do any more, and
///    the table must not grow without bound from codes a client made up.
///
/// Each delete runs in small batches so its locks are short and a sweep never blocks a
/// live dialogue. Safe on several instances at once: every statement only matches
/// rows that are still eligible, so concurrent sweeps just find less to do.
/// </summary>
public sealed class TutoringRetentionService
{
    /// <summary>Batches per step per run. Bounds one run's work; the next run continues.</summary>
    private const int MaxBatchesPerRun = 50;

    private readonly TutoringDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly TutoringSettings _settings;

    public TutoringRetentionService(TutoringDbContext db, IDateTimeProvider clock, IOptions<TutoringSettings> settings)
    {
        _db = db;
        _clock = clock;
        _settings = settings.Value;
    }

    public async Task<TutoringRetentionResult> SweepAsync(CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var batch = _settings.EffectiveRetentionBatchSize;

        var idleCutoff = now - _settings.ConversationIdleTimeout;

        var retired = await _db.TutorConversations
            .Where(c => c.Status == ConversationStatuses.Active && c.UpdatedAt <= idleCutoff)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Status, ConversationStatuses.Abandoned)
                    .SetProperty(c => c.PendingQuestion, (string?)null)
                    .SetProperty(c => c.CompletedAt, (DateTime?)now)
                    .SetProperty(c => c.UpdatedAt, now),
                cancellationToken);

        var transcripts = 0;

        if (_settings.EffectiveTranscriptRetentionDays > 0)
        {
            var cutoff = now.AddDays(-_settings.EffectiveTranscriptRetentionDays);

            for (var i = 0; i < MaxBatchesPerRun; i++)
            {
                var deleted = await _db.TutorConversations
                    .Where(c => c.Status != ConversationStatuses.Active
                             && c.CompletedAt != null
                             && c.CompletedAt < cutoff)
                    .OrderBy(c => c.Id)
                    .Take(batch)
                    .ExecuteDeleteAsync(cancellationToken);

                transcripts += deleted;

                if (deleted < batch)
                    break;
            }
        }

        var circuitAttempts = 0;
        var unknownCodes = 0;

        if (_settings.EffectiveCircuitAttemptRetentionDays > 0)
        {
            var cutoff = now.AddDays(-_settings.EffectiveCircuitAttemptRetentionDays);

            for (var i = 0; i < MaxBatchesPerRun; i++)
            {
                var deleted = await _db.CircuitAttempts
                    .Where(a => a.CreatedAt < cutoff)
                    .OrderBy(a => a.Id)
                    .Take(batch)
                    .ExecuteDeleteAsync(cancellationToken);

                circuitAttempts += deleted;

                if (deleted < batch)
                    break;
            }

            for (var i = 0; i < MaxBatchesPerRun; i++)
            {
                var deleted = await _db.UnknownCircuitCodes
                    .Where(u => u.LastSeenAt < cutoff)
                    .OrderBy(u => u.Id)
                    .Take(batch)
                    .ExecuteDeleteAsync(cancellationToken);

                unknownCodes += deleted;

                if (deleted < batch)
                    break;
            }
        }

        return new TutoringRetentionResult(retired, transcripts, circuitAttempts, unknownCodes);
    }
}

/// <param name="RetiredConversations">Idle Active dialogues moved to Abandoned.</param>
/// <param name="PurgedConversations">Dialogues deleted, turns included.</param>
/// <param name="PurgedCircuitAttempts">Circuit attempts deleted (their faults go with them).</param>
/// <param name="PurgedUnknownCircuitCodes">Unknown-code counters not seen within the circuit retention period.</param>
public sealed record TutoringRetentionResult(
    int RetiredConversations, int PurgedConversations, int PurgedCircuitAttempts, int PurgedUnknownCircuitCodes = 0)
{
    public bool DidAnything =>
        RetiredConversations + PurgedConversations + PurgedCircuitAttempts + PurgedUnknownCircuitCodes > 0;
}
