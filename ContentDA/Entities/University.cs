using System.ComponentModel.DataAnnotations;

namespace ContentDA.Entities;

/// <summary>
/// The top of the university structure: University → Faculty → Year → Department →
/// Subject. More than one university is supported, and each is administered on its
/// own: a University admin sees and edits only theirs (see
/// <c>ContentBL.Services.ContentAccess</c>).
///
/// Only a Platform admin creates one. A university with students or content is never
/// deleted — it is suspended (content hidden from students, progress kept) or
/// archived.
/// </summary>
public class University
{
    public int Id { get; set; }

    /// <summary>Stable machine name, e.g. "cairo-university".</summary>
    public string Code { get; set; } = null!;

    public string Name { get; set; } = null!;

    public string? NameEn { get; set; }

    /// <summary>Active | Suspended | Archived — see <see cref="UniversityStatuses"/>.</summary>
    public string Status { get; set; } = UniversityStatuses.Active;

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    [Timestamp] public byte[] RowVersion { get; set; } = null!;

    public virtual ICollection<Faculty> Faculties { get; set; } = new List<Faculty>();
}

/// <summary>A faculty within a university. Its name is unique within the university.</summary>
public class Faculty
{
    public int Id { get; set; }

    public int UniversityId { get; set; }

    public string Name { get; set; } = null!;

    public string? NameEn { get; set; }

    /// <summary>Active | Archived.</summary>
    public string Status { get; set; } = StructureStatuses.Active;

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual University University { get; set; } = null!;

    public virtual ICollection<StudyYear> Years { get; set; } = new List<StudyYear>();
}

/// <summary>
/// A year of study within a faculty: Preparatory, First, Second … The year decides
/// the subjects. Not to be confused with the ACADEMIC year (2026, 2027), which is part
/// of a Reference.
/// </summary>
public class StudyYear
{
    public int Id { get; set; }

    public int FacultyId { get; set; }

    /// <summary>Preparatory | First … Seventh — see <see cref="StudyYearKinds"/>.</summary>
    public string Kind { get; set; } = null!;

    /// <summary>The faculty's own name for it, when it differs from the kind.</summary>
    public string? Name { get; set; }

    /// <summary>
    /// Whether students choose a department in this year. Engineering Preparatory does
    /// not: its subjects are shared by everyone, and the department step is skipped.
    /// </summary>
    public bool HasDepartments { get; set; }

    public string Status { get; set; } = StructureStatuses.Active;

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual Faculty Faculty { get; set; } = null!;

    public virtual ICollection<Department> Departments { get; set; } = new List<Department>();
}

/// <summary>A department within a year — only in a year that <see cref="StudyYear.HasDepartments"/>.</summary>
public class Department
{
    public int Id { get; set; }

    public int StudyYearId { get; set; }

    public string Name { get; set; } = null!;

    public string? NameEn { get; set; }

    public string Status { get; set; } = StructureStatuses.Active;

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual StudyYear StudyYear { get; set; } = null!;
}

/// <summary>Mirrors CK_Universities_Status.</summary>
public static class UniversityStatuses
{
    /// <summary>Visible to students.</summary>
    public const string Active = "Active";

    /// <summary>Hidden from students; progress kept; reversible.</summary>
    public const string Suspended = "Suspended";

    /// <summary>Retired. Hidden like Suspended, and closed to new content.</summary>
    public const string Archived = "Archived";

    public static readonly IReadOnlyList<string> All = [Active, Suspended, Archived];
}

/// <summary>Mirrors CK_Faculties_Status, CK_StudyYears_Status and CK_Departments_Status.</summary>
public static class StructureStatuses
{
    public const string Active = "Active";
    public const string Archived = "Archived";

    public static readonly IReadOnlyList<string> All = [Active, Archived];
}

/// <summary>Mirrors CK_StudyYears_Kind, in teaching order.</summary>
public static class StudyYearKinds
{
    public const string Preparatory = "Preparatory";

    public static readonly IReadOnlyList<string> All =
        [Preparatory, "First", "Second", "Third", "Fourth", "Fifth", "Sixth", "Seventh"];

    /// <summary>The canonical spelling, or null when it is not a year kind.</summary>
    public static string? Normalize(string? kind) =>
        All.FirstOrDefault(k => string.Equals(k, kind?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>0 for Preparatory, 1 for First … — the natural order of the years.</summary>
    public static int Rank(string kind)
    {
        for (var i = 0; i < All.Count; i++)
            if (All[i] == kind)
                return i;

        return All.Count;
    }
}
