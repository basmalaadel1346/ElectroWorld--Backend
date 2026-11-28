using ContentBL.DTOs;
using Shared.Common.Results;

namespace ContentBL.Interfaces;

/// <summary>
/// الشابترات: خريطتها، وتخطّيها بقرار المتعلم.
///
/// على المسارات الجامعية المستوى هو شابتر، ومتقدّم بتلات طرق - الكتاب، السكشن،
/// المحاضرة - والتلاتة نفس المادة. يعني سؤال "خلّص الشابتر؟" مبقى مش نفس سؤال
/// "خلّص دروسه"، وده المكان اللي بيجاوب عليه.
/// </summary>
public interface IChapterService
{
    /// <summary>
    /// خريطة شابترات مسار. <paramref name="trackId"/> = null يعني المسار الحالي
    /// للمتعلم.
    /// </summary>
    Task<Result<ChapterMapResponse>> GetMapAsync(
        Guid userId, int? trackId = null, CancellationToken ct = default);

    /// <summary>
    /// المتعلم بيقول إنه خلّص الشابتر ده - من غير اختبار ومن غير دروس.
    ///
    /// بمسؤوليته، لأنه غالبًا فعلًا أخده في محاضراته قبل ما يعرف التطبيق. مسجّل
    /// كغير موثّق، وبيتلغى في أي وقت.
    /// </summary>
    Task<Result<ChapterCompletionResponse>> DeclareCompleteAsync(
        Guid userId, int levelId, CancellationToken ct = default);

    /// <summary>
    /// إلغاء التخطي اللي المتعلم قاله بنفسه. إكمال مكسوب باختبار أو بدروس مابيتلغاش
    /// من هنا - مش تخطّي عشان يترجع فيه.
    /// </summary>
    Task<Result<ChapterCompletionResponse>> RevokeSelfDeclaredAsync(
        Guid userId, int levelId, CancellationToken ct = default);
}
