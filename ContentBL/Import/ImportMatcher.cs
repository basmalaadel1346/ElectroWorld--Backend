using System.Text.RegularExpressions;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;

namespace ContentBL.Import;

/// <summary>
/// Matches an import against what already exists, so a second upload ADDS to the
/// curriculum instead of duplicating it (spec 5.1):
///
/// * a subject is matched on (university + faculty + year + department + subject title);
/// * a reference on (subject + source type + title + academic year + instructor) — so the
///   2027 edition, or another Doctor's slides, is an addition, never a replacement;
/// * a chapter on its title, or on its chapter number ("Chapter 3", "الفصل الثالث",
///   "3.") — so the new reference's chapter 3 joins the subject's existing chapter 3 and
///   finishing it from either reference completes the same chapter.
///
/// Anything unmatched is created on approval, as a Draft. The admin sees every decision
/// in the preview and may override the chapter ones.
/// </summary>
public sealed class ImportMatcher
{
    // With a keyword ("Chapter", "الفصل" …) the number may be digits, Roman or an Arabic
    // ordinal. Without one only digits count: "I-V characteristics" is not chapter 1.
    private static readonly Regex KeywordNumber = new(
        @"^\s*(?:chapter|ch\.|unit|part|الفصل|الباب|الوحدة)\s*(?<n>\d{1,3}|[ivxlc]{1,7}|الأول|الاول|الثاني|الثالث|الرابع|الخامس|السادس|السابع|الثامن|التاسع|العاشر)(?![\p{L}\d])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex LeadingNumber = new(
        @"^\s*(?<n>\d{1,3})(?![\d.]\d)(?=[\s.):\-–]|$)",
        RegexOptions.Compiled);

    private static readonly string[] ArabicOrdinals =
        ["", "الأول", "الثاني", "الثالث", "الرابع", "الخامس", "السادس", "السابع", "الثامن", "التاسع", "العاشر"];

    private readonly ContentDbContext _db;

    public ImportMatcher(ContentDbContext db) => _db = db;

    /// <summary>
    /// Fills in the job's university / faculty / year / department from the file's folder
    /// levels when the admin did not choose them — names compared loosely, and only within
    /// the job's university when it has one.
    /// </summary>
    public async Task<ResolvedTarget> ResolveTargetAsync(ImportJob job, ImportPlacement placement, CancellationToken ct)
    {
        int? universityId = job.UniversityId, facultyId = job.FacultyId, yearId = job.StudyYearId, departmentId = job.DepartmentId;
        var levels = new Queue<string>(placement.StructureLevels);

        if (universityId is null && levels.Count > 0)
        {
            var name = Norm(levels.Peek());
            var university = (await _db.Universities.AsNoTracking().ToListAsync(ct))
                .FirstOrDefault(u => Norm(u.Name) == name || Norm(u.Code) == name || Norm(u.NameEn) == name);

            if (university is not null)
            {
                universityId = university.Id;
                levels.Dequeue();
            }
        }

        if (facultyId is null && universityId is int u && levels.Count > 0)
        {
            var name = Norm(levels.Peek());
            var faculty = (await _db.Faculties.AsNoTracking().Where(f => f.UniversityId == u).ToListAsync(ct))
                .FirstOrDefault(f => Norm(f.Name) == name || Norm(f.NameEn) == name);

            if (faculty is not null)
            {
                facultyId = faculty.Id;
                levels.Dequeue();
            }
        }

        if (yearId is null && facultyId is int f2 && levels.Count > 0)
        {
            var kind = StudyYearKinds.Normalize(levels.Peek());
            var name = Norm(levels.Peek());
            var year = (await _db.StudyYears.AsNoTracking().Where(y => y.FacultyId == f2).ToListAsync(ct))
                .FirstOrDefault(y => y.Kind == kind || Norm(y.Name) == name);

            if (year is not null)
            {
                yearId = year.Id;
                levels.Dequeue();
            }
        }

        if (departmentId is null && yearId is int y2 && levels.Count > 0)
        {
            var name = Norm(levels.Peek());
            var department = (await _db.Departments.AsNoTracking().Where(d => d.StudyYearId == y2).ToListAsync(ct))
                .FirstOrDefault(d => Norm(d.Name) == name || Norm(d.NameEn) == name);

            if (department is not null)
                departmentId = department.Id;
        }

        return new ResolvedTarget(universityId, facultyId, yearId, departmentId);
    }

    /// <summary>The subject this file goes to, if it exists: the job's chosen track, or a match by name.</summary>
    public async Task<int?> MatchSubjectAsync(ImportJob job, ResolvedTarget target, string? subjectTitle, CancellationToken ct)
    {
        if (job.TrackId is int trackId)
            return trackId;

        if (target.StudyYearId is not int yearId || string.IsNullOrWhiteSpace(subjectTitle))
            return null;

        var title = Norm(subjectTitle);

        var candidates = await _db.Tracks.AsNoTracking()
            .Where(t => t.StudyYearId == yearId && (t.DepartmentId == null || t.DepartmentId == target.DepartmentId))
            .Select(t => new { t.Id, t.Title, t.DepartmentId })
            .ToListAsync(ct);

        // The department's own subject first, then one the whole year shares.
        return candidates
            .Where(t => Norm(t.Title) == title)
            .OrderByDescending(t => t.DepartmentId == target.DepartmentId)
            .Select(t => (int?)t.Id)
            .FirstOrDefault();
    }

    public async Task<int?> MatchReferenceAsync(int subjectId, ImportFile file, CancellationToken ct)
    {
        if (file.SourceType is null || string.IsNullOrWhiteSpace(file.ReferenceTitle))
            return null;

        var title = Norm(file.ReferenceTitle);
        var instructor = Norm(file.InstructorName);

        var linked = await _db.SubjectReferences.AsNoTracking()
            .Where(s => s.TrackId == subjectId && s.Reference.SourceType == file.SourceType)
            .Select(s => s.Reference)
            .ToListAsync(ct);

        return linked
            .Where(r => Norm(r.Title) == title && r.AcademicYear == file.AcademicYear && Norm(r.InstructorName) == instructor)
            .Select(r => (int?)r.Id)
            .FirstOrDefault();
    }

    /// <summary>Each proposed chapter's existing counterpart in the subject, by title or by chapter number.</summary>
    public async Task MatchChaptersAsync(int subjectId, IReadOnlyList<ImportChapter> chapters, CancellationToken ct)
    {
        var levels = await _db.Levels.AsNoTracking()
            .Where(l => l.TrackId == subjectId && !l.IsArchived)
            .Select(l => new { l.Id, l.Title })
            .ToListAsync(ct);

        var taken = new HashSet<int>();

        foreach (var chapter in chapters.OrderBy(c => c.SortOrder))
        {
            var title = Norm(chapter.Title);
            var number = NumberOf(chapter.Title);

            var match = levels.FirstOrDefault(l => !taken.Contains(l.Id) && Norm(l.Title) == title)
                     ?? (number is null ? null : levels.FirstOrDefault(l => !taken.Contains(l.Id) && NumberOf(l.Title) == number));

            chapter.MatchedLevelId = match?.Id;

            if (match is not null)
                taken.Add(match.Id);
        }
    }

    /// <summary>"Chapter 3: …", "الفصل الثالث", "3. Basic laws", "III" → 3. Null when there is no number.</summary>
    public static int? NumberOf(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;

        var match = KeywordNumber.Match(title);
        if (!match.Success)
            match = LeadingNumber.Match(title);
        if (!match.Success)
            return null;

        var n = match.Groups["n"].Value;

        if (int.TryParse(n, out var arabic))
            return arabic;

        var ordinal = Array.FindIndex(ArabicOrdinals, o => o.Length > 0 && (o == n || o.Replace("أ", "ا") == n));
        if (ordinal > 0)
            return ordinal;

        return RomanToInt(n);
    }

    private static int? RomanToInt(string roman)
    {
        var values = new Dictionary<char, int> { ['i'] = 1, ['v'] = 5, ['x'] = 10, ['l'] = 50, ['c'] = 100 };
        var total = 0;
        var s = roman.ToLowerInvariant();

        for (var i = 0; i < s.Length; i++)
        {
            if (!values.TryGetValue(s[i], out var v))
                return null;

            total += i + 1 < s.Length && values.TryGetValue(s[i + 1], out var next) && next > v ? -v : v;
        }

        return total > 0 ? total : null;
    }

    /// <summary>Loose comparison: case, spaces, punctuation and Arabic letter variants do not matter.</summary>
    public static string Norm(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var s = value.Trim().ToLowerInvariant()
            .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه');

        return Regex.Replace(s, @"[\s\p{P}]+", " ").Trim();
    }
}

public sealed record ResolvedTarget(int? UniversityId, int? FacultyId, int? StudyYearId, int? DepartmentId);
