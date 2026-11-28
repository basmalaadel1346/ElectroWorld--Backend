using Shared.Common.Results;
using UsersBL.DTOs;

namespace UsersBL.Interfaces;

public interface IUserService
{
    Task<Result<UserProfileResponse>> GetProfileAsync(Guid userId, CancellationToken ct = default);
    Task<Result<UserProfileResponse>> UpdateProfileAsync(Guid userId, UpdateProfileRequest request, CancellationToken ct = default);

    /// <summary>لتحديد سن المستخدم بعد تسجيل Google (اللي مبيدخلش السن وقت التسجيل نفسه).</summary>
    Task<Result<UserProfileResponse>> SetAgeAsync(Guid userId, SetAgeRequest request, CancellationToken ct = default);

    /// <summary>
    /// The first-login choice: Child or University Student. Once only — a different
    /// second choice fails with code Conflict. The age must fit the chosen type.
    /// </summary>
    Task<Result<UserProfileResponse>> ChooseAccountTypeAsync(
        Guid userId, ChooseAccountTypeRequest request, CancellationToken ct = default);

    /// <summary>
    /// A Platform admin changes a learner's account type (Support's request). Recorded in the
    /// account's history with the reason, in the same transaction; then the learner's current
    /// enrolment of the old type stops being current. Conflict when another request changed
    /// the type between the read and the write.
    /// </summary>
    Task<Result<UserProfileResponse>> AdminSetAccountTypeAsync(
        Guid adminId, Guid userId, AdminSetAccountTypeRequest request, CancellationToken ct = default);
}
