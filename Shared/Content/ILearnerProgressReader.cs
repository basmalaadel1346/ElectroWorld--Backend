namespace Shared.Content;

/// <summary>
/// What another module may READ about a learner's journey through the content:
/// which lessons they have finished, and where they are now.
///
/// Separate from <see cref="ILessonProgressWriter"/> for the same reason that one
/// is separate from <see cref="ILessonAvailability"/> — a module that only needs
/// to describe a learner to the tutoring AI has no business being able to change
/// their progress.
/// </summary>
public interface ILearnerProgressReader
{
    /// <summary>Lesson ids the learner has completed. Empty for a new learner.</summary>
    Task<IReadOnlyList<int>> GetCompletedLessonIdsAsync(
        Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Where the learner is: the lessons they finished most recently (newest last,
    /// so it reads as a history) and the next lesson open to them.
    ///
    /// One call rather than three, because every caller needs the whole picture and
    /// assembling it requires the lesson list either way.
    /// </summary>
    Task<LearnerJourney> GetJourneyAsync(
        Guid userId, int recentLessons = 5, CancellationToken cancellationToken = default);
}

/// <param name="RecentLessonTitles">Finished lessons, oldest first — the order the AI reads history in.</param>
/// <param name="CurrentLesson">The next lesson open to the learner, or null when they have finished everything published.</param>
/// <param name="CompletedCount">How many lessons they have finished in total.</param>
/// <param name="LessonsInCurrentLevel">Published lessons of the level <paramref name="CurrentLesson"/> belongs to.</param>
/// <param name="CompletedInCurrentLevel">How many of those they have finished — the two make a readable "3/5".</param>
/// <param name="CurrentChapterSource">
/// Which of the three presentations of the current chapter they are actually working
/// through — <c>book</c>, <c>section</c> or <c>lecture</c> — or null on a track without
/// chapters, or before they have finished anything in it.
///
/// Derived from the last lesson they FINISHED in this level, not from
/// <paramref name="CurrentLesson"/>. On a chapter track the "next uncompleted lesson"
/// is ambiguous by construction: a student who has worked through the whole lecture
/// still has the book's first lesson uncompleted, and it sorts earlier — so reading the
/// source off it would tell the tutor they are reading the textbook when they are not.
/// </param>
public sealed record LearnerJourney(
    IReadOnlyList<string> RecentLessonTitles,
    LessonSummary? CurrentLesson,
    int CompletedCount,
    int LessonsInCurrentLevel,
    int CompletedInCurrentLevel,
    string? CurrentChapterSource = null)
{
    public static LearnerJourney Empty { get; } = new([], null, 0, 0, 0);

    /// <summary>
    /// "3/5" for the AI's <c>lesson_progress</c>, or an empty string when there is
    /// no current level to count within. A count the child could read themselves,
    /// because the service quotes it back verbatim in the card it returns.
    /// </summary>
    public string ProgressLabel =>
        LessonsInCurrentLevel <= 0 ? string.Empty : $"{CompletedInCurrentLevel}/{LessonsInCurrentLevel}";
}
