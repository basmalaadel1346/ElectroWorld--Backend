using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Shared.Common.Abstractions;
using Shared.Common.Email;
using Shared.Common.Results;
using Shared.Users;
using UsersBL.DTOs;
using UsersBL.Interfaces;
using UsersDA.Interfaces;
using UsersDA.Entities;

namespace UsersBL.Services;

public class AuthService : IAuthService
{
    private readonly IUserRepository _userRepository;
    private readonly IRefreshTokenRepository _refreshTokenRepository;
    private readonly IPasswordResetOtpRepository _passwordResetOtpRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;
    private readonly IHashGenerator _hashGenerator;
    private readonly IGoogleAuthValidator _googleAuthValidator;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly IEmailSender _emailSender;

    private readonly UsersSettings _usersSettings;
    private readonly ILogger<AuthService> _logger;

    public AuthService(
        IUserRepository userRepository,
        IRefreshTokenRepository refreshTokenRepository,
        IPasswordResetOtpRepository passwordResetOtpRepository,
        IUnitOfWork unitOfWork,
        IPasswordHasher passwordHasher,
        IJwtTokenGenerator jwtTokenGenerator,
        IHashGenerator hashGenerator,
        IGoogleAuthValidator googleAuthValidator,
        IDateTimeProvider dateTimeProvider,
        IEmailSender emailSender,
        Microsoft.Extensions.Options.IOptions<UsersSettings> usersSettings,
        ILogger<AuthService> logger)
    {
        _usersSettings = usersSettings.Value;
        _logger = logger;
        _userRepository = userRepository;
        _refreshTokenRepository = refreshTokenRepository;
        _passwordResetOtpRepository = passwordResetOtpRepository;
        _unitOfWork = unitOfWork;
        _passwordHasher = passwordHasher;
        _jwtTokenGenerator = jwtTokenGenerator;
        _hashGenerator = hashGenerator;
        _googleAuthValidator = googleAuthValidator;
        _dateTimeProvider = dateTimeProvider;
        _emailSender = emailSender;
    }


    private static string NormalizeRole(string? role) =>
        role is not null && role.Equals(UserRoles.Parent, StringComparison.OrdinalIgnoreCase)
            ? UserRoles.Parent
            : UserRoles.Child;

    private static bool IsValidEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return false;

        try
        {
            var address = new System.Net.Mail.MailAddress(email);
            return address.Address == email;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private bool IsValidAge(int? age) => _usersSettings.AgeFits(age, accountType: null);

    public async Task<Result<AuthResponse>> RegisterGuestAsync(RegisterGuestRequest request, CancellationToken ct = default)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            FullName = request.FullName,
            Role = NormalizeRole(request.Role),
            AuthProvider = AuthProviders.Guest,
            IsActive = true,
            CreatedAt = _dateTimeProvider.UtcNow
        };

        await _userRepository.AddAsync(user, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return await IssueTokensAsync(user, ct);
    }

    // ---------- Email ----------

    public async Task<Result<AuthResponse>> RegisterWithEmailAsync(RegisterEmailRequest request, CancellationToken ct = default)
    {
        if (!IsValidEmail(request.Email))
            return Result<AuthResponse>.Failure("صيغة الإيميل غير صحيحة");

        if (!IsValidAge(request.Age))
            return Result<AuthResponse>.Failure(_usersSettings.AgeMessage(accountType: null));

        if (await _userRepository.EmailExistsAsync(request.Email, ct))
        {
            
            _passwordHasher.Hash(request.Password);
            return Result<AuthResponse>.Failure("البريد الإلكتروني مستخدم بالفعل");
        }

        if (request.ExistingGuestUserId is Guid guestId)
        {
            var guestUser = await _userRepository.GetByIdAsync(guestId, ct);
            if (guestUser is null || guestUser.AuthProvider != AuthProviders.Guest)
                return Result<AuthResponse>.Failure("حساب الـ Guest غير موجود أو اتحول قبل كده");

            guestUser.Email = request.Email;
            guestUser.PasswordHash = _passwordHasher.Hash(request.Password);
            guestUser.FullName = request.FullName;
            guestUser.Age = request.Age;
            guestUser.AuthProvider = AuthProviders.Email;
            guestUser.ConvertedFromGuestAt = _dateTimeProvider.UtcNow;

            await _unitOfWork.SaveChangesAsync(ct);
            return await IssueTokensAsync(guestUser, ct);
        }

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = request.Email,
            PasswordHash = _passwordHasher.Hash(request.Password),
            FullName = request.FullName,
            Age = request.Age,
            Role = NormalizeRole(request.Role),
            AuthProvider = AuthProviders.Email,
            IsActive = true,
            CreatedAt = _dateTimeProvider.UtcNow
        };

        await _userRepository.AddAsync(user, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return await IssueTokensAsync(user, ct);
    }

    public async Task<Result<AuthResponse>> LoginWithEmailAsync(LoginEmailRequest request, CancellationToken ct = default)
    {
        if (!IsValidEmail(request.Email))
            return Result<AuthResponse>.Failure("صيغة الإيميل غير صحيحة");

        var user = await _userRepository.GetByEmailAsync(request.Email, ct);
        if (user is null || user.PasswordHash is null || !_passwordHasher.Verify(request.Password, user.PasswordHash))
            return Result<AuthResponse>.Failure("بيانات الدخول غير صحيحة");

        if (!user.IsActive)
            return Result<AuthResponse>.Failure("الحساب غير مفعّل");

        return await IssueTokensAsync(user, ct);
    }

    // ---------- Google ----------

    public async Task<Result<AuthResponse>> LoginOrRegisterWithGoogleAsync(GoogleAuthRequest request, CancellationToken ct = default)
    {
        var googleInfo = await _googleAuthValidator.ValidateAsync(request.IdToken, ct);
        if (googleInfo is null)
            return Result<AuthResponse>.Failure("Google Token غير صالح");

        var existing = await _userRepository.GetByProviderAsync(AuthProviders.Google, googleInfo.ProviderUserId, ct);
        if (existing is not null)
        {
            if (!existing.IsActive)
                return Result<AuthResponse>.Failure("الحساب غير مفعّل");

            return await IssueTokensAsync(existing, ct);
        }

        if (request.ExistingGuestUserId is Guid guestId)
        {
            var guestUser = await _userRepository.GetByIdAsync(guestId, ct);
            if (guestUser is null || guestUser.AuthProvider != AuthProviders.Guest)
                return Result<AuthResponse>.Failure("حساب الـ Guest غير موجود أو اتحول قبل كده");

            guestUser.ProviderUserId = googleInfo.ProviderUserId;
            guestUser.Email = googleInfo.Email;
            guestUser.FullName = string.IsNullOrWhiteSpace(guestUser.FullName) ? (googleInfo.FullName ?? guestUser.FullName) : guestUser.FullName;
            guestUser.AuthProvider = AuthProviders.Google;
            guestUser.ConvertedFromGuestAt = _dateTimeProvider.UtcNow;

            await _unitOfWork.SaveChangesAsync(ct);
            return await IssueTokensAsync(guestUser, ct);
        }

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = googleInfo.Email,
            FullName = googleInfo.FullName ?? googleInfo.Email,
            Role = NormalizeRole(request.Role),
            AuthProvider = AuthProviders.Google,
            ProviderUserId = googleInfo.ProviderUserId,
            IsActive = true,
            CreatedAt = _dateTimeProvider.UtcNow
        };

        await _userRepository.AddAsync(user, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return await IssueTokensAsync(user, ct);
    }

    // ---------- Refresh / Logout ----------

    public async Task<Result<AuthResponse>> RefreshTokenAsync(RefreshTokenRequest request, CancellationToken ct = default)
    {
        var now = _dateTimeProvider.UtcNow;
        var incomingHash = _hashGenerator.Hash(request.RefreshToken);
        var storedToken = await _refreshTokenRepository.GetByHashAsync(incomingHash, ct);

        if (storedToken is null)
            return InvalidRefreshToken();

        if (storedToken.RevokedAt is not null)
        {
            var revoked = await _refreshTokenRepository.RevokeFamilyAsync(storedToken.FamilyId, now, ct);

            _logger.LogWarning(
                "Refresh token reuse for user {UserId}: a revoked token was presented again, so {Count} token(s) of family {FamilyId} were revoked.",
                storedToken.UserId, revoked, storedToken.FamilyId);

            return InvalidRefreshToken();
        }

        if (storedToken.ExpiresAt <= now)
            return InvalidRefreshToken();

        var user = await _userRepository.GetByIdAsync(storedToken.UserId, ct);
        if (user is null || !user.IsActive)
            return Result<AuthResponse>.Failure("المستخدم غير موجود أو غير مفعّل");

        var successorPlain = _jwtTokenGenerator.GenerateRefreshTokenValue();
        var successor = NewRefreshToken(storedToken.UserId, successorPlain, storedToken.FamilyId);

        if (!await _refreshTokenRepository.TryRotateAsync(storedToken.Id, now, successor, ct))
            return InvalidRefreshToken();

        return BuildAuthResponse(user, successorPlain);
    }

    public async Task<Result> LogoutAsync(RefreshTokenRequest request, CancellationToken ct = default)
    {
        var hash = _hashGenerator.Hash(request.RefreshToken);
        var storedToken = await _refreshTokenRepository.GetByHashAsync(hash, ct);

        if (storedToken is null)
            return Result.Failure("Token غير موجود");

        storedToken.RevokedAt = _dateTimeProvider.UtcNow;
        await _unitOfWork.SaveChangesAsync(ct);

        return Result.Success();
    }

    // ---------- Forgot / Reset Password ----------

    public async Task<Result> ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default)
    {
        var user = await _userRepository.GetByEmailAsync(request.Email, ct);

        if (user is null || user.AuthProvider != AuthProviders.Email)
            return Result.Success();

        var otpPlain = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

        await _passwordResetOtpRepository.DeleteAllUsableForUserAsync(user.Id, ct);

        var otp = new PasswordResetOtp
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Otphash = _hashGenerator.Hash(otpPlain),
            ExpiresAt = _dateTimeProvider.UtcNow.AddMinutes(15),
            Attempts = 0,
            CreatedAt = _dateTimeProvider.UtcNow
        };

        await _passwordResetOtpRepository.AddAsync(otp, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        var subject = "كود إعادة تعيين كلمة المرور - ElectroWorld";
        var body = $"""
            <p>كود إعادة تعيين كلمة المرور بتاعك هو:</p>
            <h2>{otpPlain}</h2>
            <p>الكود ده صالح لمدة 15 دقيقة، ولو مطلبتيهوش ، تجاهل الإيميل ده.</p>
            """;

        try
        {
            await _emailSender.SendAsync(request.Email, subject, body, ct);
        }
        catch (Exception ex)
        {
            
            if (_usersSettings.LogResetCodeWhenEmailFails)
                _logger.LogWarning(ex, "Password-reset email to {Email} failed; development fallback code: {Code}", request.Email, otpPlain);
            else
                _logger.LogError(ex, "Password-reset email for user {UserId} could not be sent.", user.Id);
        }

        return Result.Success();
    }

    public async Task<Result<VerifyResetOtpResponse>> VerifyResetOtpAsync(VerifyResetOtpRequest request, CancellationToken ct = default)
    {
        var user = await _userRepository.GetByEmailAsync(request.Email, ct);
        if (user is null)
            return Result<VerifyResetOtpResponse>.Failure("بيانات غير صحيحة");

        var otp = await _passwordResetOtpRepository.GetLatestUsableForUserAsync(user.Id, ct);
        if (otp is null || otp.Attempts >= 5)
            return Result<VerifyResetOtpResponse>.Failure("الكود منتهي أو غير صالح، اطلب كود جديد");

        if (otp.Otphash != _hashGenerator.Hash(request.Otp))
        {
            otp.Attempts += 1;
            await _unitOfWork.SaveChangesAsync(ct);
            return Result<VerifyResetOtpResponse>.Failure("الكود غير صحيح");
        }

        var resetTokenPlain = _jwtTokenGenerator.GenerateRefreshTokenValue();
        var resetTokenExpiresAt = _dateTimeProvider.UtcNow.AddMinutes(10);

        otp.VerifiedAt = _dateTimeProvider.UtcNow;
        otp.ResetTokenHash = _hashGenerator.Hash(resetTokenPlain);
        otp.ResetTokenExpiresAt = resetTokenExpiresAt;

        await _unitOfWork.SaveChangesAsync(ct);

        return Result<VerifyResetOtpResponse>.Success(new VerifyResetOtpResponse(resetTokenPlain, resetTokenExpiresAt));
    }

    public async Task<Result> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default)
    {
        var user = await _userRepository.GetByEmailAsync(request.Email, ct);
        if (user is null)
            return Result.Failure("بيانات غير صحيحة");

        var resetTokenHash = _hashGenerator.Hash(request.ResetToken);
        var otp = await _passwordResetOtpRepository.GetByResetTokenHashAsync(user.Id, resetTokenHash, ct);
        if (otp is null)
            return Result.Failure("جلسة إعادة التعيين منتهية أو غير صالحة، ابدأ من كود جديد");

        user.PasswordHash = _passwordHasher.Hash(request.NewPassword);

        otp.ResetTokenHash = null;
        otp.ResetTokenExpiresAt = null;

        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ---------- Helper ----------

    // The one failure a bad refresh token produces. Reuse detection answers with it too: the
    // client already handles this 401, and the response must not say why it failed.
    private static Result<AuthResponse> InvalidRefreshToken() =>
        Result<AuthResponse>.Failure("Refresh Token غير صالح أو منتهي");

    private RefreshToken NewRefreshToken(Guid userId, string plainValue, Guid familyId)
    {
        var now = _dateTimeProvider.UtcNow;

        return new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            FamilyId = familyId,
            TokenHash = _hashGenerator.Hash(plainValue),
            ExpiresAt = now.AddDays(30),
            CreatedAt = now
        };
    }

    private Result<AuthResponse> BuildAuthResponse(User user, string refreshTokenPlain)
    {
        var (accessToken, expiresAt) = _jwtTokenGenerator.GenerateAccessToken(user.Id, user.Role, user.AuthProvider);

        var response = new AuthResponse(
            user.Id, user.FullName, user.Role, user.AuthProvider, user.Age,
            accessToken, refreshTokenPlain, expiresAt,
            user.AccountType,
            AccountTypeRequired: user.Role == UserRoles.Child && user.AccountType is null);

        return Result<AuthResponse>.Success(response);
    }

    private async Task<Result<AuthResponse>> IssueTokensAsync(User user, CancellationToken ct)
    {
        var refreshTokenPlain = _jwtTokenGenerator.GenerateRefreshTokenValue();

        var refreshTokenEntity = NewRefreshToken(user.Id, refreshTokenPlain, Guid.NewGuid());

        await _refreshTokenRepository.AddAsync(refreshTokenEntity, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return BuildAuthResponse(user, refreshTokenPlain);
    }
}
