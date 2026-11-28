using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutoringBL.DTOs;
using TutoringDA.Context;

namespace TutoringBL.Services;

/// <summary>
/// The learner's own "delete my tutoring history" — the self-service half of what
/// <see cref="TutoringRetentionService"/> does on a timer.
///
/// <c>TutorConversationTurns.ChildAnswer</c> is the one place this database stores a
/// child's own free text. The retention purge removes it some months after a dialogue
/// ends; until now nothing let the learner remove it sooner. Two operations, both
/// owner-only:
///
/// * <b>one dialogue</b> with its turns. Someone else's dialogue, a missing one, or one the
///   purge already took is a 404 — the same answer, so an id never confirms that it exists;
/// * <b>everything</b>: every dialogue (turns go with them through ON DELETE CASCADE,
///   migration 005) and every circuit-lab attempt (its faults go with it, migration 015),
///   in one transaction, so the learner never sees half a deletion.
///
/// What is NOT deleted, on purpose: the per-learner AI quota counters
/// (<c>AiUsageCounters</c> — deleting them would hand back today's allowance) and the spend
/// totals (<c>AiSpend</c>, which hold no learner id). Game sessions belong to Gamification
/// and are not tutoring history.
/// </summary>
public sealed class TutoringHistoryService
{
    private readonly TutoringDbContext _db;
    private readonly ILogger<TutoringHistoryService> _logger;

    public TutoringHistoryService(TutoringDbContext db, ILogger<TutoringHistoryService> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>Deletes one of the learner's dialogues, Active or not. KeyNotFound (404) when it is not theirs.</summary>
    public async Task<TutoringHistoryDeletedDto> DeleteConversationAsync(
        Guid userId, long conversationId, CancellationToken cancellationToken = default)
    {
        // Owner-filtered in the statement itself: there is no read-then-delete window in
        // which the id could be someone else's.
        var deleted = await _db.TutorConversations
            .Where(c => c.Id == conversationId && c.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted == 0)
            throw new KeyNotFoundException($"الحوار رقم {conversationId} غير موجود");

        // Counts and ids only — never the text that was deleted.
        _logger.LogInformation(
            "Learner {UserId} deleted their tutoring conversation {ConversationId}.", userId, conversationId);

        return new TutoringHistoryDeletedDto { ConversationsDeleted = deleted };
    }

    /// <summary>Deletes all of the learner's dialogues and circuit attempts. Zero counts when there was nothing.</summary>
    public async Task<TutoringHistoryDeletedDto> DeleteAllAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var conversations = await _db.TutorConversations
            .Where(c => c.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        var attempts = await _db.CircuitAttempts
            .Where(a => a.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation(
            "Learner {UserId} deleted their tutoring history: {Conversations} conversation(s), {Attempts} circuit attempt(s).",
            userId, conversations, attempts);

        return new TutoringHistoryDeletedDto { ConversationsDeleted = conversations, CircuitAttemptsDeleted = attempts };
    }
}
