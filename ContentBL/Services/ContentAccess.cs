using System.Security.Claims;
using ContentDA.Context;
using Microsoft.EntityFrameworkCore;
using Shared.Users;

namespace ContentBL.Services;

/// <summary>
/// Who is asking, as far as content permissions go. Built by the controller from the
/// token — never from a request body.
/// </summary>
/// <param name="UserId">The caller.</param>
/// <param name="IsPlatformAdmin">Role Admin: every permission, every university.</param>
/// <param name="IsUniversityAdmin">Role UniversityAdmin: their own university only.</param>
public sealed record ContentActor(Guid UserId, bool IsPlatformAdmin, bool IsUniversityAdmin)
{
    public bool IsAdmin => IsPlatformAdmin || IsUniversityAdmin;

    public static ContentActor From(ClaimsPrincipal user, Guid userId) =>
        new(userId, user.IsInRole(AppRoles.Admin), user.IsInRole(AppRoles.UniversityAdmin));

    /// <summary>A learner, for code paths that only ever act as one.</summary>
    public static ContentActor Learner(Guid userId) => new(userId, false, false);
}

/// <summary>
/// The universities an admin may manage, resolved once per request.
/// </summary>
public sealed record AdminScope(bool IsPlatformAdmin, IReadOnlySet<int> UniversityIds)
{
    public static AdminScope None { get; } = new(false, new HashSet<int>());

    public bool IsAdmin => IsPlatformAdmin || UniversityIds.Count > 0;

    /// <summary>
    /// A university's content: its own admin, or the Platform admin. Content that
    /// belongs to NO university — the kids track and the original courses — is the
    /// Platform admin's alone: the approved permissions keep the child track out of
    /// every University admin's hands.
    /// </summary>
    public bool Covers(int? universityId) =>
        IsPlatformAdmin || (universityId is int id && UniversityIds.Contains(id));
}

/// <summary>
/// The one place content permissions are decided.
///
/// The approved rule: the Platform admin has every University admin permission and
/// can enter any university; a University admin "cannot see or edit anything outside
/// their university, even if they know the link". So every admin read or write that
/// names an id goes through one of these checks, and a refusal is reported exactly
/// like a missing row (404) — confirming that an id exists in someone else's
/// university would itself be seeing outside one's own.
///
/// Secure by default: endpoints that predate this class kept
/// <c>[Authorize(Roles = "Admin")]</c>, i.e. Platform admin only, until each was
/// deliberately opened to University admins with a check from here.
/// </summary>
public sealed class ContentAccess
{
    private readonly ContentDbContext _db;
    private readonly IAdminDirectory _admins;

    public ContentAccess(ContentDbContext db, IAdminDirectory admins)
    {
        _db = db;
        _admins = admins;
    }

    /// <summary>
    /// Whether an admin who set something up earlier may still act on this university's
    /// content now — read from the current roles, not from a token. Content of no
    /// university is the Platform admin's alone, as everywhere else.
    /// </summary>
    public async Task<bool> StillAdministersAsync(Guid userId, int? universityId, CancellationToken ct)
    {
        if (await _admins.IsActivePlatformAdminAsync(userId, ct))
            return true;

        return universityId is int id && (await _admins.GetManagedUniversityIdsAsync(userId, ct)).Contains(id);
    }

    public async Task<AdminScope> ScopeAsync(ContentActor actor, CancellationToken ct)
    {
        if (actor.IsPlatformAdmin)
            return new AdminScope(true, new HashSet<int>());

        if (!actor.IsUniversityAdmin)
            return AdminScope.None;

        var ids = await _admins.GetManagedUniversityIdsAsync(actor.UserId, ct);
        return new AdminScope(false, ids.ToHashSet());
    }

    public async Task<bool> CanManageTrackAsync(AdminScope scope, int trackId, CancellationToken ct)
    {
        if (!scope.IsAdmin)
            return false;

        var track = await _db.Tracks.AsNoTracking()
            .Where(t => t.Id == trackId)
            .Select(t => new { t.UniversityId })
            .FirstOrDefaultAsync(ct);

        return track is not null && scope.Covers(track.UniversityId);
    }

    public async Task<bool> CanManageLevelAsync(AdminScope scope, int levelId, CancellationToken ct)
    {
        if (!scope.IsAdmin)
            return false;

        var level = await _db.Levels.AsNoTracking()
            .Where(l => l.Id == levelId)
            .Select(l => new { UniversityId = l.Track == null ? null : l.Track.UniversityId })
            .FirstOrDefaultAsync(ct);

        return level is not null && scope.Covers(level.UniversityId);
    }

    public async Task<bool> CanManageLessonAsync(AdminScope scope, int lessonId, CancellationToken ct)
    {
        if (!scope.IsAdmin)
            return false;

        var lesson = await _db.Lessons.AsNoTracking()
            .Where(l => l.Id == lessonId)
            .Select(l => new { UniversityId = l.Level.Track == null ? null : l.Level.Track.UniversityId })
            .FirstOrDefaultAsync(ct);

        return lesson is not null && scope.Covers(lesson.UniversityId);
    }

    public async Task<bool> CanManageLessonContentAsync(AdminScope scope, int contentId, CancellationToken ct)
    {
        if (!scope.IsAdmin)
            return false;

        var content = await _db.LessonContents.AsNoTracking()
            .Where(c => c.Id == contentId)
            .Select(c => new { UniversityId = c.Lesson.Level.Track == null ? null : c.Lesson.Level.Track.UniversityId })
            .FirstOrDefaultAsync(ct);

        return content is not null && scope.Covers(content.UniversityId);
    }

    /// <summary>
    /// A reference: the Platform admin always; a University admin only when they own it
    /// AND every subject it is linked to is in their university. A reference shared with
    /// another university is therefore the Platform admin's — one university's admin
    /// editing it would be editing the other's content.
    /// </summary>
    public async Task<bool> CanManageReferenceAsync(AdminScope scope, int referenceId, CancellationToken ct)
    {
        if (scope.IsPlatformAdmin)
            return await _db.References.AnyAsync(r => r.Id == referenceId, ct);

        if (!scope.IsAdmin)
            return false;

        var reference = await _db.References.AsNoTracking()
            .Where(r => r.Id == referenceId)
            .Select(r => new
            {
                r.OwnerUniversityId,
                Universities = r.Subjects.Select(s => s.Track.UniversityId).Distinct().ToList()
            })
            .FirstOrDefaultAsync(ct);

        return reference is not null
            && scope.Covers(reference.OwnerUniversityId)
            && reference.Universities.All(scope.Covers);
    }

    // The row must exist: for the Platform admin Covers(null) is true, so "no such row"
    // would otherwise read as in scope and fail later with a 500 instead of a 404.
    public async Task<bool> CanManageFacultyAsync(AdminScope scope, int facultyId, CancellationToken ct)
    {
        if (!scope.IsAdmin)
            return false;

        var universityId = await _db.Faculties.AsNoTracking()
            .Where(f => f.Id == facultyId).Select(f => (int?)f.UniversityId).FirstOrDefaultAsync(ct);

        return universityId is not null && scope.Covers(universityId);
    }

    public async Task<bool> CanManageStudyYearAsync(AdminScope scope, int studyYearId, CancellationToken ct)
    {
        if (!scope.IsAdmin)
            return false;

        var universityId = await _db.StudyYears.AsNoTracking()
            .Where(y => y.Id == studyYearId).Select(y => (int?)y.Faculty.UniversityId).FirstOrDefaultAsync(ct);

        return universityId is not null && scope.Covers(universityId);
    }

    public async Task<bool> CanManageDepartmentAsync(AdminScope scope, int departmentId, CancellationToken ct)
    {
        if (!scope.IsAdmin)
            return false;

        var universityId = await _db.Departments.AsNoTracking()
            .Where(d => d.Id == departmentId).Select(d => (int?)d.StudyYear.Faculty.UniversityId).FirstOrDefaultAsync(ct);

        return universityId is not null && scope.Covers(universityId);
    }
}
