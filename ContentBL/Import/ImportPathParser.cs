using System.Text.RegularExpressions;
using ContentDA.Entities;

namespace ContentBL.Import;

/// <summary>
/// Where a file goes, read from its path inside the upload:
///
/// <code>
///   [University / Faculty / Year / Department /] Subject / Type / Reference / file.pdf
/// </code>
///
/// <c>Type</c> is the anchor: the first folder whose name is a source type (Books,
/// Slides, Sections — in English or Arabic). The folder before it is the subject, the one
/// after it is the reference, and any folders before the subject are the structure levels
/// the admin may have included. A reference folder carries its academic year and
/// instructor in its name — "Circuit Analysis (2026, Dr Ahmed Samy)", "2027 - م. سارة علي" —
/// and those are read out of it.
///
/// Pure: no database, no file system. The preview shows its answer and the admin corrects
/// whatever it got wrong before approving.
/// </summary>
public static class ImportPathParser
{
    private static readonly Regex Year = new(@"(?<!\d)(20\d{2})(?!\d)", RegexOptions.Compiled);

    // Doctor: "Dr", "Dr.", "Doctor", "Prof", "د.", "د/", "دكتور", "أ.د". TA: "Eng", "TA", "T.A.", "م.", "م/", "مهندس", "معيد".
    private static readonly Regex Instructor = new(
        @"(?<role>\bDr\b\.?|\bDoctor\b|\bProf\b\.?|أ\.?\s?د\.?|د\s?[\./]|دكتور(?:ة)?|\bEng\b\.?|\bT\.?A\b\.?|م\s?[\./]|مهندس(?:ة)?|معيد(?:ة)?)\s*(?<name>[^,()\-–_\d]{2,60})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static ImportPlacement Parse(string relativePath)
    {
        var segments = (relativePath ?? string.Empty)
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Length == 0)
            return new ImportPlacement([], null, null, null, null, null, null);

        var fileName = segments[^1];
        var folders = segments[..^1];

        var typeIndex = Array.FindIndex(folders, f => ReferenceSourceTypes.Normalize(f) is not null);

        if (typeIndex < 0)
        {
            // No type folder: the last folder (if any) is the subject; the type is left for
            // the admin, and the file name stands in for the reference.
            return new ImportPlacement(
                StructureLevels: folders.Length > 1 ? folders[..^1] : [],
                SubjectTitle: folders.Length > 0 ? folders[^1] : null,
                SourceType: null,
                ReferenceTitle: StripExtension(fileName),
                AcademicYear: null,
                InstructorName: null,
                InstructorRole: null);
        }

        var subject = typeIndex > 0 ? folders[typeIndex - 1] : null;
        var structure = typeIndex > 1 ? folders[..(typeIndex - 1)] : [];
        var referenceFolder = typeIndex + 1 < folders.Length ? folders[typeIndex + 1] : StripExtension(fileName);

        var reference = ParseReference(referenceFolder);

        return new ImportPlacement(
            structure,
            subject,
            ReferenceSourceTypes.Normalize(folders[typeIndex]),
            reference.Title ?? StripExtension(fileName),
            reference.AcademicYear,
            reference.InstructorName,
            reference.InstructorRole);
    }

    /// <summary>"Circuit Analysis (2026, Dr Ahmed Samy)" → title, 2026, "Ahmed Samy", Doctor.</summary>
    public static ReferenceName ParseReference(string folderName)
    {
        var text = folderName ?? string.Empty;
        short? year = null;
        string? instructor = null;
        string? role = null;

        var yearMatch = Year.Match(text);
        if (yearMatch.Success && short.TryParse(yearMatch.Groups[1].Value, out var parsedYear))
        {
            year = parsedYear;
            text = text.Remove(yearMatch.Index, yearMatch.Length);
        }

        var instructorMatch = Instructor.Match(text);
        if (instructorMatch.Success)
        {
            instructor = instructorMatch.Groups["name"].Value.Trim(' ', '.', '/');
            role = IsTeachingAssistant(instructorMatch.Groups["role"].Value) ? InstructorRoles.TeachingAssistant : InstructorRoles.Doctor;
            text = text.Remove(instructorMatch.Index, instructorMatch.Length);

            if (instructor.Length == 0)
                instructor = null;
        }

        var title = Regex.Replace(text, @"[()\[\]{},\-–_]+", " ");
        title = Regex.Replace(title, @"\s+", " ").Trim();

        return new ReferenceName(title.Length == 0 ? null : title, year, instructor, role);
    }

    private static bool IsTeachingAssistant(string marker)
    {
        var m = marker.Trim().ToLowerInvariant();
        return m.StartsWith("eng") || m.StartsWith("t") || m.StartsWith("م");
    }

    private static string StripExtension(string fileName)
    {
        var dot = fileName.LastIndexOf('.');
        return dot > 0 ? fileName[..dot] : fileName;
    }
}

/// <param name="StructureLevels">Folders above the subject: University / Faculty / Year / Department, as named.</param>
public sealed record ImportPlacement(
    string[] StructureLevels,
    string? SubjectTitle,
    string? SourceType,
    string? ReferenceTitle,
    short? AcademicYear,
    string? InstructorName,
    string? InstructorRole);

public sealed record ReferenceName(string? Title, short? AcademicYear, string? InstructorName, string? InstructorRole);
