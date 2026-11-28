using Shared.Common.Results;
using UsersBL.DTOs;

namespace UsersBL.Interfaces;

/// <summary>The Platform admin's read-only views of accounts: the list, and a learner's account-type history.</summary>
public interface IAdminUserService
{
    /// <summary>Accounts filtered by type, role, text and state, newest first, one page at a time.</summary>
    Task<Result<AdminUserPage>> ListAsync(AdminUserQuery query, CancellationToken ct = default);

    /// <summary>Every change of the account's type, newest first. NotFound when there is no such account.</summary>
    Task<Result<List<AccountTypeChangeResponse>>> GetAccountTypeHistoryAsync(Guid userId, CancellationToken ct = default);
}
