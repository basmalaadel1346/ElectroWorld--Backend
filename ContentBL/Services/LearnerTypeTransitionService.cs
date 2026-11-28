using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Shared.Content;

namespace ContentBL.Services;

/// <summary>
/// Ends the "current" flag of a learner's enrolments of the other learner type when
/// their account type changes (see <see cref="ILearnerTypeTransition"/>).
///
/// Only <see cref="LearnerEnrollment.IsCurrent"/> changes. The enrolment row, its
/// chosen reference, its placement, completions and lesson progress all stay, so a
/// learner switched back later picks the track again and continues where they were.
///
/// Deliberately depends on nothing but the Content database: the Users module calls
/// it, so it must not call back into <c>ILearnerAccount</c>.
/// </summary>
public sealed class LearnerTypeTransitionService : ILearnerTypeTransition
{
    private readonly ContentDbContext _db;

    public LearnerTypeTransitionService(ContentDbContext db) => _db = db;

    public async Task<int> EndOtherTypesAsync(Guid userId, string accountType, CancellationToken cancellationToken = default)
    {
        var type = LearnerTypeNames.Normalize(accountType)
                   ?? throw new ArgumentException($"Not a learner type: '{accountType}'.", nameof(accountType));

        var now = DateTime.UtcNow;

        // One statement, no read-modify-write window. It only ever turns 1 into 0, so the
        // filtered unique index (one current enrolment per learner) cannot be violated.
        var ended = await _db.LearnerEnrollments
            .Where(e => e.UserId == userId && e.IsCurrent && e.LearnerType != type)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.IsCurrent, false)
                .SetProperty(e => e.UpdatedAt, now), cancellationToken);

        // ExecuteUpdate bypasses the change tracker. Anything of this learner's already
        // loaded in this request would now carry a stale IsCurrent and RowVersion, and a
        // later SaveChanges would fail its concurrency check — so it is refreshed.
        if (ended > 0)
            foreach (var entry in _db.ChangeTracker.Entries<LearnerEnrollment>()
                         .Where(e => e.Entity.UserId == userId).ToList())
                await entry.ReloadAsync(cancellationToken);

        return ended;
    }
}
