using Microsoft.EntityFrameworkCore;
using Shared.Common.Abstractions;
using Shared.Users;
using UsersDA.Context;
using UsersDA.Entities;

namespace UsersBL.Services;

/// <summary>
/// University admins: who they are and which university each manages. One university
/// per admin — "their own university only" in the approved permissions — and a
/// Platform admin is never demoted into one by accident.
///
/// A role change takes effect at the admin's next sign-in: the role travels in the
/// access token, and a token already issued keeps the role it was issued with until it
/// expires (15 minutes by default).
/// </summary>
public sealed class AdminDirectoryService : IAdminDirectory
{
    private readonly UsersDbContext _db;
    private readonly IDateTimeProvider _clock;

    public AdminDirectoryService(UsersDbContext db, IDateTimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<IReadOnlyList<int>> GetManagedUniversityIdsAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        await _db.UniversityAdminAssignments.AsNoTracking()
            .Where(a => a.UserId == userId && a.User.Role == AppRoles.UniversityAdmin && a.User.IsActive)
            .Select(a => a.UniversityId)
            .ToListAsync(cancellationToken);

    public Task<bool> IsActivePlatformAdminAsync(Guid userId, CancellationToken cancellationToken = default) =>
        _db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.Role == AppRoles.Admin && u.IsActive, cancellationToken);

    public async Task<AdminGrantResult> GrantUniversityAdminAsync(
        string email, int universityId, Guid grantedBy, CancellationToken cancellationToken = default)
    {
        var normalized = email?.Trim();

        if (string.IsNullOrWhiteSpace(normalized))
            return new AdminGrantResult(false, null, "الإيميل مطلوب");

        var user = await _db.Users
            .Include(u => u.UniversityAdminAssignments)
            .FirstOrDefaultAsync(u => u.Email == normalized, cancellationToken);

        if (user is null)
            return new AdminGrantResult(false, null, "مفيش حساب بالإيميل ده. الشخص لازم يسجّل الأول.");

        if (user.Role == AppRoles.Admin)
            return new AdminGrantResult(false, null, "الحساب ده أدمن المنصة بالفعل وعنده كل الصلاحيات.");

        // Only a staff (Parent) account, or one that already is a University admin. A learner
        // account is refused: one mistyped email must not hand a child's account admin
        // rights, nor end a student's learning account — and revoking returns the account
        // to Parent, which is right only for an account that was one.
        if (user.Role != AppRoles.Parent && user.Role != AppRoles.UniversityAdmin)
            return new AdminGrantResult(false, null,
                "الحساب ده حساب متعلم. أدمن الجامعة لازم يكون حساب منفصل لولي أمر أو موظف، مش حساب طالب.");

        if (!user.IsActive)
            return new AdminGrantResult(false, null, "الحساب ده موقوف.");

        if (user.UniversityAdminAssignments.Any(a => a.UniversityId != universityId))
            return new AdminGrantResult(false, null, "الحساب ده أدمن لجامعة تانية بالفعل. كل أدمن لجامعة واحدة.");

        var existing = user.UniversityAdminAssignments.FirstOrDefault(a => a.UniversityId == universityId);

        if (existing is null)
        {
            existing = new UniversityAdminAssignment
            {
                UserId = user.Id,
                UniversityId = universityId,
                AssignedAt = _clock.UtcNow,
                AssignedByUserId = grantedBy
            };

            user.UniversityAdminAssignments.Add(existing);
        }

        user.Role = AppRoles.UniversityAdmin;

        await _db.SaveChangesAsync(cancellationToken);

        return new AdminGrantResult(true,
            new UniversityAdminSummary(user.Id, user.FullName, user.Email, existing.AssignedAt), null);
    }

    public async Task<bool> RevokeUniversityAdminAsync(
        Guid userId, int universityId, CancellationToken cancellationToken = default)
    {
        var user = await _db.Users
            .Include(u => u.UniversityAdminAssignments)
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        var assignment = user?.UniversityAdminAssignments.FirstOrDefault(a => a.UniversityId == universityId);

        if (user is null || assignment is null)
            return false;

        user.UniversityAdminAssignments.Remove(assignment);

        // An adult staff account without a university is a Parent account again — the
        // one non-learner, non-admin role there is.
        if (user.UniversityAdminAssignments.Count == 0 && user.Role == AppRoles.UniversityAdmin)
            user.Role = AppRoles.Parent;

        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<UniversityAdminSummary>> GetUniversityAdminsAsync(
        int universityId, CancellationToken cancellationToken = default) =>
        await _db.UniversityAdminAssignments.AsNoTracking()
            .Where(a => a.UniversityId == universityId)
            .OrderBy(a => a.AssignedAt)
            .Select(a => new UniversityAdminSummary(a.UserId, a.User.FullName, a.User.Email, a.AssignedAt))
            .ToListAsync(cancellationToken);
}
