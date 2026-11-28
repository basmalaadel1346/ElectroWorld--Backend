using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Common.Abstractions;
using Shared.Content;
using UsersDA.Context;
using UsersDA.Entities;

namespace UsersBL.Services;

/// <param name="UserId">Whose type changes.</param>
/// <param name="Expected">The type the caller read (null = none yet). The write happens only if it still is.</param>
/// <param name="NewType">Child | UniversityStudent, canonical spelling.</param>
/// <param name="Source">An <see cref="AccountTypeChangeSources"/> value.</param>
/// <param name="Reason">The admin's reason for an override; null for a self choice.</param>
/// <param name="ChangedBy">The learner for a self choice, the admin for an override.</param>
public sealed record AccountTypeWrite(
    Guid UserId, string? Expected, string NewType, string Source, string? Reason, Guid ChangedBy);

/// <summary>
/// The one place an account type is written — by the learner's first choice and by
/// Support's override alike.
///
/// The change and its history row (Users.AccountTypeChanges, migration 013) are written
/// in ONE transaction, so the history can neither miss a change nor record one that did
/// not happen. The update is conditional on the type still being what the caller read:
/// the Users row has no concurrency token, and without the condition two simultaneous
/// writers would both "succeed" and the history would show a PreviousType that was never
/// the previous type.
///
/// The enrolment side of a change (<see cref="ILearnerTypeTransition"/>) lives in another
/// module and another DbContext, so it runs after the commit, best effort: a failure there
/// is logged and must never undo a change Support asked for. The Content read path treats
/// a current enrolment of the wrong type as "no current track", so a failure costs the
/// learner nothing but a stale flag until their next track choice.
/// </summary>
public sealed class AccountTypeWriter
{
    /// <summary>Users.AccountTypeChanges.Reason is NVARCHAR(500).</summary>
    public const int ReasonMaxLength = 500;

    private readonly UsersDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly ILearnerTypeTransition _transition;
    private readonly ILogger<AccountTypeWriter> _logger;

    public AccountTypeWriter(
        UsersDbContext db,
        IDateTimeProvider clock,
        ILearnerTypeTransition transition,
        ILogger<AccountTypeWriter> logger)
    {
        _db = db;
        _clock = clock;
        _transition = transition;
        _logger = logger;
    }

    /// <summary>
    /// Sets the type, if it is still <see cref="AccountTypeWrite.Expected"/>, and records the
    /// change. False when another request changed it first: nothing was written.
    /// </summary>
    public async Task<bool> TryWriteAsync(AccountTypeWrite change, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;

        var target = _db.Users.Where(u => u.Id == change.UserId);

        // Spelled as two queries so the self choice keeps its plain "AccountType IS NULL"
        // condition rather than EF's null-safe comparison of a parameter.
        target = change.Expected is null
            ? target.Where(u => u.AccountType == null)
            : target.Where(u => u.AccountType == change.Expected);

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var updated = await target.ExecuteUpdateAsync(s => s
            .SetProperty(u => u.AccountType, change.NewType)
            .SetProperty(u => u.AccountTypeChosenAt, now)
            .SetProperty(u => u.AccountTypeSetByUserId, change.ChangedBy), cancellationToken);

        // Disposing the transaction uncommitted rolls it back; nothing was changed anyway.
        if (updated == 0)
            return false;

        _db.AccountTypeChanges.Add(new AccountTypeChange
        {
            UserId = change.UserId,
            PreviousType = change.Expected,
            NewType = change.NewType,
            Source = change.Source,
            Reason = change.Reason,
            ChangedByUserId = change.ChangedBy,
            ChangedAt = now
        });

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // ExecuteUpdate bypassed the change tracker: a User already loaded in this request
        // (the caller's, or the profile read that follows) would still show the old type.
        foreach (var entry in _db.ChangeTracker.Entries<User>().Where(e => e.Entity.Id == change.UserId).ToList())
            await entry.ReloadAsync(cancellationToken);

        return true;
    }

    /// <summary>
    /// Ends the current flag of the learner's enrolments of the other learner type. Best
    /// effort and never cancelled: by now the type change is committed, and a client that
    /// hangs up must not leave the learner on the old track because of it.
    /// </summary>
    public async Task MoveEnrolmentsAsync(Guid userId, string accountType)
    {
        try
        {
            var ended = await _transition.EndOtherTypesAsync(userId, accountType, CancellationToken.None);

            if (ended > 0)
                _logger.LogInformation(
                    "User {UserId} is now {AccountType}: {Count} enrolment(s) of the other type are no longer current.",
                    userId, accountType, ended);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "The account type of user {UserId} changed to {AccountType}, but ending the current enrolment of the " +
                "other type failed. The change stands; the learner is asked to choose a track all the same.",
                userId, accountType);
        }
    }
}
