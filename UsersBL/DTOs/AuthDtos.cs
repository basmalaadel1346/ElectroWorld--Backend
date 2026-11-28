namespace UsersBL.DTOs;

public record RegisterGuestRequest(string FullName, string? Role);

public record RegisterEmailRequest(
    string Email,
    string Password,
    string FullName,
    string? Role,
    int? Age,
    Guid? ExistingGuestUserId 
);

public record LoginEmailRequest(string Email, string Password);

public record GoogleAuthRequest(
    string IdToken,
    string? Role,               
    Guid? ExistingGuestUserId    
);

public record RefreshTokenRequest(string RefreshToken);

public record ForgotPasswordRequest(string Email);

public record VerifyResetOtpRequest(string Email, string Otp);

public record VerifyResetOtpResponse(string ResetToken, DateTime ResetTokenExpiresAt);

public record ResetPasswordRequest(string Email, string ResetToken, string NewPassword);

/// <param name="AccountType">Child | UniversityStudent, or null while not chosen.</param>
/// <param name="AccountTypeRequired">
/// True when this is a learner account that has not chosen its type yet — the app must
/// show the "Child or University Student" screen before anything else
/// (PUT /api/users/me/account-type). Always false for parents and admins.
/// </param>
public record AuthResponse(
    Guid UserId,
    string FullName,
    string Role,
    string AuthProvider,
    int? Age,
    string AccessToken,
    string RefreshToken,
    DateTime AccessTokenExpiresAt,
    string? AccountType = null,
    bool AccountTypeRequired = false);
