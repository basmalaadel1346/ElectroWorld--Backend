using ContentBL.DTOs;
using ContentBL.Services;
using Shared.Common.Results;

namespace ContentBL.Interfaces;

/// <summary>
/// Lessons. Every method takes the <see cref="ContentActor"/> because the answer
/// depends on who asks: the admins responsible for a lesson see and edit drafts;
/// everyone else sees only what a learner may — and a draft, to them, does not exist.
/// </summary>
public interface ILessonService
{
    /// <summary>The level's lessons: all of them for its admins, the visible ones for everyone else.</summary>
    Task<Result<List<LessonSummaryResponse>>> GetByLevelIdAsync(int levelId, ContentActor actor, CancellationToken ct = default);

    /// <summary>الدروس الظاهرة للمتعلم بس، مرتبة حسب ترتيب المستوى ثم الدرس - للـ Home Feed.</summary>
    Task<Result<List<LessonHomeResponse>>> GetPublishedAsync(Guid userId, CancellationToken ct = default);

    /// <summary>A lesson with its contents. NotFound for a lesson the caller may not see.</summary>
    Task<Result<LessonDetailResponse>> GetDetailAsync(int id, ContentActor actor, CancellationToken ct = default);

    Task<Result<LessonSummaryResponse>> CreateAsync(CreateLessonRequest request, ContentActor actor, CancellationToken ct = default);

    Task<Result<LessonSummaryResponse>> UpdateAsync(int id, UpdateLessonRequest request, ContentActor actor, CancellationToken ct = default);

    /// <summary>Publish, or withdraw (Draft if never published, Hidden otherwise).</summary>
    Task<Result<LessonSummaryResponse>> SetPublishedAsync(int id, bool isPublished, ContentActor actor, CancellationToken ct = default);

    /// <summary>
    /// Publishes every Draft lesson of a chapter (optionally one reference's only) in one
    /// call, through the same <see cref="LessonPublishing"/> as the single publish, with the
    /// same scope: a chapter the caller does not manage is NotFound.
    /// </summary>
    Task<Result<PublishLevelLessonsResponse>> PublishLevelAsync(
        int levelId, PublishLevelLessonsRequest request, ContentActor actor, CancellationToken ct = default);

    /// <summary>Only a draft nobody started; otherwise Conflict — hide it instead.</summary>
    Task<Result> DeleteAsync(int id, ContentActor actor, CancellationToken ct = default);

    Task<Result> SwapOrderAsync(SwapLessonsOrderRequest request, ContentActor actor, CancellationToken ct = default);

    /// <summary>بترتّب دروس مستوى معيّن حسب قايمة IDs مطلقة (Idempotent).</summary>
    Task<Result<List<LessonSummaryResponse>>> ReorderAsync(
        int levelId, ReorderLessonsRequest request, ContentActor actor, CancellationToken ct = default);
}
