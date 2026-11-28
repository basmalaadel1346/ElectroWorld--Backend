using System.ComponentModel.DataAnnotations;

namespace ContentDA.Entities;

/// <summary>
/// A chapter a learner is done with, however they got there.
///
/// <b>Why a chapter needs its own completion row.</b> On a university track a level
/// IS a chapter, and the same chapter is taught three times over: in the textbook,
/// in the tutorial section, and in the lecture. They are three presentations of one
/// body of material, not three chapters — so a student who has worked through
/// "Second-order transients" from the lecture slides has finished that chapter, and
/// must not be asked to sit through the book's version of it to unlock the next one.
///
/// Lesson-level progress cannot express that. It can say "they completed these
/// eleven lessons"; it cannot say "the chapter is satisfied, and the other two
/// sources are now optional". This row says exactly that, and the unique index on
/// (UserId, LevelId) is what makes it a single fact: one chapter, one completion,
/// whichever source produced it.
///
/// It is also how a self-declared skip is recorded. A student who covered the
/// chapter at university before meeting this app can mark it done themselves
/// (<see cref="IsSelfDeclared"/>) — no quiz, at their own responsibility — and undo
/// that later. Keeping the declaration in the same table as an earned completion
/// means the gating logic has one thing to read, and <see cref="CompletedVia"/> is
/// what preserves the difference for anyone reporting on it.
///
/// UserId is a plain column with no foreign key — the cross-module convention used
/// everywhere else in this codebase.
/// </summary>
public partial class ChapterCompletion
{
    public int Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>The level that is the chapter. FK, because both live in LearningContent.</summary>
    public int LevelId { get; set; }

    /// <summary>See <see cref="ChapterCompletionSources"/>.</summary>
    public string CompletedVia { get; set; } = null!;

    /// <summary>
    /// True when the learner asserted it rather than earning it. Stored separately
    /// from <see cref="CompletedVia"/> so a query for "unverified progress" is an
    /// index-friendly boolean instead of a string comparison against a growing set of
    /// values.
    /// </summary>
    public bool IsSelfDeclared { get; set; }

    public DateTime CompletedAt { get; set; }

    /// <summary>
    /// The reference whose lessons completed it, when <see cref="CompletedVia"/> is
    /// <c>reference</c>; null otherwise (CK_ChapterCompletions_ReferenceMatchesVia).
    /// </summary>
    public int? ReferenceId { get; set; }

    [Timestamp]
    public byte[]? RowVersion { get; set; }

    public virtual Level Level { get; set; } = null!;
}

/// <summary>
/// How a chapter came to be complete. Mirrors CK_ChapterCompletions_CompletedVia.
///
/// The first three are the three presentations of a chapter; the rest are the ways a
/// chapter can be satisfied without working through any of them.
///
/// Mirrored by <c>Shared.Content.ChapterCompletionReasons</c>, because ContentDA does
/// not reference Shared and Assessment needs these values to credit a chapter. Both
/// lists must change together; CK_ChapterCompletions_CompletedVia is what catches it
/// if they do not.
/// </summary>
public static class ChapterCompletionSources
{
    /// <summary>Worked through the textbook's version of the chapter.</summary>
    public const string Book = "book";

    /// <summary>Worked through the tutorial/section sheet.</summary>
    public const string Section = "section";

    /// <summary>Worked through the lecture material. 007's name for slides; read as <see cref="Slides"/>.</summary>
    public const string Lecture = "lecture";

    /// <summary>Worked through the lecture slides.</summary>
    public const string Slides = "slides";

    /// <summary>
    /// Worked through every published lesson of one Reference in the chapter — the
    /// university track's general case. The reference is recorded in
    /// <see cref="ChapterCompletion.ReferenceId"/>.
    /// </summary>
    public const string Reference = "reference";

    /// <summary>Passed the level-skip quiz for it.</summary>
    public const string Quiz = "quiz";

    /// <summary>Placed above it by the adaptive placement test.</summary>
    public const string Placement = "placement";

    /// <summary>
    /// The learner said so. Unverified by design: they may have covered it elsewhere,
    /// and the product's answer to that is to believe them and let them undo it.
    /// </summary>
    public const string SelfDeclared = "self";

    public static readonly IReadOnlyList<string> All =
        [Book, Section, Lecture, Slides, Reference, Quiz, Placement, SelfDeclared];

    /// <summary>The three that are chapter SOURCES, as opposed to ways around them.</summary>
    public static readonly IReadOnlyList<string> Sources = [Book, Section, Slides];

    /// <summary>
    /// The canonical spelling of a source, or null when it is not one. "lecture" (007's
    /// name) is read as <see cref="Slides"/>, so old and new lessons of the same kind
    /// group together.
    /// </summary>
    public static string? NormalizeSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;

        if (string.Equals(source.Trim(), Lecture, StringComparison.OrdinalIgnoreCase))
            return Slides;

        return Sources.FirstOrDefault(s => string.Equals(s, source.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsKnown(string? completedVia) =>
        All.Any(v => string.Equals(v, completedVia?.Trim(), StringComparison.OrdinalIgnoreCase));
}
