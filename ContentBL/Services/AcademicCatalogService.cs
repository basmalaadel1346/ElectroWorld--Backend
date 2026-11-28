using ContentBL.DTOs;
using ContentDA.Context;
using ContentDA.Entities;
using ContentDA.Queries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Common.Results;
using Shared.Content;
using Shared.Users;

namespace ContentBL.Services;

/// <summary>
/// The university student's journey:
///
///   University → Faculty → Year → Department (only if the year has them) → Subject →
///   Source type → Academic year → Instructor / Reference → study, chapter by chapter.
///
/// Three rules shape it:
///
/// * <b>Only what is open.</b> Every list shows only what a new student could study
///   right now — an active university, published subjects with published content — plus,
///   for subjects, whatever the student already studies even if it has since been
///   archived ("those who started continue").
/// * <b>Every choice can change at any time, and progress never moves.</b> The profile and
///   an enrolment's reference are overwritten in place. Progress lives on lessons and
///   chapters of a particular subject, so it stays exactly where it was — under the old
///   university too — and is there again if the student comes back.
/// * <b>University students only.</b> The account type is fixed at first login; a child
///   account never reaches the university catalogue (403), and an account that has not
///   chosen yet is told to choose first (409).
/// </summary>
public sealed class AcademicCatalogService
{
    private readonly ContentDbContext _db;
    private readonly ILearnerAccount _accounts;
    private readonly ILogger<AcademicCatalogService> _logger;

    public AcademicCatalogService(ContentDbContext db, ILearnerAccount accounts, ILogger<AcademicCatalogService> logger)
    {
        _db = db;
        _accounts = accounts;
        _logger = logger;
    }

    // ------------------------------------------------------------------ browse

    public async Task<Result<List<CatalogItemResponse>>> GetUniversitiesAsync(Guid userId, CancellationToken ct)
    {
        if (await GateAsync(userId, ct) is { } denied)
            return Fail<List<CatalogItemResponse>>(denied);

        var open = OpenSubjects();

        var rows = await _db.Universities.AsNoTracking()
            .Where(u => u.Status == UniversityStatuses.Active)
            .OrderBy(u => u.SortOrder).ThenBy(u => u.Name)
            .Select(u => new CatalogItemResponse(u.Id, u.Name, u.NameEn, open.Count(t => t.UniversityId == u.Id)))
            .ToListAsync(ct);

        return Result<List<CatalogItemResponse>>.Success(rows);
    }

    public async Task<Result<List<CatalogItemResponse>>> GetFacultiesAsync(Guid userId, int universityId, CancellationToken ct)
    {
        if (await GateAsync(userId, ct) is { } denied)
            return Fail<List<CatalogItemResponse>>(denied);

        if (!await _db.Universities.AnyAsync(u => u.Id == universityId && u.Status == UniversityStatuses.Active, ct))
            return NotFound<List<CatalogItemResponse>>("الجامعة غير موجودة");

        var open = OpenSubjects();

        var rows = await _db.Faculties.AsNoTracking()
            .Where(f => f.UniversityId == universityId && f.Status == StructureStatuses.Active)
            .OrderBy(f => f.SortOrder).ThenBy(f => f.Name)
            .Select(f => new CatalogItemResponse(f.Id, f.Name, f.NameEn,
                open.Count(t => t.StudyYear!.FacultyId == f.Id)))
            .ToListAsync(ct);

        return Result<List<CatalogItemResponse>>.Success(rows);
    }

    public async Task<Result<List<CatalogYearResponse>>> GetYearsAsync(Guid userId, int facultyId, CancellationToken ct)
    {
        if (await GateAsync(userId, ct) is { } denied)
            return Fail<List<CatalogYearResponse>>(denied);

        if (!await _db.Faculties.AnyAsync(f => f.Id == facultyId && f.Status == StructureStatuses.Active
                                               && f.University.Status == UniversityStatuses.Active, ct))
            return NotFound<List<CatalogYearResponse>>("الكلية غير موجودة");

        var open = OpenSubjects();

        var rows = await _db.StudyYears.AsNoTracking()
            .Where(y => y.FacultyId == facultyId && y.Status == StructureStatuses.Active)
            .Select(y => new { Year = y, Subjects = open.Count(t => t.StudyYearId == y.Id) })
            .ToListAsync(ct);

        return Result<List<CatalogYearResponse>>.Success(rows
            .OrderBy(r => r.Year.SortOrder).ThenBy(r => StudyYearKinds.Rank(r.Year.Kind))
            .Select(r => new CatalogYearResponse(r.Year.Id, r.Year.Kind, r.Year.Name ?? r.Year.Kind,
                r.Year.HasDepartments, r.Subjects))
            .ToList());
    }

    public async Task<Result<List<CatalogItemResponse>>> GetDepartmentsAsync(Guid userId, int studyYearId, CancellationToken ct)
    {
        if (await GateAsync(userId, ct) is { } denied)
            return Fail<List<CatalogItemResponse>>(denied);

        var year = await ActiveYearAsync(studyYearId, ct);
        if (year is null)
            return NotFound<List<CatalogItemResponse>>("السنة غير موجودة");

        // "Shown only if the year has departments": a year without them answers with an
        // empty list, and the app skips the step.
        if (!year.HasDepartments)
            return Result<List<CatalogItemResponse>>.Success([]);

        var open = OpenSubjects();

        var rows = await _db.Departments.AsNoTracking()
            .Where(d => d.StudyYearId == studyYearId && d.Status == StructureStatuses.Active)
            .OrderBy(d => d.SortOrder).ThenBy(d => d.Name)
            .Select(d => new CatalogItemResponse(d.Id, d.Name, d.NameEn,
                open.Count(t => t.DepartmentId == d.Id || (t.StudyYearId == studyYearId && t.DepartmentId == null))))
            .ToListAsync(ct);

        return Result<List<CatalogItemResponse>>.Success(rows);
    }

    /// <summary>
    /// The year's subjects for this student: the department's own and the ones shared by the
    /// whole year (no department), open to new students — plus any the student already
    /// studies here, even if archived since.
    /// </summary>
    public async Task<Result<List<CatalogSubjectResponse>>> GetSubjectsAsync(
        Guid userId, int studyYearId, int? departmentId, CancellationToken ct)
    {
        if (await GateAsync(userId, ct) is { } denied)
            return Fail<List<CatalogSubjectResponse>>(denied);

        var year = await ActiveYearAsync(studyYearId, ct);
        if (year is null)
            return NotFound<List<CatalogSubjectResponse>>("السنة غير موجودة");

        if (year.HasDepartments && departmentId is null)
            return Result<List<CatalogSubjectResponse>>.Failure("السنة دي فيها أقسام، اختار القسم الأول");

        var enrollments = await _db.LearnerEnrollments.AsNoTracking()
            .Where(e => e.UserId == userId)
            .Select(e => new { e.TrackId, e.IsCurrent })
            .ToListAsync(ct);

        var enrolledIds = enrollments.Select(e => e.TrackId).ToList();
        var open = OpenSubjects();

        var subjects = await _db.Tracks.AsNoTracking()
            .Where(t => t.StudyYearId == studyYearId
                     && (t.DepartmentId == null || t.DepartmentId == departmentId))
            .Where(t => open.Any(o => o.Id == t.Id)
                     || (enrolledIds.Contains(t.Id) && t.Status != ContentStatuses.Draft))
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Title)
            .Select(t => new { t.Id, t.Title, t.Description, t.DepartmentId })
            .ToListAsync(ct);

        var chapters = await VisibleChapterCountsAsync(subjects.Select(s => s.Id).ToList(), userId, ct);

        return Result<List<CatalogSubjectResponse>>.Success(subjects
            .Select(s => new CatalogSubjectResponse(s.Id, s.Title, s.Description, s.DepartmentId,
                chapters.GetValueOrDefault(s.Id),
                enrolledIds.Contains(s.Id),
                enrollments.Any(e => e.TrackId == s.Id && e.IsCurrent)))
            .ToList());
    }

    /// <summary>
    /// The references a student may study a subject from — published, with a visible lesson
    /// in this subject — and the distinct source types, academic years and instructors among
    /// them, so the app asks only the questions that have more than one answer.
    /// </summary>
    public async Task<Result<SubjectReferencesResponse>> GetReferencesAsync(Guid userId, int subjectId, CancellationToken ct)
    {
        if (await GateAsync(userId, ct) is { } denied)
            return Fail<SubjectReferencesResponse>(denied);

        var subject = await StudentSubjectAsync(userId, subjectId, ct);
        if (subject is null)
            return NotFound<SubjectReferencesResponse>("المادة غير موجودة");

        var chosen = await _db.LearnerEnrollments.AsNoTracking()
            .Where(e => e.UserId == userId && e.TrackId == subjectId)
            .Select(e => e.ReferenceId)
            .FirstOrDefaultAsync(ct);

        var references = await _db.SubjectReferences.AsNoTracking()
            .Where(s => s.TrackId == subjectId
                     && (s.Reference.Status == ContentStatuses.Published
                         || (s.ReferenceId == chosen && s.Reference.Status == ContentStatuses.Archived)))
            .Select(s => new { s.Reference, s.SortOrder })
            .ToListAsync(ct);

        // Which chapters each reference covers here, from the lessons a learner may see.
        var coverage = (await _db.Lessons.AsNoTracking()
                .Where(l => l.Level.TrackId == subjectId && l.ReferenceId != null && !l.Level.IsArchived)
                .VisibleToLearners()
                .Select(l => new { ReferenceId = l.ReferenceId!.Value, l.LevelId })
                .ToListAsync(ct))
            .GroupBy(l => l.ReferenceId)
            .ToDictionary(g => g.Key, g => g.Select(l => l.LevelId).ToList());

        var items = references
            .Select(r => new { r.Reference, r.SortOrder, Lessons = coverage.GetValueOrDefault(r.Reference.Id) ?? [] })
            .Where(r => r.Lessons.Count > 0)
            .OrderBy(r => r.SortOrder)
            .ThenBy(r => ReferenceSourceTypes.All.ToList().IndexOf(r.Reference.SourceType))
            .ThenByDescending(r => r.Reference.AcademicYear)
            .ThenBy(r => r.Reference.Title)
            .Select(r => new CatalogReferenceResponse(
                r.Reference.Id, r.Reference.SourceType, r.Reference.Title, r.Reference.AcademicYear,
                r.Reference.InstructorName, r.Reference.InstructorRole,
                r.Lessons.Distinct().Count(), r.Lessons.Count, r.Reference.Id == chosen))
            .ToList();

        return Result<SubjectReferencesResponse>.Success(new SubjectReferencesResponse(
            subject.Id,
            subject.Title,
            items,
            ReferenceSourceTypes.All.Where(t => items.Any(i => i.SourceType == t)).ToList(),
            items.Where(i => i.AcademicYear is not null).Select(i => i.AcademicYear!.Value).Distinct().OrderByDescending(y => y).ToList(),
            items.Where(i => i.InstructorName is not null)
                .Select(i => new InstructorOption(i.InstructorName!, i.InstructorRole))
                .Distinct()
                .ToList()));
    }

    // ------------------------------------------------------------------ the student's choices

    public async Task<Result<MyAcademicsResponse>> GetMeAsync(Guid userId, CancellationToken ct)
    {
        var accountType = await _accounts.GetAccountTypeAsync(userId, ct);

        var profile = await _db.LearnerAcademicProfiles.AsNoTracking()
            .Include(p => p.University).Include(p => p.Faculty).Include(p => p.StudyYear).Include(p => p.Department)
            .FirstOrDefaultAsync(p => p.UserId == userId, ct);

        var enrollments = await DescribeEnrollmentsAsync(userId, accountType, ct);

        // Any track counts here, university subject or not (a course-based track such as
        // electronics-1 is a university student's current track too) — as long as it is
        // of the account's type. After an admin changed the type, the old one is not.
        var currentTypes = await _db.LearnerEnrollments.AsNoTracking()
            .Where(e => e.UserId == userId && e.IsCurrent)
            .Select(e => e.LearnerType)
            .ToListAsync(ct);

        var hasCurrentTrack = currentTypes.Any(t => LearnerTypeTransitionRules.CountsAsCurrent(true, t, accountType));

        return Result<MyAcademicsResponse>.Success(new MyAcademicsResponse(
            accountType,
            profile is null ? null : ToProfile(profile),
            enrollments.FirstOrDefault(e => e.IsCurrent),
            enrollments,
            TrackSelectionRequired: !hasCurrentTrack));
    }

    /// <summary>
    /// Saves where the student studies. The chain must hold together — the faculty in the
    /// university, the year in the faculty, the department in the year — and a department
    /// is required exactly when the year has departments. Overwrites any earlier choice;
    /// enrolments and progress are untouched.
    /// </summary>
    public async Task<Result<AcademicProfileResponse>> SaveProfileAsync(
        Guid userId, SaveAcademicProfileRequest request, CancellationToken ct)
    {
        if (await GateAsync(userId, ct) is { } denied)
            return Fail<AcademicProfileResponse>(denied);

        var year = await _db.StudyYears.AsNoTracking()
            .Include(y => y.Faculty).ThenInclude(f => f.University)
            .FirstOrDefaultAsync(y => y.Id == request.StudyYearId, ct);

        if (year is null
            || year.Status != StructureStatuses.Active
            || year.FacultyId != request.FacultyId
            || year.Faculty.Status != StructureStatuses.Active
            || year.Faculty.UniversityId != request.UniversityId
            || year.Faculty.University.Status != UniversityStatuses.Active)
            return Result<AcademicProfileResponse>.Failure("الجامعة والكلية والسنة لازم يكونوا متاحين وتابعين لبعض");

        if (year.HasDepartments)
        {
            if (request.DepartmentId is not int departmentId
                || !await _db.Departments.AnyAsync(d => d.Id == departmentId && d.StudyYearId == year.Id
                                                        && d.Status == StructureStatuses.Active, ct))
                return Result<AcademicProfileResponse>.Failure("السنة دي فيها أقسام، فلازم تختار قسم تابع لها");
        }
        else if (request.DepartmentId is not null)
        {
            return Result<AcademicProfileResponse>.Failure("السنة دي من غير أقسام، فمتبعتش قسم");
        }

        var profile = await _db.LearnerAcademicProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct);

        if (profile is null)
        {
            profile = new LearnerAcademicProfile { UserId = userId };
            _db.LearnerAcademicProfiles.Add(profile);
        }

        profile.UniversityId = request.UniversityId;
        profile.FacultyId = request.FacultyId;
        profile.StudyYearId = request.StudyYearId;
        profile.DepartmentId = request.DepartmentId;
        profile.UpdatedAt = DateTime.UtcNow;

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            _logger.LogWarning(ex, "Saving the academic profile of user {UserId} lost a race.", userId);
            return Result<AcademicProfileResponse>.Failure("تعذّر حفظ الاختيار بسبب طلب متزامن، برجاء إعادة المحاولة", ResultCodes.Conflict);
        }

        var saved = await _db.LearnerAcademicProfiles.AsNoTracking()
            .Include(p => p.University).Include(p => p.Faculty).Include(p => p.StudyYear).Include(p => p.Department)
            .FirstAsync(p => p.UserId == userId, ct);

        return Result<AcademicProfileResponse>.Success(ToProfile(saved));
    }

    /// <summary>
    /// Studies a subject from a reference: enrols (or re-opens an earlier enrolment), makes
    /// it current, and records the reference — which fixes the source type, academic year
    /// and instructor in one choice. Calling it again with another reference switches
    /// reference; calling it for another subject switches subject. Neither touches progress.
    /// </summary>
    public async Task<Result<AcademicEnrollmentResponse>> ChooseSubjectAsync(
        Guid userId, int subjectId, ChooseSubjectRequest request, CancellationToken ct)
    {
        if (await GateAsync(userId, ct) is { } denied)
            return Fail<AcademicEnrollmentResponse>(denied);

        var subject = await StudentSubjectAsync(userId, subjectId, ct);
        if (subject is null)
            return NotFound<AcademicEnrollmentResponse>("المادة غير موجودة");

        var all = await _db.LearnerEnrollments.Where(e => e.UserId == userId).ToListAsync(ct);
        var target = all.FirstOrDefault(e => e.TrackId == subjectId);

        if (request.ReferenceId is int referenceId)
        {
            // A published reference with content in this subject — or the archived one the
            // student already studies from, which they may keep.
            var allowed = await _db.SubjectReferences.AnyAsync(s =>
                s.TrackId == subjectId
                && s.ReferenceId == referenceId
                && (s.Reference.Status == ContentStatuses.Published
                    || (s.Reference.Status == ContentStatuses.Archived && target != null && target.ReferenceId == referenceId)), ct);

            if (!allowed)
                return Result<AcademicEnrollmentResponse>.Failure("المرجع ده مش متاح للمادة دي");
        }

        var now = DateTime.UtcNow;

        foreach (var enrollment in all.Where(e => e.IsCurrent && e.TrackId != subjectId))
        {
            enrollment.IsCurrent = false;
            enrollment.UpdatedAt = now;
        }

        if (target is null)
        {
            target = new LearnerEnrollment
            {
                UserId = userId,
                LearnerType = LearnerTypes.UniversityStudent,
                TrackId = subjectId,
                EnrolledAt = now
            };

            _db.LearnerEnrollments.Add(target);
        }

        target.IsCurrent = true;
        target.ReferenceId = request.ReferenceId ?? target.ReferenceId;
        target.UpdatedAt = now;

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Two taps at once: nothing was saved, and a retry succeeds.
            _logger.LogWarning(ex, "Choosing subject {SubjectId} for user {UserId} lost a race.", subjectId, userId);
            return Result<AcademicEnrollmentResponse>.Failure(
                "تعذّر حفظ الاختيار بسبب طلب متزامن، برجاء إعادة المحاولة", ResultCodes.Conflict);
        }

        // The gate above let only a UniversityStudent account through.
        var enrollments = await DescribeEnrollmentsAsync(userId, LearnerTypeNames.UniversityStudent, ct);
        return Result<AcademicEnrollmentResponse>.Success(enrollments.First(e => e.SubjectId == subjectId));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Subjects a NEW student could choose right now. A query, composed into others.</summary>
    private IQueryable<Track> OpenSubjects() =>
        _db.Tracks.Where(t => t.UniversityId != null && t.StudyYear!.Status == StructureStatuses.Active
                           && t.StudyYear.Faculty.Status == StructureStatuses.Active
                           && (t.DepartmentId == null || t.Department!.Status == StructureStatuses.Active))
            .OpenToNewLearners();

    /// <summary>A subject this student may open: open to new students, or one they already study (not a draft).</summary>
    private async Task<Track?> StudentSubjectAsync(Guid userId, int subjectId, CancellationToken ct)
    {
        var open = await OpenSubjects().AsNoTracking().FirstOrDefaultAsync(t => t.Id == subjectId, ct);

        if (open is not null)
            return open;

        return await _db.Tracks.AsNoTracking()
            .Where(t => t.Id == subjectId
                     && t.UniversityId != null
                     && t.Status != ContentStatuses.Draft
                     && t.University!.Status == UniversityStatuses.Active
                     && _db.LearnerEnrollments.Any(e => e.UserId == userId && e.TrackId == t.Id))
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Chapters this learner may see, per subject — one grouped query for the whole list.
    /// Per learner, so an archived chapter they completed is still in the total next to their
    /// completed count ("3 of 3", not "3 of 2"), and one they never started is not counted.
    /// </summary>
    private async Task<Dictionary<int, int>> VisibleChapterCountsAsync(List<int> trackIds, Guid userId, CancellationToken ct) =>
        trackIds.Count == 0
            ? []
            : await _db.Levels.AsNoTracking()
                .Where(l => l.TrackId != null && trackIds.Contains(l.TrackId.Value))
                .VisibleToLearner(userId)
                .GroupBy(l => l.TrackId!.Value)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count, ct);

    private Task<StudyYear?> ActiveYearAsync(int studyYearId, CancellationToken ct) =>
        _db.StudyYears.AsNoTracking()
            .FirstOrDefaultAsync(y => y.Id == studyYearId
                                   && y.Status == StructureStatuses.Active
                                   && y.Faculty.Status == StructureStatuses.Active
                                   && y.Faculty.University.Status == UniversityStatuses.Active, ct);

    /// <param name="accountType">
    /// The account's type: an enrolment of another type is listed (progress is never
    /// hidden) but never reported as current — see <see cref="LearnerTypeTransitionRules"/>.
    /// </param>
    private async Task<List<AcademicEnrollmentResponse>> DescribeEnrollmentsAsync(
        Guid userId, string? accountType, CancellationToken ct)
    {
        var rows = (await _db.LearnerEnrollments.AsNoTracking()
            .Where(e => e.UserId == userId && e.Track.UniversityId != null)
            .Select(e => new
            {
                e.TrackId,
                e.Track.Title,
                e.Track.UniversityId,
                e.IsCurrent,
                e.LearnerType,
                e.ReferenceId,
                ReferenceTitle = e.Reference == null ? null : e.Reference.Title,
                SourceType = e.Reference == null ? null : e.Reference.SourceType,
                AcademicYear = e.Reference == null ? null : e.Reference.AcademicYear,
                InstructorName = e.Reference == null ? null : e.Reference.InstructorName,
                Available = e.Track.Status != ContentStatuses.Draft
                         && e.Track.University!.Status == UniversityStatuses.Active,
                Completed = _db.ChapterCompletions.Count(c => c.UserId == userId && c.Level.TrackId == e.TrackId)
            })
            .ToListAsync(ct))
            .Select(r => new
            {
                Row = r,
                IsCurrent = LearnerTypeTransitionRules.CountsAsCurrent(r.IsCurrent, r.LearnerType, accountType)
            })
            .ToList();

        var chapters = await VisibleChapterCountsAsync(rows.Select(r => r.Row.TrackId).ToList(), userId, ct);

        return rows
            .OrderByDescending(r => r.IsCurrent)
            .ThenBy(r => r.Row.Title)
            .Select(r => new AcademicEnrollmentResponse(
                r.Row.TrackId, r.Row.Title, r.Row.UniversityId, r.Row.ReferenceId, r.Row.ReferenceTitle, r.Row.SourceType,
                r.Row.AcademicYear, r.Row.InstructorName, r.IsCurrent, r.Row.Available, r.Row.Completed,
                chapters.GetValueOrDefault(r.Row.TrackId)))
            .ToList();
    }

    /// <summary>Null when the caller may use the university catalogue; otherwise why not.</summary>
    private async Task<(string Message, string Code)?> GateAsync(Guid userId, CancellationToken ct)
    {
        var accountType = await _accounts.GetAccountTypeAsync(userId, ct);

        return accountType switch
        {
            LearnerTypeNames.UniversityStudent => null,
            // A learner who has not chosen yet can fix it; a Parent or admin account cannot.
            null when await _accounts.IsLearnerAsync(userId, ct) =>
                ("اختار نوع الحساب الأول (PUT /api/users/me/account-type)", ResultCodes.Conflict),
            _ => ("المسار الجامعي لحسابات الطلاب الجامعيين بس", ResultCodes.Forbidden)
        };
    }

    private static AcademicProfileResponse ToProfile(LearnerAcademicProfile profile) => new(
        profile.UniversityId, profile.University.Name,
        profile.FacultyId, profile.Faculty.Name,
        profile.StudyYearId, profile.StudyYear.Name ?? profile.StudyYear.Kind,
        profile.DepartmentId, profile.Department?.Name,
        profile.UpdatedAt);

    private static Result<T> Fail<T>((string Message, string Code) reason) => Result<T>.Failure(reason.Message, reason.Code);

    private static Result<T> NotFound<T>(string message) => Result<T>.Failure(message, ResultCodes.NotFound);
}
