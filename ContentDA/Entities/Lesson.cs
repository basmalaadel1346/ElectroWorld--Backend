using System;
using System.Collections.Generic;

namespace ContentDA.Entities;

public partial class Lesson
{
    public int Id { get; set; }

    public int LevelId { get; set; }

    public string Title { get; set; } = null!;

    public string? Description { get; set; }

    public int SortOrder { get; set; }

    public bool IsPublished { get; set; }

    // "lesson" أو "finalLevelQuiz" - شوفي ContentBL.DTOs.LessonTypes للقيم المسموحة.
    public string LessonType { get; set; } = "lesson";

    /// <summary>
    /// Which presentation of the chapter this lesson belongs to: book, section or
    /// lecture. NULL means it is not tied to one — which is every lesson on a child's
    /// track, and any university lesson that covers the whole chapter.
    ///
    /// On a track with <see cref="Track.UsesChapters"/>, this is what turns one level
    /// into three parallel paths through the same material: lessons are ordered and
    /// unlocked WITHIN a source, and finishing any one source completes the chapter.
    /// See <see cref="ChapterCompletion"/>.
    /// </summary>
    public string? ChapterSource { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// The reference this lesson was taken from, on a university subject. It
    /// generalises <see cref="ChapterSource"/>: lessons are ordered and unlocked WITHIN a
    /// reference, and finishing every published lesson of any one reference in a chapter
    /// completes the chapter. Null on the kids track.
    /// </summary>
    public int? ReferenceId { get; set; }

    /// <summary>
    /// Draft | Published | Hidden (<see cref="LessonStates"/>). <see cref="IsPublished"/>
    /// is 1 exactly when this is Published (CK_Lessons_StatusMatchesIsPublished) — set
    /// both through <c>LessonPublishing</c>, never one alone.
    /// </summary>
    public string Status { get; set; } = LessonStates.Draft;

    /// <summary>When it was first published. A lesson that has one is never deleted, only hidden.</summary>
    public DateTime? PublishedAt { get; set; }

    /// <summary>The imported PDF this lesson was taken from (012), and its page range — what split-screen review opens.</summary>
    public int? SourceFileId { get; set; }

    public int? SourceStartPage { get; set; }

    public int? SourceEndPage { get; set; }

    public virtual Reference? Reference { get; set; }

    public virtual ICollection<LessonContent> LessonContents { get; set; } = new List<LessonContent>();

    public virtual ICollection<LearningProgress> LearningProgresses { get; set; } = new List<LearningProgress>();

    public virtual Level Level { get; set; } = null!;
}
