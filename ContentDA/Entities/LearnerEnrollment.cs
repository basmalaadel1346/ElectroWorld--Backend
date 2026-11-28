using System.ComponentModel.DataAnnotations;

namespace ContentDA.Entities;

/// <summary>
/// Which curriculum a learner is following, and therefore what the app shows them.
///
/// This is what the landing page writes: "are you a child or a university student",
/// and for a university student, "which course". Until it exists the app knows
/// nothing about the learner's path — which is exactly why the placement test asks
/// for it first rather than guessing.
///
/// One row per (learner, track): a university student may hold Circuits 1 and
/// Logic 1 at once, and each is placed and progressed independently. Exactly one of
/// them is <see cref="IsCurrent"/>, which is the one the app opens on.
///
/// UserId is a plain column with no foreign key — the same cross-module convention
/// the rest of the codebase uses for user references.
/// </summary>
public partial class LearnerEnrollment
{
    public int Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>
    /// Child | UniversityStudent. Stored on the enrolment rather than on the user
    /// because it is a property of the choice: the same person could reasonably be a
    /// child on one track and, years later, a university student on another, and
    /// nothing about the old enrolment should change when they are.
    /// </summary>
    public string LearnerType { get; set; } = null!;

    public int TrackId { get; set; }

    /// <summary>
    /// The track the app opens on. Exactly one per learner
    /// (UQ_LearnerEnrollments_OneCurrentPerUser): a learner has one place they are
    /// "in" even when they are enrolled in several.
    /// </summary>
    public bool IsCurrent { get; set; }

    public DateTime EnrolledAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// Makes switching tracks atomic: the old current enrolment is cleared and the new
    /// one set in one write, so two taps cannot leave a learner with none or two.
    /// </summary>
    [Timestamp] public byte[] RowVersion { get; set; } = null!;

    /// <summary>
    /// The reference the student chose for this subject — which also fixes the source
    /// type, academic year and instructor they picked. Changeable at any time; progress
    /// is per lesson and per chapter, so switching reference loses nothing. Null until
    /// chosen, and always on the kids track.
    /// </summary>
    public int? ReferenceId { get; set; }

    public virtual Reference? Reference { get; set; }

    public virtual Track Track { get; set; } = null!;
}
