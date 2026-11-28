using ContentBL.DTOs;
using ContentBL.Services;
using Shared.Common.Results;

namespace ContentBL.Interfaces;

/// <summary>
/// A lesson's content blocks — admin writes only, scoped by <see cref="ContentActor"/>:
/// another university's lesson reads as missing.
/// </summary>
public interface ILessonContentService
{
    Task<Result<LessonContentResponse>> CreateAsync(int lessonId, CreateLessonContentRequest request, ContentActor actor, CancellationToken ct = default);

    // مبقاش محتاجين lessonId هنا - الـ contentId لوحده كافي لتحديد الصف (PK فريد)
    Task<Result<LessonContentResponse>> UpdateAsync(int contentId, UpdateLessonContentRequest request, ContentActor actor, CancellationToken ct = default);

    Task<Result> DeleteAsync(int contentId, ContentActor actor, CancellationToken ct = default);

    Task<Result> SwapOrderAsync(SwapLessonContentsOrderRequest request, ContentActor actor, CancellationToken ct = default);

    /// <summary>بترتّب عناصر محتوى درس معيّن حسب قايمة IDs مطلقة (Idempotent).</summary>
    Task<Result> ReorderAsync(
        int lessonId, ReorderLessonContentsRequest request, ContentActor actor, CancellationToken ct = default);
}
