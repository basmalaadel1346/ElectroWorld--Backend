namespace Shared.Content;

/// <summary>
/// What a change of account type does to the learner's enrolments.
///
/// The account type is a Users fact; enrolments are Content's. When Support changes a
/// learner from Child to University Student (or back), the enrolment that was current
/// belongs to a track of the OLD type: left alone, the app would keep opening the kids
/// ladder for a university student. This contract lets the Users module ask Content to
/// end that, without either module referencing the other. Implemented in ContentBL.
///
/// "End" means only that the enrolment stops being current — the app then shows the
/// track chooser. Nothing is deleted: not the enrolment, not a completion, not any
/// progress. Switching back later and choosing that track again finds everything where
/// it was.
/// </summary>
public interface ILearnerTypeTransition
{
    /// <summary>
    /// Makes every current enrolment whose learner type is not <paramref name="accountType"/>
    /// not current. Idempotent. Returns how many stopped being current (0 when none did).
    /// </summary>
    Task<int> EndOtherTypesAsync(Guid userId, string accountType, CancellationToken cancellationToken = default);
}

/// <summary>
/// The rule the write above enforces, for the read side too. Pure, so it is tested
/// without a database.
/// </summary>
public static class LearnerTypeTransitionRules
{
    /// <summary>
    /// Whether an enrolment counts as the learner's current track: it is marked current
    /// AND its learner type is the account's. An account with no type — not chosen yet,
    /// or a Parent or admin, who never have one — keeps whatever is current: there is
    /// nothing to compare against.
    ///
    /// The read path applies this as well as the write path because the write runs after
    /// the type change has committed and may fail on its own. A learner must then still
    /// be asked to choose a track, never be shown one of the wrong type.
    /// </summary>
    public static bool CountsAsCurrent(bool isCurrent, string? enrollmentLearnerType, string? accountType) =>
        isCurrent
        && (accountType is null
            || string.Equals(enrollmentLearnerType, accountType, StringComparison.OrdinalIgnoreCase));
}
