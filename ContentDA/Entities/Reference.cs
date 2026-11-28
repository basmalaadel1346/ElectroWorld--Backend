using System.ComponentModel.DataAnnotations;

namespace ContentDA.Entities;

/// <summary>
/// One source a subject is taught from: a book, a set of slides or a section
/// (tutorial) sheet — for one academic year, by one instructor.
///
/// It generalises 007's three fixed sources (book, section, lecture): a real course
/// has the 2026 book AND the 2027 book, the Doctor's slides AND the TA's. A lesson
/// points at the reference it was taken from, and the rule 007 set is unchanged:
/// finishing ANY ONE reference's lessons in a chapter completes the chapter.
///
/// A reference shared between universities is stored once and linked to each subject
/// through <see cref="SubjectReference"/>. It is unique within a subject by
/// (source type, title, academic year, instructor) — checked by the application,
/// because the subject is on the link, not on the reference.
/// </summary>
public class Reference
{
    public int Id { get; set; }

    /// <summary>book | slides | section — see <see cref="ReferenceSourceTypes"/>.</summary>
    public string SourceType { get; set; } = null!;

    public string Title { get; set; } = null!;

    /// <summary>2026, 2027 … — the academic year this reference is for. Optional.</summary>
    public short? AcademicYear { get; set; }

    public string? InstructorName { get; set; }

    /// <summary>Doctor | TA — see <see cref="InstructorRoles"/>.</summary>
    public string? InstructorRole { get; set; }

    /// <summary>Draft | Published | Archived — see <see cref="ContentStatuses"/>.</summary>
    public string Status { get; set; } = ContentStatuses.Draft;

    /// <summary>
    /// The university whose admin created it, or null for one the Platform admin owns —
    /// including every reference linked to subjects in more than one university.
    /// </summary>
    public int? OwnerUniversityId { get; set; }

    public Guid? CreatedByUserId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    [Timestamp] public byte[] RowVersion { get; set; } = null!;

    public virtual ICollection<SubjectReference> Subjects { get; set; } = new List<SubjectReference>();

    public virtual ICollection<Lesson> Lessons { get; set; } = new List<Lesson>();
}

/// <summary>A subject (track) taught from a reference. Many-to-many.</summary>
public class SubjectReference
{
    public int TrackId { get; set; }

    public int ReferenceId { get; set; }

    public int SortOrder { get; set; }

    public DateTime LinkedAt { get; set; }

    public virtual Track Track { get; set; } = null!;

    public virtual Reference Reference { get; set; } = null!;
}

/// <summary>Mirrors CK_References_SourceType. The spec's three: Books / Slides / Sections.</summary>
public static class ReferenceSourceTypes
{
    public const string Book = "book";
    public const string Slides = "slides";
    public const string Section = "section";

    public static readonly IReadOnlyList<string> All = [Book, Slides, Section];

    /// <summary>
    /// The canonical spelling, also accepting the plural folder names an import uses
    /// ("Books", "Sections") and 007's "lecture", which IS slides. Null otherwise.
    /// </summary>
    public static string? Normalize(string? sourceType)
    {
        var value = sourceType?.Trim().ToLowerInvariant();

        return value switch
        {
            "book" or "books" or "كتاب" or "كتب" => Book,
            "slides" or "slide" or "lecture" or "lectures" or "سلايدات" or "محاضرات" => Slides,
            "section" or "sections" or "tutorial" or "tutorials" or "سكشن" or "سكاشن" => Section,
            _ => null
        };
    }
}

/// <summary>Mirrors CK_References_InstructorRole.</summary>
public static class InstructorRoles
{
    public const string Doctor = "Doctor";
    public const string TeachingAssistant = "TA";

    public static readonly IReadOnlyList<string> All = [Doctor, TeachingAssistant];

    public static string? Normalize(string? role) =>
        All.FirstOrDefault(r => string.Equals(r, role?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Draft → Published → Archived, for subjects and references. Mirrors CK_Tracks_Status
/// and CK_References_Status.
/// </summary>
public static class ContentStatuses
{
    /// <summary>Visible only to the admins responsible for it.</summary>
    public const string Draft = "Draft";

    /// <summary>Visible to students (when it also has published content).</summary>
    public const string Published = "Published";

    /// <summary>Hidden from new students; students who started continue.</summary>
    public const string Archived = "Archived";

    public static readonly IReadOnlyList<string> All = [Draft, Published, Archived];
}

/// <summary>Mirrors CK_Lessons_Status. <c>Lessons.IsPublished</c> is 1 exactly when this is Published.</summary>
public static class LessonStates
{
    /// <summary>Never shown to a student — for the admins responsible for it only.</summary>
    public const string Draft = "Draft";

    public const string Published = "Published";

    /// <summary>Was published, now withdrawn. Hidden like a draft; progress in it is kept; never deleted.</summary>
    public const string Hidden = "Hidden";

    public static readonly IReadOnlyList<string> All = [Draft, Published, Hidden];
}
