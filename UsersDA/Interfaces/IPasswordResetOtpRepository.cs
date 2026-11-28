using UsersDA.Entities;

namespace UsersDA.Interfaces;

public interface IPasswordResetOtpRepository
{
    Task AddAsync(PasswordResetOtp otp, CancellationToken ct = default);
    Task<PasswordResetOtp?> GetLatestUsableForUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Deletes all active OTPs for the user so only the newly issued code remains valid.</summary>
    Task DeleteAllUsableForUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Finds a valid, already-verified OTP record matching the user and reset token hash.</summary>
    Task<PasswordResetOtp?> GetByResetTokenHashAsync(Guid userId, string resetTokenHash, CancellationToken ct = default);
}
