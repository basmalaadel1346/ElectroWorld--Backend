namespace Shared.Users;

public record GoogleUserInfo(string ProviderUserId, string Email, string? FullName);

public interface IGoogleAuthValidator
{
    /// <summary>Validates the Google ID token and returns the account holder's info, or <see langword="null"/> if invalid.</summary>
    Task<GoogleUserInfo?> ValidateAsync(string idToken, CancellationToken ct = default);
}
