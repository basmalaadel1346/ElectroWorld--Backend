using System.ComponentModel.DataAnnotations;

namespace ContentDA.Entities;

/// <summary>
/// Where a university student studies: university, faculty, year and — when the year
/// has them — department. Saved when they choose, changeable at any time.
///
/// Changing it never touches progress: progress lives on lessons and chapters, which
/// belong to subjects of a particular university. A student who moves university
/// keeps every completion under the old one, and finds it again if they come back.
/// </summary>
public class LearnerAcademicProfile
{
    /// <summary>Cross-module, no FK.</summary>
    public Guid UserId { get; set; }

    public int UniversityId { get; set; }

    public int FacultyId { get; set; }

    public int StudyYearId { get; set; }

    public int? DepartmentId { get; set; }

    public DateTime UpdatedAt { get; set; }

    [Timestamp] public byte[] RowVersion { get; set; } = null!;

    public virtual University University { get; set; } = null!;

    public virtual Faculty Faculty { get; set; } = null!;

    public virtual StudyYear StudyYear { get; set; } = null!;

    public virtual Department? Department { get; set; }
}
