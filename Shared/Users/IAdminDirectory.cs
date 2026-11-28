namespace Shared.Users;

/// <summary>
/// Who administers which university. The assignments live with the user accounts (the
/// Users module owns roles); the universities live in Content. This contract is the
/// seam, so Content can ask "which universities may this admin touch" and a Platform
/// admin can appoint one, without either module referencing the other.
/// </summary>
public interface IAdminDirectory
{
    /// <summary>The universities this user administers. Empty for anyone who is not a University admin.</summary>
    Task<IReadOnlyList<int>> GetManagedUniversityIdsAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether this account is an active Platform admin right now. For work that runs later
    /// on someone's authority (a Drive folder's automatic sync): the token that granted it
    /// is long gone, so the role is read again.
    /// </summary>
    Task<bool> IsActivePlatformAdminAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes the account with this email the University admin of a university. Fails —
    /// never silently — when there is no such account, when it is a Platform admin
    /// already, or when it administers another university (one each).
    /// </summary>
    Task<AdminGrantResult> GrantUniversityAdminAsync(
        string email, int universityId, Guid grantedBy, CancellationToken cancellationToken = default);

    /// <summary>Removes the assignment; the account becomes a Parent account again. False when there was none.</summary>
    Task<bool> RevokeUniversityAdminAsync(Guid userId, int universityId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UniversityAdminSummary>> GetUniversityAdminsAsync(int universityId, CancellationToken cancellationToken = default);
}

public sealed record AdminGrantResult(bool Succeeded, UniversityAdminSummary? Admin, string? Error);

/// <param name="UserId">The admin's account.</param>
/// <param name="FullName">For the Platform admin's list.</param>
/// <param name="Email">For the Platform admin's list.</param>
/// <param name="AssignedAt">When they were appointed.</param>
public sealed record UniversityAdminSummary(Guid UserId, string FullName, string? Email, DateTime AssignedAt);
