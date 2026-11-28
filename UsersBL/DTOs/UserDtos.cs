namespace UsersBL.DTOs;

public record UserProfileResponse(
    Guid Id,
    string? Email,
    string FullName,
    string Role,
    string AuthProvider,
    int? Age,
    bool IsActive,
    DateTime? ConvertedFromGuestAt,
    DateTime CreatedAt,
    string? AccountType = null,
    bool AccountTypeRequired = false);

/// <summary>PUT /api/users/me/account-type — the first-login choice.</summary>
/// <param name="AccountType">Child | UniversityStudent (any letter case).</param>
public record ChooseAccountTypeRequest(string AccountType);

/// <summary>PUT /api/admin/users/{id}/account-type — Support's change, made by a Platform admin.</summary>
/// <param name="AccountType">Child | UniversityStudent.</param>
/// <param name="Reason">Why, for the audit trail. Required.</param>
public record AdminSetAccountTypeRequest(string AccountType, string Reason);

public record UpdateProfileRequest(string FullName, int? Age);

public record SetAgeRequest(int Age);
