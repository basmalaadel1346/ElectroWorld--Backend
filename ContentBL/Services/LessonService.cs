using ContentBL.DTOs;
using ContentBL.Interfaces;
using ContentDA.Entities;
using ContentDA.Interfaces;
using Shared.Common.Results;

namespace ContentBL.Services;

/// <summary>
/// Lessons: the admin's authoring and the learner's reading, behind one rule — a draft
/// is visible only to the admins responsible for it, and to everyone else behaves as if
/// it does not exist.
///
/// "Responsible" is <see cref="ContentAccess"/>'s answer: the Platform admin for
/// everything, a University admin for their university's subjects. Anyone else —
/// a child, a parent, or an admin asking about another university's lesson — gets the
/// learner view: only what <c>Queries.LearnerVisibility</c> lets through, and a 404 for
/// the rest, indistinguishable from a lesson that was never created.
/// </summary>
public class LessonService : ILessonService
{
    private readonly ILessonRepository _lessonRepository;
    private readonly ILessonContentRepository _lessonContentRepository;
    private readonly ILevelRepository _levelRepository;
    private readonly ILearningProgressRepository _learningProgressRepository;
    private readonly IReferenceRepository _references;
    private readonly IImageStorageService _imageStorageService;
    private readonly ContentAccess _access;
    private readonly IUnitOfWork _unitOfWork;

    public LessonService(
        ILessonRepository lessonRepository,
        ILessonContentRepository lessonContentRepository,
        ILevelRepository levelRepository,
        ILearningProgressRepository learningProgressRepository,
        IReferenceRepository references,
        IImageStorageService imageStorageService,
        ContentAccess access,
        IUnitOfWork unitOfWork)
    {
        _lessonRepository = lessonRepository;
        _lessonContentRepository = lessonContentRepository;
        _levelRepository = levelRepository;
        _learningProgressRepository = learningProgressRepository;
        _references = references;
        _imageStorageService = imageStorageService;
        _access = access;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<List<LessonSummaryResponse>>> GetByLevelIdAsync(
        int levelId, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        // The admin view — drafts and hidden lessons included — only for the level's own
        // admins. Everybody else, admins of other universities included, reads the
        // learner view: published lessons of a level a learner may see.
        if (await _access.CanManageLevelAsync(scope, levelId, ct))
        {
            var all = await _lessonRepository.GetByLevelIdAsync(levelId, ct);
            return Result<List<LessonSummaryResponse>>.Success(all.Select(l => ToSummary(l)).ToList());
        }

        // The caller's own view: an archived chapter they started still lists its lessons
        // (it is on their map), one they never started lists nothing.
        if (await _levelRepository.GetVisibleByIdAsync(levelId, actor.UserId, ct) is null)
            return Result<List<LessonSummaryResponse>>.Success([]);

        var visible = await _lessonRepository.GetVisibleByLevelIdAsync(levelId, actor.UserId, ct);
        return Result<List<LessonSummaryResponse>>.Success(visible.Select(l => ToSummary(l)).ToList());
    }

    public async Task<Result<List<LessonHomeResponse>>> GetPublishedAsync(Guid userId, CancellationToken ct = default)
    {
        // Lessons are already ordered by Level.Order, then Lesson.SortOrder within each level
        // (see LessonRepository.GetPublishedAsync) — essential for computing inProgress/locked states below.
        // Only learner-visible lessons are returned: published, in a non-draft subject and active university,
        // and in a non-archived chapter unless this learner has already started it.
        var lessons = await _lessonRepository.GetPublishedAsync(userId, ct);
        var completedLessonIds = await _learningProgressRepository.GetCompletedLessonIdsAsync(userId, ct);

        // Minimum SortOrder per level among returned lessons — identifies which lesson renders as a star node.
        var firstSortOrderPerLevel = lessons
            .GroupBy(l => l.LevelId)
            .ToDictionary(g => g.Key, g => g.Min(l => l.SortOrder));

        // The first uncompleted lesson is "inProgress"; preceding lessons are "completed" and subsequent ones "locked".
        var reachedInProgress = false;
        var response = new List<LessonHomeResponse>(lessons.Count);

        foreach (var lesson in lessons)
        {
            string status;
            if (completedLessonIds.Contains(lesson.Id))
            {
                status = LessonStatuses.Completed;
            }
            else if (!reachedInProgress)
            {
                status = LessonStatuses.InProgress;
                reachedInProgress = true;
            }
            else
            {
                status = LessonStatuses.Locked;
            }

            var isFirst = lesson.SortOrder == firstSortOrderPerLevel[lesson.LevelId];
            response.Add(new LessonHomeResponse(lesson.Id, lesson.Level.Title, lesson.Title, isFirst, lesson.LessonType, status));
        }

        return Result<List<LessonHomeResponse>>.Success(response);
    }

    public async Task<Result<LessonDetailResponse>> GetDetailAsync(int id, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var lesson = await _access.CanManageLessonAsync(scope, id, ct)
            ? await _lessonRepository.GetWithContentsAsync(id, ct)
            : await _lessonRepository.GetVisibleWithContentsAsync(id, actor.UserId, ct);

        if (lesson is null)
            return Result<LessonDetailResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound);

        var contents = lesson.LessonContents
            .Select(c => new LessonContentResponse(c.Id, c.LessonId, c.ContentTypeId, c.ContentType.Name, c.Content, c.MediaUrl, c.SortOrder))
            .ToList();

        var response = new LessonDetailResponse(
            lesson.Id, lesson.LevelId, lesson.Title, lesson.Description,
            lesson.SortOrder, lesson.IsPublished, lesson.LessonType, lesson.CreatedAt, contents,
            lesson.Status, lesson.ReferenceId);

        return Result<LessonDetailResponse>.Success(response);
    }

    public async Task<Result<LessonSummaryResponse>> CreateAsync(
        CreateLessonRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var level = await _levelRepository.GetByIdAsync(request.LevelId, ct);

        // Another university's chapter reads exactly like a missing one.
        if (level is null || !await _access.CanManageLevelAsync(scope, level.Id, ct))
            return Result<LessonSummaryResponse>.Failure("المستوى المحدد غير موجود", ResultCodes.NotFound);

        if (!LessonTypes.All.Contains(request.LessonType))
            return Result<LessonSummaryResponse>.Failure("نوع الدرس غير صالح");

        var reference = await ResolveReferenceAsync(level, request.ReferenceId, ct);

        if (!reference.IsSuccess)
            return Result<LessonSummaryResponse>.Failure(reference.Error!);

        var nextOrder = await _lessonRepository.GetMaxSortOrderAsync(request.LevelId, ct) + 1;

        var lesson = new Lesson
        {
            LevelId = request.LevelId,
            Title = request.Title,
            Description = request.Description,
            SortOrder = nextOrder,
            LessonType = request.LessonType,
            ReferenceId = reference.Value?.Id,
            // The reference's source type, so the code that still reads ChapterSource (the
            // tutor's "working from the slides") sees the same thing.
            ChapterSource = reference.Value?.SourceType,
            CreatedAt = DateTime.UtcNow
        };

        LessonPublishing.MakeDraft(lesson);

        await _lessonRepository.AddAsync(lesson, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return Result<LessonSummaryResponse>.Success(ToSummary(lesson));
    }

    public async Task<Result<LessonSummaryResponse>> UpdateAsync(
        int id, UpdateLessonRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var lesson = await _lessonRepository.GetByIdAsync(id, ct);
        if (lesson is null || !await _access.CanManageLessonAsync(scope, id, ct))
            return Result<LessonSummaryResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound);

        var targetLevel = await _levelRepository.GetByIdAsync(request.LevelId, ct);
        if (targetLevel is null || !await _access.CanManageLevelAsync(scope, targetLevel.Id, ct))
            return Result<LessonSummaryResponse>.Failure("المستوى المحدد غير موجود", ResultCodes.NotFound);

        if (!LessonTypes.All.Contains(request.LessonType))
            return Result<LessonSummaryResponse>.Failure("نوع الدرس غير صالح");

        // Null keeps the lesson's reference: an old client that does not know the field
        // must not silently detach a university lesson from its source.
        var reference = await ResolveReferenceAsync(targetLevel, request.ReferenceId ?? lesson.ReferenceId, ct);

        if (!reference.IsSuccess)
            return Result<LessonSummaryResponse>.Failure(reference.Error!);

        var moved = lesson.LevelId != request.LevelId || lesson.ReferenceId != reference.Value?.Id;

        lesson.Title = request.Title;
        lesson.Description = request.Description;
        lesson.LessonType = request.LessonType;
        lesson.ReferenceId = reference.Value?.Id;
        lesson.ChapterSource = reference.Value?.SourceType ?? lesson.ChapterSource;

        // When moving a lesson to a different level, keeping its previous SortOrder makes no sense
        // (it could collide with an existing lesson in the target level), so append it to the end of the new level.
        if (lesson.LevelId != request.LevelId)
        {
            lesson.SortOrder = await _lessonRepository.GetMaxSortOrderAsync(request.LevelId, ct) + 1;
            lesson.LevelId = request.LevelId;
        }

        await _unitOfWork.SaveChangesAsync(ct);

        // A structural edit of a lesson students have started shows its reach. Their
        // progress is kept either way: it is per lesson, and the lesson is the same row.
        int? affected = moved ? await _lessonRepository.CountLearnersAsync(id, ct) : null;

        return Result<LessonSummaryResponse>.Success(ToSummary(lesson, affected));
    }

    public async Task<Result<LessonSummaryResponse>> SetPublishedAsync(
        int id, bool isPublished, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var lesson = await _lessonRepository.GetByIdAsync(id, ct);
        if (lesson is null || !await _access.CanManageLessonAsync(scope, id, ct))
            return Result<LessonSummaryResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound);

        if (isPublished)
            LessonPublishing.Publish(lesson, DateTime.UtcNow);
        else
            LessonPublishing.Withdraw(lesson);

        await _unitOfWork.SaveChangesAsync(ct);

        // Hiding a lesson hides its quiz too (Assessment asks ILessonAvailability), and the
        // progress learners made in it is kept — this says how many that is.
        int? affected = isPublished ? null : await _lessonRepository.CountLearnersAsync(id, ct);

        return Result<LessonSummaryResponse>.Success(ToSummary(lesson, affected));
    }

    public async Task<Result<PublishLevelLessonsResponse>> PublishLevelAsync(
        int levelId, PublishLevelLessonsRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var level = await _levelRepository.GetByIdAsync(levelId, ct);

        // Scoped exactly like the single publish: another university's chapter reads as a
        // missing one.
        if (level is null || !await _access.CanManageLevelAsync(scope, levelId, ct))
            return Result<PublishLevelLessonsResponse>.Failure("المستوى غير موجود", ResultCodes.NotFound);

        // A reference filter must be one this chapter's subject uses — the same check a
        // lesson's own reference goes through — so a typo is a clear 400, not "0 published".
        if (request.ReferenceId is not null)
        {
            var reference = await ResolveReferenceAsync(level, request.ReferenceId, ct);

            if (!reference.IsSuccess)
                return Result<PublishLevelLessonsResponse>.Failure(reference.Error!);
        }

        var selection = (await _lessonRepository.GetByLevelIdAsync(levelId, ct))
            .Where(l => request.ReferenceId is null || l.ReferenceId == request.ReferenceId)
            .ToList();

        // Drafts only. A Hidden lesson was withdrawn by someone on purpose (often because
        // something in it was wrong); a bulk "publish the chapter" must not quietly undo that.
        var drafts = selection.Where(l => l.Status == LessonStates.Draft).OrderBy(l => l.SortOrder).ThenBy(l => l.Id).ToList();
        var now = DateTime.UtcNow;

        foreach (var lesson in drafts)
            LessonPublishing.Publish(lesson, now);

        // One save: the chapter goes live as a whole or not at all.
        if (drafts.Count > 0)
            await _unitOfWork.SaveChangesAsync(ct);

        return Result<PublishLevelLessonsResponse>.Success(new PublishLevelLessonsResponse(
            levelId,
            request.ReferenceId,
            drafts.Count,
            drafts.Select(l => l.Id).ToList(),
            selection.Count(l => l.Status == LessonStates.Hidden)));
    }

    public async Task<Result> DeleteAsync(int id, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var lesson = await _lessonRepository.GetByIdAsync(id, ct);
        if (lesson is null || !await _access.CanManageLessonAsync(scope, id, ct))
            return Result.Failure("الدرس غير موجود", ResultCodes.NotFound);

        // Deletion is for a draft nobody has started. A lesson that was ever published, or
        // that anyone has progress in, is hidden instead — deleting it would delete their
        // progress with it, and the approved rule is that progress is never lost. The reason
        // code tells the dashboard which it was, so it can offer "hide" without reading Arabic.
        var reason = lesson.PublishedAt is not null ? ResultCodes.Published
            : await _lessonRepository.CountLearnersAsync(id, ct) > 0 ? ResultCodes.HasLearners
            : null;

        if (reason is not null)
            return Result.Failure(
                "مينفعش تمسح درس اتنشر قبل كده أو فيه طلاب بدأوه. اخفيه بدل ما تمسحه (PATCH .../publish بـ false).",
                ResultCodes.Conflict, reason);

        var contents = await _lessonContentRepository.GetByLessonIdAsync(id, ct);
        foreach (var content in contents)
            _imageStorageService.DeleteImage(content.MediaUrl);

        _lessonContentRepository.RemoveRange(contents);
        _lessonRepository.Remove(lesson);

        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> SwapOrderAsync(SwapLessonsOrderRequest request, ContentActor actor, CancellationToken ct = default)
    {
        if (request.FirstLessonId == request.SecondLessonId)
            return Result.Failure("مينفعش تبدل ترتيب الدرس بنفسه");

        var scope = await _access.ScopeAsync(actor, ct);

        var first = await _lessonRepository.GetByIdAsync(request.FirstLessonId, ct);
        var second = await _lessonRepository.GetByIdAsync(request.SecondLessonId, ct);

        if (first is null || second is null
            || !await _access.CanManageLessonAsync(scope, first.Id, ct)
            || !await _access.CanManageLessonAsync(scope, second.Id, ct))
            return Result.Failure("واحد من الدرسين غير موجود", ResultCodes.NotFound);

        if (first.LevelId != second.LevelId)
            return Result.Failure("مينفعش تبدل ترتيب درسين من مستويين مختلفين");

        (first.SortOrder, second.SortOrder) = (second.SortOrder, first.SortOrder);

        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Reorders the lessons within a level according to the provided sequence (<c>1..n</c>).
    /// Unlike <see cref="SwapOrderAsync"/>, this operation is idempotent and requires the list
    /// to include every lesson in the level.
    /// </summary>
    public async Task<Result<List<LessonSummaryResponse>>> ReorderAsync(
        int levelId, ReorderLessonsRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageLevelAsync(scope, levelId, ct))
            return Result<List<LessonSummaryResponse>>.Failure("المستوى ده مفيهوش دروس");

        var lessons = await _lessonRepository.GetByLevelIdAsync(levelId, ct);

        if (lessons.Count == 0)
            return Result<List<LessonSummaryResponse>>.Failure("المستوى ده مفيهوش دروس");

        var validation = SortOrdering.Validate(request.OrderedIds, lessons.Select(l => l.Id).ToList());
        if (!validation.IsSuccess)
            return Result<List<LessonSummaryResponse>>.Failure(validation.Error!);

        var positions = SortOrdering.Positions(request.OrderedIds);

        foreach (var lesson in lessons)
            lesson.SortOrder = positions[lesson.Id];

        await _unitOfWork.SaveChangesAsync(ct);

        return Result<List<LessonSummaryResponse>>.Success(
            lessons.OrderBy(l => l.SortOrder).Select(l => ToSummary(l)).ToList());
    }

    /// <summary>
    /// The reference a lesson may point at in this chapter: none on a track without
    /// references, and on a university subject one that is linked to the chapter's
    /// subject — a lesson cannot cite a book its course does not use.
    /// </summary>
    private async Task<Result<Reference?>> ResolveReferenceAsync(Level level, int? referenceId, CancellationToken ct)
    {
        if (referenceId is not int id)
            return Result<Reference?>.Success(null);

        if (level.TrackId is not int trackId)
            return Result<Reference?>.Failure("المستوى ده مش تابع لمادة، فمينفعش يتربط بمرجع");

        var reference = await _references.GetLinkedAsync(trackId, id, ct);

        return reference is null
            ? Result<Reference?>.Failure("المرجع المحدد مش مربوط بمادة الشابتر ده")
            : Result<Reference?>.Success(reference);
    }

    private static LessonSummaryResponse ToSummary(Lesson lesson, int? affectedLearners = null) => new(
        lesson.Id, lesson.LevelId, lesson.Title, lesson.Description,
        lesson.SortOrder, lesson.IsPublished, lesson.LessonType, lesson.CreatedAt,
        lesson.Status, lesson.ReferenceId, lesson.PublishedAt, affectedLearners);
}

/// <summary>
/// The only way a lesson's state changes, so <c>IsPublished</c> and <c>Status</c> can
/// never disagree (CK_Lessons_StatusMatchesIsPublished would refuse the save anyway —
/// this makes it impossible to write).
/// </summary>
public static class LessonPublishing
{
    public static void MakeDraft(Lesson lesson)
    {
        lesson.Status = LessonStates.Draft;
        lesson.IsPublished = false;
    }

    public static void Publish(Lesson lesson, DateTime now)
    {
        lesson.Status = LessonStates.Published;
        lesson.IsPublished = true;
        lesson.PublishedAt ??= now;
    }

    /// <summary>
    /// Unpublishes: back to Draft if it was never published, otherwise Hidden — a lesson
    /// that students may have seen keeps that history, and is never deletable again.
    /// </summary>
    public static void Withdraw(Lesson lesson)
    {
        lesson.Status = lesson.PublishedAt is null ? LessonStates.Draft : LessonStates.Hidden;
        lesson.IsPublished = false;
    }
}
