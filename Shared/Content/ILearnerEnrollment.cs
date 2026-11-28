namespace Shared.Content;

/// <summary>
/// Which curriculum a learner is following — what the landing page decides before
/// anything else happens.
///
/// Assessment needs it because placement is per track: a university student taking
/// Circuits 1 must be placed within Circuits 1's levels, not within a global ladder
/// that also contains a child's "what is electricity". Without this contract
/// Assessment would have to reference ContentBL to find out.
/// </summary>
public interface ILearnerEnrollment
{
    /// <summary>
    /// The track the learner is currently in, or null when they have not chosen yet
    /// — which is the state the landing page exists to resolve.
    /// </summary>
    Task<LearnerEnrollmentSummary?> GetCurrentAsync(
        Guid userId, CancellationToken cancellationToken = default);
}

/// <param name="TrackId">The track.</param>
/// <param name="TrackCode">Its stable machine name, e.g. "circuits-1".</param>
/// <param name="TrackTitle">Its display title.</param>
/// <param name="LearnerType">Child | UniversityStudent.</param>
public sealed record LearnerEnrollmentSummary(
    int TrackId,
    string TrackCode,
    string TrackTitle,
    string LearnerType);

/// <summary>
/// Who a learner is. Mirrors CK_Tracks_LearnerType, and decides which tracks the
/// chooser offers them.
/// </summary>
public static class LearnerTypeNames
{
    public const string Child = "Child";
    public const string UniversityStudent = "UniversityStudent";

    public static readonly IReadOnlyList<string> All = [Child, UniversityStudent];

    /// <summary>
    /// The canonical spelling whatever the casing, or null when it is not a learner
    /// type — the same rule every other enum-shaped string in this API follows.
    /// </summary>
    public static string? Normalize(string? learnerType)
    {
        if (string.IsNullOrWhiteSpace(learnerType))
            return null;

        var trimmed = learnerType.Trim();

        return All.FirstOrDefault(t => string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase));
    }
}
