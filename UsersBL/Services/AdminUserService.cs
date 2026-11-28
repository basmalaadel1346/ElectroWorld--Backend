using Microsoft.EntityFrameworkCore;
using Shared.Common.Results;
using UsersBL.DTOs;
using UsersBL.Interfaces;
using UsersDA.Context;

namespace UsersBL.Services;

/// <summary>
/// What Support needs to find a learner and see how their account type got where it is.
/// Read-only: changing a type goes through <see cref="UserService.AdminSetAccountTypeAsync"/>.
/// Never returns a password hash, a provider id or a token — only what the list shows.
/// </summary>
public sealed class AdminUserService : IAdminUserService
{
    private readonly UsersDbContext _db;

    public AdminUserService(UsersDbContext db) => _db = db;

    public async Task<Result<AdminUserPage>> ListAsync(AdminUserQuery query, CancellationToken ct = default)
    {
        var parsed = AdminUserFilter.From(query);

        if (!parsed.IsSuccess)
            return Result<AdminUserPage>.Failure(parsed.Error!);

        var filter = parsed.Value!;
        var users = _db.Users.AsNoTracking();

        if (filter.WithoutAccountType)
            users = users.Where(u => u.AccountType == null);
        else if (filter.AccountType is { } accountType)
            users = users.Where(u => u.AccountType == accountType);

        if (filter.Role is { } role)
            users = users.Where(u => u.Role == role);

        if (filter.IsActive is bool isActive)
            users = users.Where(u => u.IsActive == isActive);

        // EF translates Contains so that a "%" or "_" the admin types is matched literally,
        // not as a wildcard. Case follows the column collation (case-insensitive by default).
        if (filter.Search is { } search)
            users = users.Where(u => u.FullName.Contains(search) || (u.Email != null && u.Email.Contains(search)));

        var total = await users.CountAsync(ct);

        var items = await users
            .OrderByDescending(u => u.CreatedAt)
            .ThenByDescending(u => u.Id)   // a stable order across pages when two share a timestamp
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .Select(u => new AdminUserSummary(
                u.Id, u.Email, u.FullName, u.Role, u.AccountType, u.AccountTypeChosenAt, u.Age, u.IsActive, u.CreatedAt))
            .ToListAsync(ct);

        return Result<AdminUserPage>.Success(new AdminUserPage(items, filter.Page, filter.PageSize, total));
    }

    public async Task<Result<List<AccountTypeChangeResponse>>> GetAccountTypeHistoryAsync(
        Guid userId, CancellationToken ct = default)
    {
        if (!await _db.Users.AnyAsync(u => u.Id == userId, ct))
            return Result<List<AccountTypeChangeResponse>>.Failure("المستخدم غير موجود", ResultCodes.NotFound);

        // A left join for the name: ChangedByUserId has no foreign key on purpose, so the
        // account that made a change may be gone while the record of it stays.
        var rows = await (
                from change in _db.AccountTypeChanges.AsNoTracking()
                where change.UserId == userId
                join changer in _db.Users on change.ChangedByUserId equals changer.Id into changers
                from changer in changers.DefaultIfEmpty()
                orderby change.ChangedAt descending, change.Id descending
                select new AccountTypeChangeResponse(
                    change.Id, change.PreviousType, change.NewType, change.Source, change.Reason,
                    change.ChangedByUserId, changer == null ? null : changer.FullName, change.ChangedAt))
            .ToListAsync(ct);

        return Result<List<AccountTypeChangeResponse>>.Success(rows);
    }
}
