namespace Shared.Content;

/// <summary>
/// Chapters a learner is done with, for the modules that need to know without
/// referencing ContentBL.
///
/// A chapter is a level on a track that teaches each level three times over — from
/// the book, the section and the lecture. Finishing any one of those three
/// completes the chapter, so "which lessons have they done" is no longer the same
/// question as "which chapters are behind them", and the two modules that gate on
/// progress need the second one:
///
/// * <b>Assessment</b> writes here. Passing a level-skip quiz, or being placed
///   above a level, completes that chapter — and it must complete the chapter
///   rather than a source, or the student would still be locked out of the next one
///   by two presentations of material they have just been tested on.
/// * <b>Assessment and Tutoring</b> read here, to describe where a learner actually
///   is.
/// </summary>
public interface IChapterProgress
{
    /// <summary>
    /// Level ids the learner has completed as chapters. Empty on a track that does
    /// not use chapters, which is the honest answer: there are no chapters to have
    /// completed.
    /// </summary>
    Task<IReadOnlySet<int>> GetCompletedChapterLevelIdsAsync(
        Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a chapter as complete and returns true, or returns false when it
    /// already was.
    ///
    /// False is not a failure — it is the normal answer for a learner who reaches the
    /// same chapter twice by two routes (finished the book's lessons, then passed the
    /// skip quiz). The first completion stands, with the source that earned it.
    ///
    /// <paramref name="completedVia"/> takes one of
    /// <c>ChapterCompletionSources</c>' values; anything else is rejected rather
    /// than stored, because the column has a check constraint and a silent failure
    /// here would look like lost progress.
    /// </summary>
    Task<bool> RecordChapterCompletionAsync(
        Guid userId, int levelId, string completedVia, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether this learner's credit for ONE level is fully written: the chapter row exists and
    /// every lesson they can see in the level is marked complete.
    ///
    /// Asked for a level directly rather than through
    /// <see cref="GetCompletedChapterLevelIdsAsync"/>: a track without chapters has no chapter
    /// list to consult, and the skip and placement credits write the row there too. False means
    /// the credit is missing or half-written, which is what the repair on read looks for.
    /// </summary>
    Task<bool> IsLevelCreditedAsync(
        Guid userId, int levelId, CancellationToken cancellationToken = default);
}

/// <summary>
/// How a chapter came to be complete, for the modules that record one.
///
/// Mirrors <c>ContentDA.Entities.ChapterCompletionSources</c> and
/// CK_ChapterCompletions_CompletedVia — the same deliberate duplication as
/// <see cref="LearnerTypeNames"/> and <c>ContentDA.Entities.LearnerTypes</c>, because
/// ContentDA does not reference Shared and a project reference in that direction
/// would put EF entities in everybody's dependency graph. Both lists must change
/// together; the check constraint is what catches it if they do not.
/// </summary>
public static class ChapterCompletionReasons
{
    /// <summary>Worked through the textbook's presentation of the chapter.</summary>
    public const string Book = "book";

    /// <summary>Worked through the tutorial/section sheet.</summary>
    public const string Section = "section";

    /// <summary>Worked through the lecture material. 007's name for slides.</summary>
    public const string Lecture = "lecture";

    /// <summary>Worked through the lecture slides.</summary>
    public const string Slides = "slides";

    /// <summary>Worked through every published lesson of one Reference in the chapter.</summary>
    public const string Reference = "reference";

    /// <summary>Passed the level-skip quiz for it.</summary>
    public const string Quiz = "quiz";

    /// <summary>Placed above it by the adaptive placement test.</summary>
    public const string Placement = "placement";

    /// <summary>The learner said so, with no quiz. Unverified by design.</summary>
    public const string SelfDeclared = "self";

    public static readonly IReadOnlyList<string> All =
        [Book, Section, Lecture, Slides, Reference, Quiz, Placement, SelfDeclared];
}
