using Shared.Common.Results;
using Shared.Content;
using Shared.Users;
using UsersBL.DTOs;

namespace UsersBL.Services;

/// <summary>
/// The Platform admin's user-list query, checked and normalised. Pure, so every rule
/// is tested without a database.
///
/// A value that is not a value (an unknown role or account type) is a 400 rather than
/// an empty page: an admin who typed "student" should be told, not shown "nobody".
/// Paging out of range is clamped instead, the way the other paged endpoints do.
/// </summary>
/// <param name="AccountType">Child | UniversityStudent, or null for no filter (see <paramref name="WithoutAccountType"/>).</param>
/// <param name="WithoutAccountType">True for <c>accountType=none</c>: only accounts with no type.</param>
public sealed record AdminUserFilter(
    string? AccountType,
    bool WithoutAccountType,
    string? Role,
    string? Search,
    bool? IsActive,
    int Page,
    int PageSize)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 100;

    /// <summary>The <c>accountType</c> value that asks for accounts without one.</summary>
    public const string NoAccountType = "none";

    /// <summary>Mirrors CK_Users_Role.</summary>
    public static readonly IReadOnlyList<string> Roles =
        [AppRoles.Parent, AppRoles.Child, AppRoles.Admin, AppRoles.UniversityAdmin];

    public static Result<AdminUserFilter> From(AdminUserQuery? query)
    {
        query ??= new AdminUserQuery();

        string? accountType = null;
        var withoutAccountType = false;

        if (!string.IsNullOrWhiteSpace(query.AccountType))
        {
            if (string.Equals(query.AccountType.Trim(), NoAccountType, StringComparison.OrdinalIgnoreCase))
                withoutAccountType = true;
            else if ((accountType = LearnerTypeNames.Normalize(query.AccountType)) is null)
                return Result<AdminUserFilter>.Failure(
                    $"نوع الحساب غير صالح ({string.Join(" | ", LearnerTypeNames.All)} | {NoAccountType})");
        }

        string? role = null;

        if (!string.IsNullOrWhiteSpace(query.Role))
        {
            role = Roles.FirstOrDefault(r => string.Equals(r, query.Role.Trim(), StringComparison.OrdinalIgnoreCase));

            if (role is null)
                return Result<AdminUserFilter>.Failure($"الدور غير صالح ({string.Join(" | ", Roles)})");
        }

        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();

        if (search is { Length: > MaxSearchLength })
            return Result<AdminUserFilter>.Failure($"كلمة البحث لازم متزيدش عن {MaxSearchLength} حرف");

        return Result<AdminUserFilter>.Success(new AdminUserFilter(
            accountType,
            withoutAccountType,
            role,
            search,
            query.IsActive,
            Page: Math.Max(1, query.Page),
            PageSize: Math.Clamp(query.PageSize, 1, MaxPageSize)));
    }
}
