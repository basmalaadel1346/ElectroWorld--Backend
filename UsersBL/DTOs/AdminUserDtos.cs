namespace UsersBL.DTOs;

/// <summary>
/// GET /api/admin/users — the query string. Every filter is optional and they combine
/// (AND). A class with setters, not a record, so <c>[FromQuery]</c> binds it.
/// </summary>
public sealed class AdminUserQuery
{
    /// <summary>Child | UniversityStudent | none (no type: learners who have not chosen, and every Parent or admin). Any letter case.</summary>
    public string? AccountType { get; set; }

    /// <summary>Parent | Child | Admin | UniversityAdmin. Any letter case. <c>Child</c> = learners of either type.</summary>
    public string? Role { get; set; }

    /// <summary>Part of the full name or the email, case-insensitive. Up to 100 characters.</summary>
    public string? Search { get; set; }

    public bool? IsActive { get; set; }

    /// <summary>From 1. Below 1 is read as 1.</summary>
    public int Page { get; set; } = 1;

    /// <summary>1–100, default 20. Outside that range it is clamped.</summary>
    public int PageSize { get; set; } = 20;
}

/// <summary>One account in the Platform admin's list.</summary>
/// <param name="AccountType">Child | UniversityStudent, or null when none.</param>
/// <param name="AccountTypeChosenAt">When the type was last set, by the learner or an admin.</param>
public sealed record AdminUserSummary(
    Guid Id,
    string? Email,
    string FullName,
    string Role,
    string? AccountType,
    DateTime? AccountTypeChosenAt,
    int? Age,
    bool IsActive,
    DateTime CreatedAt);

/// <summary>A page of accounts, newest first, and how many match in all.</summary>
public sealed record AdminUserPage(
    List<AdminUserSummary> Items,
    int Page,
    int PageSize,
    int TotalCount);

/// <summary>One row of a learner's account-type history (Users.AccountTypeChanges).</summary>
/// <param name="PreviousType">Null for a first choice (and for an override recorded before migration 013, whose previous type was never stored).</param>
/// <param name="Source">SelfChoice | AdminOverride.</param>
/// <param name="Reason">The admin's reason; null for a self choice.</param>
/// <param name="ChangedByUserId">The learner for a self choice, the admin for an override.</param>
/// <param name="ChangedByName">That account's name, or null when it no longer exists.</param>
public sealed record AccountTypeChangeResponse(
    long Id,
    string? PreviousType,
    string NewType,
    string Source,
    string? Reason,
    Guid ChangedByUserId,
    string? ChangedByName,
    DateTime ChangedAt);
