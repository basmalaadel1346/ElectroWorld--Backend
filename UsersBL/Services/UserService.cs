using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Results;
using Shared.Content;
using Shared.Users;
using UsersBL.DTOs;
using UsersBL.Interfaces;
using UsersDA.Interfaces;

namespace UsersBL.Services;

public class UserService : IUserService
{
    private readonly IUserRepository _userRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILearnerAccount _accounts;
    private readonly AccountTypeWriter _accountTypes;
    private readonly UsersSettings _settings;
    private readonly ILogger<UserService> _logger;

    public UserService(
        IUserRepository userRepository,
        IUnitOfWork unitOfWork,
        ILearnerAccount accounts,
        AccountTypeWriter accountTypes,
        IOptions<UsersSettings> settings,
        ILogger<UserService> logger)
    {
        _userRepository = userRepository;
        _unitOfWork = unitOfWork;
        _accounts = accounts;
        _accountTypes = accountTypes;
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task<Result<UserProfileResponse>> GetProfileAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, ct);
        if (user is null)
            return Result<UserProfileResponse>.Failure("المستخدم غير موجود");

        return Result<UserProfileResponse>.Success(ToResponse(user));
    }

    public async Task<Result<UserProfileResponse>> UpdateProfileAsync(Guid userId, UpdateProfileRequest request, CancellationToken ct = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, ct);
        if (user is null)
            return Result<UserProfileResponse>.Failure("المستخدم غير موجود");

        // The age range is the account type's: a child's is a range, a university
        // student's has a minimum. Before a type is chosen, either type's range is fine.
        if (!_settings.AgeFits(request.Age, user.AccountType))
            return Result<UserProfileResponse>.Failure(_settings.AgeMessage(user.AccountType));

        user.FullName = request.FullName;
        user.Age = request.Age;

        await _unitOfWork.SaveChangesAsync(ct);

        return Result<UserProfileResponse>.Success(ToResponse(user));
    }

    public async Task<Result<UserProfileResponse>> SetAgeAsync(Guid userId, SetAgeRequest request, CancellationToken ct = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, ct);
        if (user is null)
            return Result<UserProfileResponse>.Failure("المستخدم غير موجود");

        if (!_settings.AgeFits(request.Age, user.AccountType))
            return Result<UserProfileResponse>.Failure(_settings.AgeMessage(user.AccountType));

        user.Age = request.Age;

        await _unitOfWork.SaveChangesAsync(ct);

        return Result<UserProfileResponse>.Success(ToResponse(user));
    }

    public async Task<Result<UserProfileResponse>> ChooseAccountTypeAsync(
        Guid userId, ChooseAccountTypeRequest request, CancellationToken ct = default)
    {
        var choice = await _accounts.ChooseAsync(userId, request?.AccountType ?? string.Empty, ct);

        if (!choice.Succeeded)
            return Result<UserProfileResponse>.Failure(
                choice.Message ?? "تعذّر حفظ نوع الحساب",
                choice.Outcome switch
                {
                    AccountTypeOutcomes.AlreadyOther => ResultCodes.Conflict,
                    AccountTypeOutcomes.NotFound => ResultCodes.NotFound,
                    _ => null
                });

        return await GetProfileAsync(userId, ct);
    }

    public async Task<Result<UserProfileResponse>> AdminSetAccountTypeAsync(
        Guid adminId, Guid userId, AdminSetAccountTypeRequest request, CancellationToken ct = default)
    {
        var type = LearnerTypeNames.Normalize(request?.AccountType);

        if (type is null)
            return Result<UserProfileResponse>.Failure($"نوع الحساب غير صالح ({string.Join(" | ", LearnerTypeNames.All)})");

        var reason = request!.Reason?.Trim();

        if (string.IsNullOrEmpty(reason))
            return Result<UserProfileResponse>.Failure("سبب التغيير مطلوب");

        // It is stored now (Users.AccountTypeChanges.Reason), not only logged.
        if (reason.Length > AccountTypeWriter.ReasonMaxLength)
            return Result<UserProfileResponse>.Failure(
                $"سبب التغيير لازم ميزيدش عن {AccountTypeWriter.ReasonMaxLength} حرف");

        var user = await _userRepository.GetByIdAsync(userId, ct);
        if (user is null)
            return Result<UserProfileResponse>.Failure("المستخدم غير موجود", ResultCodes.NotFound);

        if (user.Role != AppRoles.Child)
            return Result<UserProfileResponse>.Failure("نوع الحساب بيتحدد لحسابات المتعلمين بس");

        if (!_settings.AgeFits(user.Age, type))
            return Result<UserProfileResponse>.Failure(_settings.AgeMessage(type));

        var previous = user.AccountType;

        // Already that type: nothing changes and no history row is written — the history
        // is of changes. The enrolment step still runs: it is idempotent, and re-sending
        // the override is how Support repairs a learner whose enrolment step failed.
        if (previous == type)
        {
            await _accountTypes.MoveEnrolmentsAsync(userId, type);
            return Result<UserProfileResponse>.Success(ToResponse(user));
        }

        // The type, its history row (with the reason) and who did it, in one transaction —
        // and only if nobody changed the type since it was read above.
        var written = await _accountTypes.TryWriteAsync(new AccountTypeWrite(
            userId, previous, type, AccountTypeChangeSources.AdminOverride, reason, ChangedBy: adminId), ct);

        if (!written)
            return Result<UserProfileResponse>.Failure(
                "نوع الحساب اتغيّر في نفس اللحظة من طلب تاني. حدّث البيانات وحاول تاني.", ResultCodes.Conflict);

        // Still logged: the log is where operations look first. The reason is an admin's
        // note, not a learner's words, so it is safe to log (clipped).
        _logger.LogInformation(
            "Admin {AdminId} changed the account type of user {UserId} from {Previous} to {New}. Reason: {Reason}",
            adminId, userId, previous ?? "(none)", type,
            reason.Length <= 200 ? reason : reason[..200]);

        // After the commit, never instead of it: the learner's current track of the old
        // type stops being current, so the app shows the chooser. Nothing is deleted.
        await _accountTypes.MoveEnrolmentsAsync(userId, type);

        return Result<UserProfileResponse>.Success(ToResponse(user));
    }

    private static UserProfileResponse ToResponse(UsersDA.Entities.User user) => new(
        user.Id, user.Email, user.FullName, user.Role, user.AuthProvider,
        user.Age, user.IsActive, user.ConvertedFromGuestAt, user.CreatedAt,
        user.AccountType,
        AccountTypeRequired: user.Role == AppRoles.Child && user.AccountType is null);
}
