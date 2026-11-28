using Shared.Content;

namespace Shared.Users;

/// <summary>
/// A learner's account type — Child or University Student — chosen once at first
/// login and fixed afterwards (only Support or a Platform admin changes it).
///
/// In Shared because the Content module decides what to offer from it (the kids ladder
/// or the university chooser) and must not reference the Users module. Implemented in
/// UsersBL. The values are <see cref="LearnerTypeNames"/>: an account type IS the
/// learner type the account is fixed to.
/// </summary>
public interface ILearnerAccount
{
    /// <summary>Child | UniversityStudent, or null when not chosen yet (or not a learner account).</summary>
    Task<string?> GetAccountTypeAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the account is a learner's at all (role Child). A Parent or admin account
    /// has no account type and never will — telling it to "choose one first" would be a
    /// dead end.
    /// </summary>
    Task<bool> IsLearnerAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the account type if it has not been chosen yet. Returns the type the account
    /// ends up with — the requested one, or the one it already had — so the caller can
    /// tell "chosen now" from "was already something else". Never changes an existing
    /// choice: that is an admin action, not a learner's.
    /// </summary>
    Task<AccountTypeChoice> ChooseAsync(Guid userId, string accountType, CancellationToken cancellationToken = default);
}

/// <param name="AccountType">What the account is now.</param>
/// <param name="Outcome">Chosen | AlreadyThis | AlreadyOther | NotALearner | AgeNotAllowed | Invalid | NotFound.</param>
/// <param name="Message">Why it was refused, in Arabic, when it was.</param>
public sealed record AccountTypeChoice(string? AccountType, string Outcome, string? Message = null)
{
    public bool Succeeded => Outcome is AccountTypeOutcomes.Chosen or AccountTypeOutcomes.AlreadyThis;
}

public static class AccountTypeOutcomes
{
    public const string Chosen = "Chosen";
    public const string AlreadyThis = "AlreadyThis";
    public const string AlreadyOther = "AlreadyOther";
    public const string NotALearner = "NotALearner";
    public const string AgeNotAllowed = "AgeNotAllowed";
    public const string Invalid = "Invalid";
    public const string NotFound = "NotFound";
}

/// <summary>The roles in the token's role claim. Mirrors CK_Users_Role.</summary>
public static class AppRoles
{
    /// <summary>A learner — a child or a university student; the account type says which.</summary>
    public const string Child = "Child";

    public const string Parent = "Parent";

    /// <summary>The Platform admin: every permission, every university.</summary>
    public const string Admin = "Admin";

    /// <summary>A University admin: their own university only.</summary>
    public const string UniversityAdmin = "UniversityAdmin";

    /// <summary>For <c>[Authorize(Roles = …)]</c> on endpoints both kinds of admin may call (scope checked inside).</summary>
    public const string AnyAdmin = Admin + "," + UniversityAdmin;
}
