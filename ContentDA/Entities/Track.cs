namespace ContentDA.Entities;

/// <summary>
/// A curriculum: an ordered set of levels a learner works through.
///
/// It exists because the product serves two audiences with nothing in common but
/// the subject. A nine-year-old follows one gamified path through "what is
/// electricity"; a university student taking **Circuits 1** follows a syllabus, and
/// may take **Logic 1** the same term without either course knowing about the
/// other. Before tracks there was one global level ladder, which meant a
/// university student's placement and a child's were the same ladder — and adding
/// eight courses to it would have made the child's map forty levels long.
///
/// So: levels belong to a track, a learner enrols in one, and placement is per
/// track. A learner may hold several enrolments over time (Circuits 1 this term,
/// Control 1 next) and each is placed independently.
/// </summary>
public partial class Track
{
    public int Id { get; set; }

    /// <summary>
    /// Stable machine name — "kids", "circuits-1", "logic-2". Code depends on this,
    /// never on the identity value, so seed data and application logic survive a
    /// reseed.
    /// </summary>
    public string Code { get; set; } = null!;

    /// <summary>Child | UniversityStudent — which audience picks this on the landing page.</summary>
    public string LearnerType { get; set; } = null!;

    public string Title { get; set; } = null!;

    public string? Description { get; set; }

    /// <summary>Order the track appears in on the chooser.</summary>
    public int SortOrder { get; set; }

    /// <summary>
    /// A track a learner may newly enrol in. An inactive one keeps working for
    /// everyone already enrolled — retiring a course must not strand the students
    /// halfway through it.
    /// </summary>
    public bool IsActive { get; set; }

    /// <summary>
    /// A level on this track is a CHAPTER, taught three times over — from the book,
    /// the section and the lecture. Lessons then carry a
    /// <see cref="Lesson.ChapterSource"/>, are unlocked within their own source, and
    /// finishing any one source completes the chapter for all three.
    ///
    /// A property of the track rather than something derived from
    /// <see cref="LearnerType"/>, because the two are not the same question: a future
    /// adult or professional track would be non-child without being chapter-shaped,
    /// and it should not inherit these semantics by accident.
    /// </summary>
    public bool UsesChapters { get; set; }

    /// <summary>
    /// A learner may mark a level complete themselves, without a quiz and without
    /// working through it.
    ///
    /// On for university courses: a student may well have covered the chapter in their
    /// own lectures before meeting this app, and making them re-sit it — or pass a
    /// skip quiz for material they already hold a grade in — is a reason to close the
    /// app rather than a reason to study. It is their call and their responsibility,
    /// it is recorded as unverified, and it can be undone.
    ///
    /// Off for children: an eight-year-old tapping "I already know this" is not a
    /// statement about what they know, and the gamified path depends on the order
    /// being real.
    /// </summary>
    public bool AllowsSelfDeclaredSkip { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// The university this subject belongs to, or null for a track outside the
    /// university structure (the kids ladder, and the eight original courses from 006).
    /// Denormalised from <see cref="StudyYearId"/> → Faculty → University, because "is
    /// this subject in the admin's university" is asked on every admin write.
    /// </summary>
    public int? UniversityId { get; set; }

    /// <summary>The year whose students take this subject. Set with <see cref="UniversityId"/>.</summary>
    public int? StudyYearId { get; set; }

    /// <summary>The department, when the year has departments.</summary>
    public int? DepartmentId { get; set; }

    /// <summary>
    /// Draft | Published | Archived (<see cref="ContentStatuses"/>). A university subject
    /// is shown to students only when Published AND it has at least one published
    /// reference with a published lesson. Archived hides it from new students; those who
    /// started continue.
    /// </summary>
    public string Status { get; set; } = ContentStatuses.Published;

    public virtual University? University { get; set; }

    public virtual StudyYear? StudyYear { get; set; }

    public virtual Department? Department { get; set; }

    public virtual ICollection<SubjectReference> References { get; set; } = new List<SubjectReference>();

    public virtual ICollection<Level> Levels { get; set; } = new List<Level>();

    public virtual ICollection<LearnerEnrollment> Enrollments { get; set; } = new List<LearnerEnrollment>();
}

/// <summary>
/// Who a learner is, which decides which tracks they are offered. Mirrors
/// CK_Tracks_LearnerType and CK_LearnerEnrollments_LearnerType.
/// </summary>
public static class LearnerTypes
{
    /// <summary>The gamified path: one track, levels as worlds.</summary>
    public const string Child = "Child";

    /// <summary>Course-based: many tracks, each a syllabus, enrolled in by name.</summary>
    public const string UniversityStudent = "UniversityStudent";

    public static readonly IReadOnlyList<string> All = [Child, UniversityStudent];
}
