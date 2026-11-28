namespace Shared.Content;

/// <summary>
/// What other modules may ask the Content module about lessons: does a lesson
/// exist and may a learner see it, and which lessons does a level publish, in
/// order. Lives in Shared for the same reason IAiHintGenerator does — Assessment
/// references lessons only by id (no FK, no project reference), so it depends on
/// this contract, not on ContentBL.
/// </summary>
public interface ILessonAvailability
{
    /// <summary>
    /// Null when the lesson does not exist; otherwise whether its CONTENT is published —
    /// the lesson, its subject, university and reference — whatever its chapter's archive
    /// state. For existence checks and for reads shared by every learner (the cached
    /// lesson-quiz header). A learner's own action is gated by <see cref="IsVisibleToAsync"/>.
    /// </summary>
    Task<bool?> IsPublishedAsync(int lessonId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether THIS learner may see the lesson: published content, and — when its chapter
    /// is archived — only if they started that chapter. An archived chapter disappears for
    /// anyone who has not started it and stays for everyone who has.
    /// </summary>
    Task<bool> IsVisibleToAsync(int lessonId, Guid learnerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The lessons of one level this learner may see, in the order a child meets them.
    /// Empty when the level has none, does not exist, or is an archived chapter they never
    /// started.
    /// </summary>
    Task<IReadOnlyList<LessonSummary>> GetPublishedLessonsAsync(
        int levelId, Guid learnerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The lessons of every level this learner may see, in level order and then lesson
    /// order. One call, because the callers that need it (level-skip crediting,
    /// placement completion) would otherwise fan out per level.
    /// </summary>
    Task<IReadOnlyList<LessonSummary>> GetPublishedLessonsAsync(
        Guid learnerId, CancellationToken cancellationToken = default);
}

/// <summary>
/// A lesson as other modules see it: an id, where it sits, and its name.
///
/// The last two are optional because they only mean something on a track whose
/// levels are chapters. <paramref name="LevelTitle"/> is then the chapter's name,
/// and <paramref name="ChapterSource"/> says which of its three presentations —
/// book, section or lecture — this lesson belongs to. Both are null on a child's
/// track, where a level is a world and has no sources.
/// </summary>
/// <param name="LevelTitle">The level's title, or null when the caller did not need it.</param>
/// <param name="ChapterSource">book | section | lecture, or null when the lesson is not source-specific.</param>
public sealed record LessonSummary(
    int Id,
    int LevelId,
    string Title,
    int SortOrder,
    string? LevelTitle = null,
    string? ChapterSource = null);
