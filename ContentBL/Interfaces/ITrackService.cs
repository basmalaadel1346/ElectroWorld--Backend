using ContentBL.DTOs;
using Shared.Common.Results;

namespace ContentBL.Interfaces;

/// <summary>
/// شاشة البداية: نوع المتعلم والكورس اللي هيمشي فيه.
///
/// دي أول حاجة بتحصل قبل اختبار تحديد المستوى، لأن تحديد المستوى بيتم جوه مسار
/// معيّن - مينفعش نحدد مستوى طالب في Circuits 1 على سلم مستويات فيه كمان دروس
/// أطفال.
/// </summary>
public interface ITrackService
{
    /// <summary>
    /// كل الاختيارات المتاحة مع الاختيار الحالي - كل اللي الشاشة محتاجاه في نداء واحد.
    /// </summary>
    Task<Result<LearnerTypeOptionsResponse>> GetOptionsAsync(
        Guid userId, CancellationToken ct = default);

    /// <summary>
    /// بيسجّل المتعلم في مسار ويخليه المسار الحالي. Idempotent: نفس الاختيار تاني
    /// مابيعملش تسجيل جديد.
    /// </summary>
    Task<Result<LearnerEnrollmentResponse>> ChooseAsync(
        Guid userId, ChooseLearnerTypeRequest request, CancellationToken ct = default);

    /// <summary>تسجيلات المتعلم كلها - طالب الجامعة ممكن يكون في أكتر من كورس.</summary>
    Task<Result<List<LearnerEnrollmentResponse>>> GetMyEnrollmentsAsync(
        Guid userId, CancellationToken ct = default);

    /// <summary>بيبدّل المسار الحالي لمسار المتعلم مسجّل فيه بالفعل.</summary>
    Task<Result<LearnerEnrollmentResponse>> SwitchAsync(
        Guid userId, int trackId, CancellationToken ct = default);
}
