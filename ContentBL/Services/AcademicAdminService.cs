using System.Text.RegularExpressions;
using ContentBL.DTOs;
using ContentDA.Context;
using ContentDA.Entities;
using ContentDA.Queries;
using Microsoft.EntityFrameworkCore;
using Shared.Common.Results;
using Shared.Content;
using Shared.Users;

namespace ContentBL.Services;

/// <summary>
/// The admin side of the university structure: universities, faculties, years,
/// departments, subjects and references.
///
/// The permission table it implements:
///
/// | | Platform admin | University admin |
/// |---|---|---|
/// | Create a university, assign its admin, change its status | yes | no |
/// | Faculties, years, departments, subjects, references | every university | own only |
///
/// Every id is checked through <see cref="ContentAccess"/>; something outside the
/// caller's university reads as NotFound, never as Forbidden, because confirming that
/// it exists would itself be seeing outside their university.
///
/// Nothing with students under it is ever deleted. A university is suspended or
/// archived; a faculty, year or department archived; a subject or reference archived.
/// Delete is for structure nobody has used yet.
/// </summary>
public sealed class AcademicAdminService
{
    private static readonly Regex CodePattern = new("^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$", RegexOptions.Compiled);

    private readonly ContentDbContext _db;
    private readonly ContentAccess _access;
    private readonly IAdminDirectory _admins;

    public AcademicAdminService(ContentDbContext db, ContentAccess access, IAdminDirectory admins)
    {
        _db = db;
        _access = access;
        _admins = admins;
    }

    // ================================================================ universities

    public async Task<Result<List<UniversityResponse>>> GetUniversitiesAsync(ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var rows = await _db.Universities.AsNoTracking()
            .Where(u => scope.IsPlatformAdmin || scope.UniversityIds.Contains(u.Id))
            .OrderBy(u => u.SortOrder).ThenBy(u => u.Name)
            .Select(u => new UniversityResponse(
                u.Id, u.Code, u.Name, u.NameEn, u.Status, u.SortOrder,
                u.Faculties.Count,
                _db.Tracks.Count(t => t.UniversityId == u.Id)))
            .ToListAsync(ct);

        return Result<List<UniversityResponse>>.Success(rows);
    }

    public async Task<Result<UniversityResponse>> CreateUniversityAsync(
        CreateUniversityRequest request, ContentActor actor, CancellationToken ct)
    {
        if (!actor.IsPlatformAdmin)
            return Forbidden<UniversityResponse>();

        var code = request.Code?.Trim().ToLowerInvariant() ?? string.Empty;

        if (!CodePattern.IsMatch(code))
            return Result<UniversityResponse>.Failure("الكود لازم يكون من 3 لـ 40 حرف إنجليزي صغير أو رقم أو -");

        if (RequireName(request.Name, 200) is { } nameError)
            return Result<UniversityResponse>.Failure(nameError);

        if (await _db.Universities.AnyAsync(u => u.Code == code, ct))
            return Result<UniversityResponse>.Failure("فيه جامعة بنفس الكود", ResultCodes.Conflict);

        var university = new University
        {
            Code = code,
            Name = request.Name.Trim(),
            NameEn = Clean(request.NameEn),
            SortOrder = request.SortOrder,
            Status = UniversityStatuses.Active,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _db.Universities.Add(university);
        await _db.SaveChangesAsync(ct);

        return Result<UniversityResponse>.Success(new UniversityResponse(
            university.Id, university.Code, university.Name, university.NameEn, university.Status, university.SortOrder, 0, 0));
    }

    public async Task<Result<UniversityResponse>> UpdateUniversityAsync(
        int id, UpdateUniversityRequest request, ContentActor actor, CancellationToken ct)
    {
        if (!actor.IsPlatformAdmin)
            return Forbidden<UniversityResponse>();

        var university = await _db.Universities.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (university is null)
            return NotFound<UniversityResponse>("الجامعة غير موجودة");

        if (RequireName(request.Name, 200) is { } nameError)
            return Result<UniversityResponse>.Failure(nameError);

        university.Name = request.Name.Trim();
        university.NameEn = Clean(request.NameEn);
        university.SortOrder = request.SortOrder;
        university.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        return await DescribeUniversityAsync(id, ct);
    }

    /// <summary>
    /// Active → Suspended → Archived (and back). Suspension hides every subject of the
    /// university from its students at once; their progress is untouched and returns
    /// with the university.
    /// </summary>
    public async Task<Result<UniversityResponse>> SetUniversityStatusAsync(
        int id, string status, ContentActor actor, CancellationToken ct)
    {
        if (!actor.IsPlatformAdmin)
            return Forbidden<UniversityResponse>();

        var normalized = UniversityStatuses.All.FirstOrDefault(s => string.Equals(s, status?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (normalized is null)
            return Result<UniversityResponse>.Failure($"الحالة لازم تكون واحدة من: {string.Join(", ", UniversityStatuses.All)}");

        var university = await _db.Universities.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (university is null)
            return NotFound<UniversityResponse>("الجامعة غير موجودة");

        university.Status = normalized;
        university.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return await DescribeUniversityAsync(id, ct);
    }

    public async Task<Result> DeleteUniversityAsync(int id, ContentActor actor, CancellationToken ct)
    {
        if (!actor.IsPlatformAdmin)
            return Result.Failure("ليس لديك صلاحية", ResultCodes.Forbidden);

        var university = await _db.Universities.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (university is null)
            return Result.Failure("الجامعة غير موجودة", ResultCodes.NotFound);

        // "A university with students or content cannot be deleted."
        var hasContent = await _db.Faculties.AnyAsync(f => f.UniversityId == id, ct)
                      || await _db.Tracks.AnyAsync(t => t.UniversityId == id, ct)
                      || await _db.LearnerAcademicProfiles.AnyAsync(p => p.UniversityId == id, ct);

        if (hasContent)
            return Result.Failure(
                "الجامعة فيها محتوى أو طلاب، فمينفعش تتمسح. أوقفها (Suspended) أو أرشفها بدل كده.",
                ResultCodes.Conflict, ResultCodes.InUse);

        _db.Universities.Remove(university);
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result<List<UniversityAdminResponse>>> GetUniversityAdminsAsync(
        int universityId, ContentActor actor, CancellationToken ct)
    {
        if (!actor.IsPlatformAdmin)
            return Forbidden<List<UniversityAdminResponse>>();

        if (!await _db.Universities.AnyAsync(u => u.Id == universityId, ct))
            return NotFound<List<UniversityAdminResponse>>("الجامعة غير موجودة");

        var admins = await _admins.GetUniversityAdminsAsync(universityId, ct);

        return Result<List<UniversityAdminResponse>>.Success(admins
            .Select(a => new UniversityAdminResponse(a.UserId, a.FullName, a.Email, a.AssignedAt))
            .ToList());
    }

    public async Task<Result<UniversityAdminResponse>> AssignUniversityAdminAsync(
        int universityId, AssignUniversityAdminRequest request, ContentActor actor, CancellationToken ct)
    {
        if (!actor.IsPlatformAdmin)
            return Forbidden<UniversityAdminResponse>();

        if (!await _db.Universities.AnyAsync(u => u.Id == universityId, ct))
            return NotFound<UniversityAdminResponse>("الجامعة غير موجودة");

        var grant = await _admins.GrantUniversityAdminAsync(request.Email, universityId, actor.UserId, ct);

        return grant.Succeeded
            ? Result<UniversityAdminResponse>.Success(new UniversityAdminResponse(
                grant.Admin!.UserId, grant.Admin.FullName, grant.Admin.Email, grant.Admin.AssignedAt))
            : Result<UniversityAdminResponse>.Failure(grant.Error!);
    }

    public async Task<Result> RemoveUniversityAdminAsync(int universityId, Guid userId, ContentActor actor, CancellationToken ct)
    {
        if (!actor.IsPlatformAdmin)
            return Result.Failure("ليس لديك صلاحية", ResultCodes.Forbidden);

        return await _admins.RevokeUniversityAdminAsync(userId, universityId, ct)
            ? Result.Success()
            : Result.Failure("الأدمن ده مش مربوط بالجامعة دي", ResultCodes.NotFound);
    }

    // ================================================================ faculties

    public async Task<Result<List<FacultyResponse>>> GetFacultiesAsync(int universityId, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!scope.Covers(universityId) || !await _db.Universities.AnyAsync(u => u.Id == universityId, ct))
            return NotFound<List<FacultyResponse>>("الجامعة غير موجودة");

        var rows = await _db.Faculties.AsNoTracking()
            .Where(f => f.UniversityId == universityId)
            .OrderBy(f => f.SortOrder).ThenBy(f => f.Name)
            .Select(f => new FacultyResponse(f.Id, f.UniversityId, f.Name, f.NameEn, f.Status, f.SortOrder, f.Years.Count))
            .ToListAsync(ct);

        return Result<List<FacultyResponse>>.Success(rows);
    }

    public async Task<Result<FacultyResponse>> CreateFacultyAsync(
        int universityId, SaveFacultyRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!scope.Covers(universityId) || !await _db.Universities.AnyAsync(u => u.Id == universityId, ct))
            return NotFound<FacultyResponse>("الجامعة غير موجودة");

        if (await IsArchivedUniversityAsync(universityId, ct))
            return Closed<FacultyResponse>();

        if (RequireName(request.Name, 200) is { } error)
            return Result<FacultyResponse>.Failure(error);

        var name = request.Name.Trim();

        if (await _db.Faculties.AnyAsync(f => f.UniversityId == universityId && f.Name == name, ct))
            return Result<FacultyResponse>.Failure("فيه كلية بنفس الاسم في الجامعة دي", ResultCodes.Conflict);

        var faculty = new Faculty
        {
            UniversityId = universityId,
            Name = name,
            NameEn = Clean(request.NameEn),
            SortOrder = request.SortOrder,
            Status = StructureStatuses.Active,
            CreatedAt = DateTime.UtcNow
        };

        _db.Faculties.Add(faculty);
        await _db.SaveChangesAsync(ct);

        return Result<FacultyResponse>.Success(new FacultyResponse(
            faculty.Id, faculty.UniversityId, faculty.Name, faculty.NameEn, faculty.Status, faculty.SortOrder, 0));
    }

    public async Task<Result<FacultyResponse>> UpdateFacultyAsync(
        int id, SaveFacultyRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageFacultyAsync(scope, id, ct))
            return NotFound<FacultyResponse>("الكلية غير موجودة");

        if (RequireName(request.Name, 200) is { } error)
            return Result<FacultyResponse>.Failure(error);

        var faculty = await _db.Faculties.FirstAsync(f => f.Id == id, ct);
        var name = request.Name.Trim();

        if (await _db.Faculties.AnyAsync(f => f.UniversityId == faculty.UniversityId && f.Name == name && f.Id != id, ct))
            return Result<FacultyResponse>.Failure("فيه كلية بنفس الاسم في الجامعة دي", ResultCodes.Conflict);

        faculty.Name = name;
        faculty.NameEn = Clean(request.NameEn);
        faculty.SortOrder = request.SortOrder;
        await _db.SaveChangesAsync(ct);

        return Result<FacultyResponse>.Success(new FacultyResponse(
            faculty.Id, faculty.UniversityId, faculty.Name, faculty.NameEn, faculty.Status, faculty.SortOrder,
            await _db.StudyYears.CountAsync(y => y.FacultyId == id, ct)));
    }

    public async Task<Result> SetFacultyStatusAsync(int id, string status, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageFacultyAsync(scope, id, ct))
            return Result.Failure("الكلية غير موجودة", ResultCodes.NotFound);

        if (NormalizeStructureStatus(status) is not { } normalized)
            return Result.Failure("الحالة لازم تكون Active أو Archived");

        var faculty = await _db.Faculties.FirstAsync(f => f.Id == id, ct);
        faculty.Status = normalized;
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> DeleteFacultyAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageFacultyAsync(scope, id, ct))
            return Result.Failure("الكلية غير موجودة", ResultCodes.NotFound);

        if (await _db.StudyYears.AnyAsync(y => y.FacultyId == id, ct)
            || await _db.LearnerAcademicProfiles.AnyAsync(p => p.FacultyId == id, ct))
            return Result.Failure("الكلية فيها سنين دراسية أو طلاب، فمينفعش تتمسح. أرشفها بدل كده.", ResultCodes.Conflict, ResultCodes.InUse);

        _db.Faculties.Remove(await _db.Faculties.FirstAsync(f => f.Id == id, ct));
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ================================================================ years

    public async Task<Result<List<StudyYearResponse>>> GetYearsAsync(int facultyId, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageFacultyAsync(scope, facultyId, ct))
            return NotFound<List<StudyYearResponse>>("الكلية غير موجودة");

        var years = await _db.StudyYears.AsNoTracking()
            .Where(y => y.FacultyId == facultyId)
            .Select(y => new
            {
                Year = y,
                Departments = y.Departments.Count,
                Subjects = _db.Tracks.Count(t => t.StudyYearId == y.Id)
            })
            .ToListAsync(ct);

        return Result<List<StudyYearResponse>>.Success(years
            .OrderBy(y => y.Year.SortOrder).ThenBy(y => StudyYearKinds.Rank(y.Year.Kind))
            .Select(y => ToYear(y.Year, y.Departments, y.Subjects))
            .ToList());
    }

    public async Task<Result<StudyYearResponse>> CreateYearAsync(
        int facultyId, SaveStudyYearRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageFacultyAsync(scope, facultyId, ct))
            return NotFound<StudyYearResponse>("الكلية غير موجودة");

        if (await IsArchivedUniversityAsync(
                await _db.Faculties.Where(f => f.Id == facultyId).Select(f => (int?)f.UniversityId).FirstOrDefaultAsync(ct), ct))
            return Closed<StudyYearResponse>();

        var kind = StudyYearKinds.Normalize(request.Kind);
        if (kind is null)
            return Result<StudyYearResponse>.Failure($"السنة لازم تكون واحدة من: {string.Join(", ", StudyYearKinds.All)}");

        if (await _db.StudyYears.AnyAsync(y => y.FacultyId == facultyId && y.Kind == kind, ct))
            return Result<StudyYearResponse>.Failure("السنة دي موجودة بالفعل في الكلية", ResultCodes.Conflict);

        var year = new StudyYear
        {
            FacultyId = facultyId,
            Kind = kind,
            Name = Clean(request.Name),
            HasDepartments = request.HasDepartments,
            SortOrder = request.SortOrder ?? StudyYearKinds.Rank(kind),
            Status = StructureStatuses.Active,
            CreatedAt = DateTime.UtcNow
        };

        _db.StudyYears.Add(year);
        await _db.SaveChangesAsync(ct);

        return Result<StudyYearResponse>.Success(ToYear(year, 0, 0));
    }

    public async Task<Result<StudyYearResponse>> UpdateYearAsync(
        int id, SaveStudyYearRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageStudyYearAsync(scope, id, ct))
            return NotFound<StudyYearResponse>("السنة غير موجودة");

        var year = await _db.StudyYears.FirstAsync(y => y.Id == id, ct);
        var kind = StudyYearKinds.Normalize(request.Kind) ?? year.Kind;

        if (kind != year.Kind && await _db.StudyYears.AnyAsync(y => y.FacultyId == year.FacultyId && y.Kind == kind, ct))
            return Result<StudyYearResponse>.Failure("السنة دي موجودة بالفعل في الكلية", ResultCodes.Conflict);

        var departments = await _db.Departments.CountAsync(d => d.StudyYearId == id, ct);

        // Turning departments off under existing departments would strand them and every
        // subject filed under one.
        if (!request.HasDepartments && departments > 0)
            return Result<StudyYearResponse>.Failure("السنة دي فيها أقسام، أرشفها الأول قبل ما تلغي الأقسام", ResultCodes.Conflict);

        year.Kind = kind;
        year.Name = Clean(request.Name);
        year.HasDepartments = request.HasDepartments;
        year.SortOrder = request.SortOrder ?? year.SortOrder;
        await _db.SaveChangesAsync(ct);

        return Result<StudyYearResponse>.Success(ToYear(year, departments,
            await _db.Tracks.CountAsync(t => t.StudyYearId == id, ct)));
    }

    public async Task<Result> SetYearStatusAsync(int id, string status, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageStudyYearAsync(scope, id, ct))
            return Result.Failure("السنة غير موجودة", ResultCodes.NotFound);

        if (NormalizeStructureStatus(status) is not { } normalized)
            return Result.Failure("الحالة لازم تكون Active أو Archived");

        (await _db.StudyYears.FirstAsync(y => y.Id == id, ct)).Status = normalized;
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> DeleteYearAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageStudyYearAsync(scope, id, ct))
            return Result.Failure("السنة غير موجودة", ResultCodes.NotFound);

        if (await _db.Departments.AnyAsync(d => d.StudyYearId == id, ct)
            || await _db.Tracks.AnyAsync(t => t.StudyYearId == id, ct)
            || await _db.LearnerAcademicProfiles.AnyAsync(p => p.StudyYearId == id, ct))
            return Result.Failure("السنة فيها أقسام أو مواد أو طلاب، فمينفعش تتمسح. أرشفها بدل كده.", ResultCodes.Conflict, ResultCodes.InUse);

        _db.StudyYears.Remove(await _db.StudyYears.FirstAsync(y => y.Id == id, ct));
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ================================================================ departments

    public async Task<Result<List<DepartmentResponse>>> GetDepartmentsAsync(int studyYearId, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageStudyYearAsync(scope, studyYearId, ct))
            return NotFound<List<DepartmentResponse>>("السنة غير موجودة");

        var rows = await _db.Departments.AsNoTracking()
            .Where(d => d.StudyYearId == studyYearId)
            .OrderBy(d => d.SortOrder).ThenBy(d => d.Name)
            .Select(d => new DepartmentResponse(d.Id, d.StudyYearId, d.Name, d.NameEn, d.Status, d.SortOrder,
                _db.Tracks.Count(t => t.DepartmentId == d.Id)))
            .ToListAsync(ct);

        return Result<List<DepartmentResponse>>.Success(rows);
    }

    public async Task<Result<DepartmentResponse>> CreateDepartmentAsync(
        int studyYearId, SaveDepartmentRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageStudyYearAsync(scope, studyYearId, ct))
            return NotFound<DepartmentResponse>("السنة غير موجودة");

        var year = await _db.StudyYears.Include(y => y.Faculty).FirstAsync(y => y.Id == studyYearId, ct);

        if (await IsArchivedUniversityAsync(year.Faculty.UniversityId, ct))
            return Closed<DepartmentResponse>();

        // "Shown only if the Year has departments" — and created only then, too.
        if (!year.HasDepartments)
            return Result<DepartmentResponse>.Failure("السنة دي من غير أقسام. فعّل الأقسام للسنة الأول.");

        if (RequireName(request.Name, 200) is { } error)
            return Result<DepartmentResponse>.Failure(error);

        var name = request.Name.Trim();

        if (await _db.Departments.AnyAsync(d => d.StudyYearId == studyYearId && d.Name == name, ct))
            return Result<DepartmentResponse>.Failure("فيه قسم بنفس الاسم في السنة دي", ResultCodes.Conflict);

        var department = new Department
        {
            StudyYearId = studyYearId,
            Name = name,
            NameEn = Clean(request.NameEn),
            SortOrder = request.SortOrder,
            Status = StructureStatuses.Active,
            CreatedAt = DateTime.UtcNow
        };

        _db.Departments.Add(department);
        await _db.SaveChangesAsync(ct);

        return Result<DepartmentResponse>.Success(new DepartmentResponse(
            department.Id, department.StudyYearId, department.Name, department.NameEn, department.Status, department.SortOrder, 0));
    }

    public async Task<Result<DepartmentResponse>> UpdateDepartmentAsync(
        int id, SaveDepartmentRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageDepartmentAsync(scope, id, ct))
            return NotFound<DepartmentResponse>("القسم غير موجود");

        if (RequireName(request.Name, 200) is { } error)
            return Result<DepartmentResponse>.Failure(error);

        var department = await _db.Departments.FirstAsync(d => d.Id == id, ct);
        var name = request.Name.Trim();

        if (await _db.Departments.AnyAsync(d => d.StudyYearId == department.StudyYearId && d.Name == name && d.Id != id, ct))
            return Result<DepartmentResponse>.Failure("فيه قسم بنفس الاسم في السنة دي", ResultCodes.Conflict);

        department.Name = name;
        department.NameEn = Clean(request.NameEn);
        department.SortOrder = request.SortOrder;
        await _db.SaveChangesAsync(ct);

        return Result<DepartmentResponse>.Success(new DepartmentResponse(
            department.Id, department.StudyYearId, department.Name, department.NameEn, department.Status, department.SortOrder,
            await _db.Tracks.CountAsync(t => t.DepartmentId == id, ct)));
    }

    public async Task<Result> SetDepartmentStatusAsync(int id, string status, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageDepartmentAsync(scope, id, ct))
            return Result.Failure("القسم غير موجود", ResultCodes.NotFound);

        if (NormalizeStructureStatus(status) is not { } normalized)
            return Result.Failure("الحالة لازم تكون Active أو Archived");

        (await _db.Departments.FirstAsync(d => d.Id == id, ct)).Status = normalized;
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> DeleteDepartmentAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageDepartmentAsync(scope, id, ct))
            return Result.Failure("القسم غير موجود", ResultCodes.NotFound);

        if (await _db.Tracks.AnyAsync(t => t.DepartmentId == id, ct)
            || await _db.LearnerAcademicProfiles.AnyAsync(p => p.DepartmentId == id, ct))
            return Result.Failure("القسم فيه مواد أو طلاب، فمينفعش يتمسح. أرشفه بدل كده.", ResultCodes.Conflict, ResultCodes.InUse);

        _db.Departments.Remove(await _db.Departments.FirstAsync(d => d.Id == id, ct));
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ================================================================ subjects

    public async Task<Result<List<SubjectResponse>>> GetSubjectsAsync(
        int studyYearId, int? departmentId, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageStudyYearAsync(scope, studyYearId, ct))
            return NotFound<List<SubjectResponse>>("السنة غير موجودة");

        // ONE query for the whole list, whatever its length: the counts and the
        // "visible to students" flag are correlated subqueries of the same SELECT. It used
        // to be five queries per subject (DescribeSubjectAsync in a loop).
        var subjects = await DescribeSubjects(_db.Tracks
                .Where(t => t.StudyYearId == studyYearId && (departmentId == null || t.DepartmentId == departmentId))
                .OrderBy(t => t.SortOrder).ThenBy(t => t.Title))
            .ToListAsync(ct);

        return Result<List<SubjectResponse>>.Success(subjects);
    }

    /// <summary>
    /// A subject is a chapter-shaped track of the university audience, created as a Draft:
    /// nothing reaches students until an admin publishes it AND it has a published
    /// reference with a published lesson.
    /// </summary>
    public async Task<Result<SubjectResponse>> CreateSubjectAsync(
        int studyYearId, CreateSubjectRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageStudyYearAsync(scope, studyYearId, ct))
            return NotFound<SubjectResponse>("السنة غير موجودة");

        if (RequireName(request.Title, 200) is { } error)
            return Result<SubjectResponse>.Failure(error);

        var year = await _db.StudyYears.Include(y => y.Faculty).FirstAsync(y => y.Id == studyYearId, ct);

        if (await IsArchivedUniversityAsync(year.Faculty.UniversityId, ct))
            return Closed<SubjectResponse>();

        if (request.DepartmentId is int departmentId
            && !await _db.Departments.AnyAsync(d => d.Id == departmentId && d.StudyYearId == studyYearId, ct))
            return Result<SubjectResponse>.Failure("القسم ده مش تابع للسنة دي");

        var title = request.Title.Trim();

        if (await _db.Tracks.AnyAsync(t => t.StudyYearId == studyYearId && t.DepartmentId == request.DepartmentId && t.Title == title, ct))
            return Result<SubjectResponse>.Failure("فيه مادة بنفس الاسم في نفس السنة والقسم", ResultCodes.Conflict);

        var code = request.Code?.Trim().ToLowerInvariant();

        if (code is not null && !CodePattern.IsMatch(code))
            return Result<SubjectResponse>.Failure("الكود لازم يكون من 3 لـ 40 حرف إنجليزي صغير أو رقم أو -");

        code ??= $"subj-{Guid.NewGuid():N}"[..17];

        if (await _db.Tracks.AnyAsync(t => t.Code == code, ct))
            return Result<SubjectResponse>.Failure("فيه مادة بنفس الكود", ResultCodes.Conflict);

        var subject = new Track
        {
            Code = code,
            LearnerType = LearnerTypes.UniversityStudent,
            Title = title,
            Description = Clean(request.Description),
            SortOrder = 0,
            IsActive = true,
            // The university shape: chapters taught from several references, and a student
            // may declare a chapter done (007's decision for university courses).
            UsesChapters = true,
            AllowsSelfDeclaredSkip = true,
            UniversityId = year.Faculty.UniversityId,
            StudyYearId = studyYearId,
            DepartmentId = request.DepartmentId,
            Status = ContentStatuses.Draft,
            CreatedAt = DateTime.UtcNow
        };

        _db.Tracks.Add(subject);
        await _db.SaveChangesAsync(ct);

        return Result<SubjectResponse>.Success(await DescribeSubjectAsync(subject.Id, ct));
    }

    public async Task<Result<SubjectResponse>> UpdateSubjectAsync(
        int id, UpdateSubjectRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await IsUniversitySubjectAsync(id, ct) || !await _access.CanManageTrackAsync(scope, id, ct))
            return NotFound<SubjectResponse>("المادة غير موجودة");

        if (RequireName(request.Title, 200) is { } error)
            return Result<SubjectResponse>.Failure(error);

        var subject = await _db.Tracks.FirstAsync(t => t.Id == id, ct);
        var title = request.Title.Trim();

        if (await _db.Tracks.AnyAsync(t => t.StudyYearId == subject.StudyYearId && t.DepartmentId == subject.DepartmentId
                                          && t.Title == title && t.Id != id, ct))
            return Result<SubjectResponse>.Failure("فيه مادة بنفس الاسم في نفس السنة والقسم", ResultCodes.Conflict);

        subject.Title = title;
        subject.Description = Clean(request.Description);
        await _db.SaveChangesAsync(ct);

        return Result<SubjectResponse>.Success(await DescribeSubjectAsync(id, ct));
    }

    public async Task<Result<SubjectResponse>> SetSubjectStatusAsync(int id, string status, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await IsUniversitySubjectAsync(id, ct) || !await _access.CanManageTrackAsync(scope, id, ct))
            return NotFound<SubjectResponse>("المادة غير موجودة");

        var normalized = NormalizeContentStatus(status);
        if (normalized is null)
            return Result<SubjectResponse>.Failure("الحالة لازم تكون Draft أو Published أو Archived");

        var subject = await _db.Tracks.FirstAsync(t => t.Id == id, ct);

        // Back to Draft would hide the subject from students who already study it — that
        // is what Archived is for, and it lets them continue.
        if (normalized == ContentStatuses.Draft && subject.Status != ContentStatuses.Draft
            && await _db.LearnerEnrollments.AnyAsync(e => e.TrackId == id, ct))
            return Result<SubjectResponse>.Failure("فيه طلاب بيدرسوا المادة دي، فمينفعش ترجع مسودة. أرشفها بدل كده.", ResultCodes.Conflict, ResultCodes.HasLearners);

        subject.Status = normalized;
        await _db.SaveChangesAsync(ct);

        return Result<SubjectResponse>.Success(await DescribeSubjectAsync(id, ct));
    }

    public async Task<Result> DeleteSubjectAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await IsUniversitySubjectAsync(id, ct) || !await _access.CanManageTrackAsync(scope, id, ct))
            return Result.Failure("المادة غير موجودة", ResultCodes.NotFound);

        if (await _db.Levels.AnyAsync(l => l.TrackId == id, ct)
            || await _db.LearnerEnrollments.AnyAsync(e => e.TrackId == id, ct)
            || await _db.SubjectReferences.AnyAsync(s => s.TrackId == id, ct))
            return Result.Failure("المادة فيها شابترات أو مراجع أو طلاب، فمينفعش تتمسح. أرشفها بدل كده.", ResultCodes.Conflict, ResultCodes.InUse);

        _db.Tracks.Remove(await _db.Tracks.FirstAsync(t => t.Id == id, ct));
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ================================================================ references

    public async Task<Result<List<ReferenceResponse>>> GetReferencesAsync(int subjectId, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await IsUniversitySubjectAsync(subjectId, ct) || !await _access.CanManageTrackAsync(scope, subjectId, ct))
            return NotFound<List<ReferenceResponse>>("المادة غير موجودة");

        var references = await _db.SubjectReferences.AsNoTracking()
            .Where(s => s.TrackId == subjectId)
            .OrderBy(s => s.SortOrder).ThenBy(s => s.Reference.SourceType).ThenBy(s => s.Reference.Title)
            .Select(s => s.ReferenceId)
            .ToListAsync(ct);

        var result = new List<ReferenceResponse>(references.Count);
        foreach (var id in references)
            result.Add(await DescribeReferenceAsync(id, subjectId, ct));

        return Result<List<ReferenceResponse>>.Success(result);
    }

    /// <summary>
    /// Creates a reference and links it to the subject. Unique within the subject by
    /// (source type, title, academic year, instructor) — a second "2026 book by Dr X" is
    /// the first one, and the admin is told so instead of getting a duplicate.
    /// </summary>
    public async Task<Result<ReferenceResponse>> CreateReferenceAsync(
        int subjectId, SaveReferenceRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await IsUniversitySubjectAsync(subjectId, ct) || !await _access.CanManageTrackAsync(scope, subjectId, ct))
            return NotFound<ReferenceResponse>("المادة غير موجودة");

        if (await IsArchivedUniversityAsync(await UniversityOfSubjectAsync(subjectId, ct), ct))
            return Closed<ReferenceResponse>();

        var validated = ValidateReference(request);
        if (!validated.IsSuccess)
            return Result<ReferenceResponse>.Failure(validated.Error!);

        var (sourceType, title, year, instructor, role) = validated.Value;

        if (await FindDuplicateAsync(subjectId, sourceType, title, year, instructor, exceptId: null, ct) is int existing)
            return Result<ReferenceResponse>.Failure($"المرجع ده موجود بالفعل في المادة (رقم {existing})", ResultCodes.Conflict);

        var subject = await _db.Tracks.AsNoTracking().FirstAsync(t => t.Id == subjectId, ct);

        var reference = new Reference
        {
            SourceType = sourceType,
            Title = title,
            AcademicYear = year,
            InstructorName = instructor,
            InstructorRole = role,
            Status = ContentStatuses.Draft,
            OwnerUniversityId = subject.UniversityId,
            CreatedByUserId = actor.UserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        reference.Subjects.Add(new SubjectReference { TrackId = subjectId, LinkedAt = DateTime.UtcNow });

        _db.References.Add(reference);
        await _db.SaveChangesAsync(ct);

        return Result<ReferenceResponse>.Success(await DescribeReferenceAsync(reference.Id, subjectId, ct));
    }

    /// <summary>
    /// Links an existing reference to another subject — how one book is "stored once and
    /// linked to both" universities. Across universities this is the Platform admin's
    /// act (the reference then belongs to no single university); within one university,
    /// its own admin may do it.
    /// </summary>
    public async Task<Result<ReferenceResponse>> LinkReferenceAsync(
        int subjectId, int referenceId, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await IsUniversitySubjectAsync(subjectId, ct) || !await _access.CanManageTrackAsync(scope, subjectId, ct))
            return NotFound<ReferenceResponse>("المادة غير موجودة");

        if (await IsArchivedUniversityAsync(await UniversityOfSubjectAsync(subjectId, ct), ct))
            return Closed<ReferenceResponse>();

        var reference = await _db.References.Include(r => r.Subjects).ThenInclude(s => s.Track)
            .FirstOrDefaultAsync(r => r.Id == referenceId, ct);

        if (reference is null || !await _access.CanManageReferenceAsync(scope, referenceId, ct))
            return NotFound<ReferenceResponse>("المرجع غير موجود");

        if (reference.Subjects.Any(s => s.TrackId == subjectId))
            return Result<ReferenceResponse>.Success(await DescribeReferenceAsync(referenceId, subjectId, ct));

        if (await FindDuplicateAsync(subjectId, reference.SourceType, reference.Title, reference.AcademicYear,
                reference.InstructorName, exceptId: referenceId, ct) is int duplicate)
            return Result<ReferenceResponse>.Failure($"المادة فيها مرجع بنفس البيانات بالفعل (رقم {duplicate})", ResultCodes.Conflict);

        var subject = await _db.Tracks.AsNoTracking().FirstAsync(t => t.Id == subjectId, ct);

        var universities = reference.Subjects
            .Select(s => s.Track.UniversityId)
            .Append(subject.UniversityId)
            .Distinct()
            .Count();

        reference.Subjects.Add(new SubjectReference { TrackId = subjectId, ReferenceId = referenceId, LinkedAt = DateTime.UtcNow });

        // Shared across universities: no single university's admin may edit it any more.
        if (universities > 1)
            reference.OwnerUniversityId = null;

        reference.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Result<ReferenceResponse>.Success(await DescribeReferenceAsync(referenceId, subjectId, ct));
    }

    public async Task<Result> UnlinkReferenceAsync(int subjectId, int referenceId, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageTrackAsync(scope, subjectId, ct))
            return Result.Failure("المادة غير موجودة", ResultCodes.NotFound);

        var link = await _db.SubjectReferences.FirstOrDefaultAsync(s => s.TrackId == subjectId && s.ReferenceId == referenceId, ct);
        if (link is null)
            return Result.Failure("المرجع مش مربوط بالمادة دي", ResultCodes.NotFound);

        if (await _db.Lessons.AnyAsync(l => l.ReferenceId == referenceId && l.Level.TrackId == subjectId, ct))
            return Result.Failure("المادة فيها دروس من المرجع ده. أرشف المرجع بدل ما تفصله.", ResultCodes.Conflict, ResultCodes.InUse);

        _db.SubjectReferences.Remove(link);
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result<ReferenceResponse>> UpdateReferenceAsync(
        int id, SaveReferenceRequest request, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageReferenceAsync(scope, id, ct))
            return NotFound<ReferenceResponse>("المرجع غير موجود");

        var validated = ValidateReference(request);
        if (!validated.IsSuccess)
            return Result<ReferenceResponse>.Failure(validated.Error!);

        var (sourceType, title, year, instructor, role) = validated.Value;

        var reference = await _db.References.Include(r => r.Subjects).FirstAsync(r => r.Id == id, ct);

        foreach (var link in reference.Subjects)
            if (await FindDuplicateAsync(link.TrackId, sourceType, title, year, instructor, exceptId: id, ct) is int duplicate)
                return Result<ReferenceResponse>.Failure($"فيه مرجع بنفس البيانات في نفس المادة (رقم {duplicate})", ResultCodes.Conflict);

        reference.SourceType = sourceType;
        reference.Title = title;
        reference.AcademicYear = year;
        reference.InstructorName = instructor;
        reference.InstructorRole = role;
        reference.UpdatedAt = DateTime.UtcNow;

        // Its lessons carry the source type too (ChapterSource); keep them in step.
        await _db.Lessons.Where(l => l.ReferenceId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ChapterSource, sourceType), ct);

        await _db.SaveChangesAsync(ct);

        return Result<ReferenceResponse>.Success(await DescribeReferenceAsync(id, reference.Subjects.FirstOrDefault()?.TrackId, ct));
    }

    public async Task<Result<ReferenceResponse>> SetReferenceStatusAsync(int id, string status, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageReferenceAsync(scope, id, ct))
            return NotFound<ReferenceResponse>("المرجع غير موجود");

        var normalized = NormalizeContentStatus(status);
        if (normalized is null)
            return Result<ReferenceResponse>.Failure("الحالة لازم تكون Draft أو Published أو Archived");

        var reference = await _db.References.Include(r => r.Subjects).FirstAsync(r => r.Id == id, ct);

        if (normalized == ContentStatuses.Draft && reference.Status != ContentStatuses.Draft && await HasLearnersAsync(id, ct))
            return Result<ReferenceResponse>.Failure("فيه طلاب بيدرسوا من المرجع ده، فمينفعش يرجع مسودة. أرشفه بدل كده.", ResultCodes.Conflict, ResultCodes.HasLearners);

        reference.Status = normalized;
        reference.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Result<ReferenceResponse>.Success(await DescribeReferenceAsync(id, reference.Subjects.FirstOrDefault()?.TrackId, ct));
    }

    /// <summary>"Cannot be deleted if students started it, archive only."</summary>
    public async Task<Result> DeleteReferenceAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageReferenceAsync(scope, id, ct))
            return Result.Failure("المرجع غير موجود", ResultCodes.NotFound);

        if (await HasLearnersAsync(id, ct))
            return Result.Failure("فيه طلاب بدأوا المرجع ده، فمينفعش يتمسح. أرشفه بدل كده.", ResultCodes.Conflict, ResultCodes.HasLearners);

        if (await _db.Lessons.AnyAsync(l => l.ReferenceId == id, ct))
            return Result.Failure("المرجع فيه دروس. امسح الدروس الأول أو أرشف المرجع.", ResultCodes.Conflict, ResultCodes.InUse);

        await _db.SubjectReferences.Where(s => s.ReferenceId == id).ExecuteDeleteAsync(ct);
        _db.References.Remove(await _db.References.FirstAsync(r => r.Id == id, ct));
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ================================================================ helpers

    private Task<bool> IsUniversitySubjectAsync(int trackId, CancellationToken ct) =>
        _db.Tracks.AnyAsync(t => t.Id == trackId && t.UniversityId != null, ct);

    private async Task<bool> HasLearnersAsync(int referenceId, CancellationToken ct) =>
        await _db.LearnerEnrollments.AnyAsync(e => e.ReferenceId == referenceId, ct)
        || await _db.LearningProgresses.AnyAsync(p => p.Lesson.ReferenceId == referenceId, ct)
        || await _db.ChapterCompletions.AnyAsync(c => c.ReferenceId == referenceId, ct);

    private async Task<int?> FindDuplicateAsync(
        int subjectId, string sourceType, string title, short? year, string? instructor, int? exceptId, CancellationToken ct) =>
        await _db.SubjectReferences.AsNoTracking()
            .Where(s => s.TrackId == subjectId
                     && s.ReferenceId != exceptId
                     && s.Reference.SourceType == sourceType
                     && s.Reference.Title == title
                     && s.Reference.AcademicYear == year
                     && s.Reference.InstructorName == instructor)
            .Select(s => (int?)s.ReferenceId)
            .FirstOrDefaultAsync(ct);

    private static Result<(string SourceType, string Title, short? Year, string? Instructor, string? Role)> ValidateReference(
        SaveReferenceRequest request)
    {
        var sourceType = ReferenceSourceTypes.Normalize(request.SourceType);
        if (sourceType is null)
            return Result<(string, string, short?, string?, string?)>.Failure("نوع المرجع لازم يكون book أو slides أو section");

        if (RequireName(request.Title, 300) is { } titleError)
            return Result<(string, string, short?, string?, string?)>.Failure(titleError);

        if (request.AcademicYear is short year && (year < 2000 || year > 2100))
            return Result<(string, string, short?, string?, string?)>.Failure("السنة الأكاديمية لازم تكون بين 2000 و 2100");

        var instructor = Clean(request.InstructorName);
        if (instructor is { Length: > 150 })
            return Result<(string, string, short?, string?, string?)>.Failure("اسم المحاضر لا يتجاوز 150 حرف");

        string? role = null;

        if (!string.IsNullOrWhiteSpace(request.InstructorRole))
        {
            role = InstructorRoles.Normalize(request.InstructorRole);
            if (role is null)
                return Result<(string, string, short?, string?, string?)>.Failure("دور المحاضر لازم يكون Doctor أو TA");
        }

        return Result<(string, string, short?, string?, string?)>.Success(
            (sourceType, request.Title.Trim(), request.AcademicYear, instructor, role));
    }

    private async Task<Result<UniversityResponse>> DescribeUniversityAsync(int id, CancellationToken ct)
    {
        var row = await _db.Universities.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => new UniversityResponse(u.Id, u.Code, u.Name, u.NameEn, u.Status, u.SortOrder,
                u.Faculties.Count, _db.Tracks.Count(t => t.UniversityId == u.Id)))
            .FirstAsync(ct);

        return Result<UniversityResponse>.Success(row);
    }

    private Task<SubjectResponse> DescribeSubjectAsync(int id, CancellationToken ct) =>
        DescribeSubjects(_db.Tracks.Where(t => t.Id == id)).FirstAsync(ct);

    /// <summary>
    /// Subjects as the admin list shows them, as one projection: the three counts and the
    /// visibility flag are subqueries of the same statement, so a list of fifty subjects
    /// is still one round trip. The single-subject reads use it too, so both answers are
    /// computed by the same SQL and cannot drift apart.
    /// </summary>
    private IQueryable<SubjectResponse> DescribeSubjects(IQueryable<Track> subjects)
    {
        var openToNewLearners = _db.Tracks.OpenToNewLearners().Select(t => t.Id);

        return subjects.AsNoTracking().Select(t => new SubjectResponse(
            t.Id, t.Code, t.Title, t.Description,
            t.UniversityId!.Value, t.StudyYearId!.Value, t.DepartmentId,
            t.Status,
            openToNewLearners.Contains(t.Id),
            _db.Levels.Count(l => l.TrackId == t.Id),
            _db.SubjectReferences.Count(s => s.TrackId == t.Id),
            _db.LearnerEnrollments.Count(e => e.TrackId == t.Id)));
    }

    private async Task<ReferenceResponse> DescribeReferenceAsync(int id, int? subjectId, CancellationToken ct)
    {
        var reference = await _db.References.AsNoTracking()
            .Include(r => r.Subjects).ThenInclude(s => s.Track)
            .FirstAsync(r => r.Id == id, ct);

        var lessons = _db.Lessons.Where(l => l.ReferenceId == id && (subjectId == null || l.Level.TrackId == subjectId));

        return new ReferenceResponse(
            reference.Id, reference.SourceType, reference.Title, reference.AcademicYear,
            reference.InstructorName, reference.InstructorRole, reference.Status,
            await lessons.CountAsync(ct),
            await lessons.CountAsync(l => l.IsPublished, ct),
            reference.Subjects.Select(s => s.Track.UniversityId).Distinct().Count() > 1,
            reference.OwnerUniversityId);
    }

    private static StudyYearResponse ToYear(StudyYear year, int departments, int subjects) =>
        new(year.Id, year.FacultyId, year.Kind, year.Name ?? year.Kind, year.HasDepartments, year.Status, year.SortOrder,
            departments, subjects);

    private static string? RequireName(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? "الاسم مطلوب"
        : value.Trim().Length > max ? $"الاسم لا يتجاوز {max} حرف"
        : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeStructureStatus(string? status) =>
        StructureStatuses.All.FirstOrDefault(s => string.Equals(s, status?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string? NormalizeContentStatus(string? status) =>
        ContentStatuses.All.FirstOrDefault(s => string.Equals(s, status?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static Result<T> NotFound<T>(string message) => Result<T>.Failure(message, ResultCodes.NotFound);

    /// <summary>
    /// Archived is "retired: hidden like Suspended, and closed to new content". Nothing new
    /// is created under it — unarchive it (Active or Suspended) first. Suspended stays
    /// open: content is prepared while it is hidden.
    /// </summary>
    private Task<bool> IsArchivedUniversityAsync(int? universityId, CancellationToken ct) =>
        universityId is int id
            ? _db.Universities.AnyAsync(u => u.Id == id && u.Status == UniversityStatuses.Archived, ct)
            : Task.FromResult(false);

    private Task<int?> UniversityOfSubjectAsync(int subjectId, CancellationToken ct) =>
        _db.Tracks.Where(t => t.Id == subjectId).Select(t => t.UniversityId).FirstOrDefaultAsync(ct);

    private static Result<T> Closed<T>() =>
        Result<T>.Failure("الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول", ResultCodes.Conflict);

    private static Result<T> Forbidden<T>() => Result<T>.Failure("ليس لديك صلاحية", ResultCodes.Forbidden);
}
