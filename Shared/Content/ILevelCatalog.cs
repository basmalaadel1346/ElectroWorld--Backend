namespace Shared.Content;

/// <summary>
/// Read-only view of the Content module's levels for other modules (Assessment
/// uses it for placement and to validate LevelAssessment quizzes) without
/// referencing ContentBL. Same pattern as <see cref="ILessonAvailability"/>.
/// </summary>
public interface ILevelCatalog
{
    /// <summary>
    /// All levels in learning order (Order ascending), across every track. Empty
    /// when none exist.
    ///
    /// Prefer <see cref="GetLevelsInOrderAsync(int, CancellationToken)"/> for
    /// anything a learner sees: with several tracks this list mixes a child's
    /// "what is electricity" with a university Circuits 1 syllabus, which is only
    /// useful to an admin validating a quiz's LevelId.
    /// </summary>
    Task<IReadOnlyList<LevelSummary>> GetLevelsInOrderAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The levels of ONE track, in learning order. This is the list a learner is
    /// placed within and progresses through — a university student taking Circuits 1
    /// must be placed inside Circuits 1, not inside a global ladder.
    ///
    /// Empty when the track does not exist or has no levels.
    /// </summary>
    Task<IReadOnlyList<LevelSummary>> GetLevelsInOrderAsync(
        int trackId, CancellationToken cancellationToken = default);
}

/// <param name="Id">The level.</param>
/// <param name="Title">Its title.</param>
/// <param name="Order">Its position in its track's ladder.</param>
/// <param name="TrackId">
/// The curriculum it belongs to. Null only for a level that predates tracks and
/// was never assigned to one — migration 006 assigns every existing level to the
/// seeded "kids" track, so a null here means a level nobody can reach.
/// </param>
public sealed record LevelSummary(int Id, string Title, int Order, int? TrackId = null);
