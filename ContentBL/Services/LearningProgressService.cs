using ContentBL.DTOs;
using ContentBL.Interfaces;
using ContentDA.Entities;
using ContentDA.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Assessment;
using Shared.Common.Results;
using Shared.Gamification;

namespace ContentBL.Services;

public class LearningProgressService : ILearningProgressService
{
    private readonly ILearningProgressRepository _repository;
    private readonly ILessonRepository _lessonRepository;
    private readonly ILevelRepository _levelRepository;
    private readonly ITrackRepository _trackRepository;
    private readonly IChapterCompletionRepository _chapters;
    private readonly ILessonQuizGate _quizGate;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILearningRewards _rewards;
    private readonly ILogger<LearningProgressService> _logger;

    public LearningProgressService(
        ILearningProgressRepository repository,
        ILessonRepository lessonRepository,
        ILevelRepository levelRepository,
        ITrackRepository trackRepository,
        IChapterCompletionRepository chapters,
        ILessonQuizGate quizGate,
        IUnitOfWork unitOfWork,
        ILearningRewards rewards,
        ILogger<LearningProgressService> logger)
    {
        _repository = repository;
        _lessonRepository = lessonRepository;
        _levelRepository = levelRepository;
        _trackRepository = trackRepository;
        _chapters = chapters;
        _quizGate = quizGate;
        _unitOfWork = unitOfWork;
        _rewards = rewards;
        _logger = logger;
    }

    public async Task<Result<List<int>>> GetCompletedLessonIdsAsync(Guid userId, CancellationToken ct = default)
    {
        var ids = await _repository.GetCompletedLessonIdsAsync(userId, ct);
        return Result<List<int>>.Success(ids);
    }

    public async Task<Result<LessonProgressStatusResponse>> GetLessonProgressAsync(Guid userId, int lessonId, CancellationToken ct = default)
    {
        // A draft does not exist for a learner — not even as "not completed yet".
        if (!await _lessonRepository.IsVisibleAsync(lessonId, userId, ct))
            return Result<LessonProgressStatusResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound);

        var progress = await _repository.GetByUserAndLessonAsync(userId, lessonId, ct);

        var response = new LessonProgressStatusResponse(lessonId, progress is not null, progress?.UpdatedAt);
        return Result<LessonProgressStatusResponse>.Success(response);
    }

    public async Task<Result<LessonProgressResponse>> MarkLessonCompleteAsync(Guid userId, int lessonId, CancellationToken ct = default)
    {
        // Progress on a draft was the most expensive door of the leak: it recorded a
        // completion, paid Sparks and could complete a chapter — for a lesson no learner
        // should know exists. Reported exactly like a missing lesson.
        if (!await _lessonRepository.IsVisibleAsync(lessonId, userId, ct))
            return Result<LessonProgressResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound);

        var existing = await _repository.GetByUserAndLessonAsync(userId, lessonId, ct);
        if (existing is not null)
          
            return Result<LessonProgressResponse>.Success(new LessonProgressResponse(
                lessonId, existing.UpdatedAt, await DescribeRewardsAsync(userId, lessonId, ct)));

        var progress = new LearningProgress
        {
            UserId = userId,
            LessonId = lessonId,
            UpdatedAt = DateTime.UtcNow
        };

        await _repository.AddAsync(progress, ct);

        try
        {
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Either the LessonId violates the FK constraint, or a concurrent request won a race
            // condition against the unique constraint at save time.
            return Result<LessonProgressResponse>.Failure("الدرس غير موجود");
        }

        // On university tracks, this lesson may be the final one in a complete source, finishing
        // the entire chapter. Record chapter completion before rewards so the post-lesson screen
        // sees the next chapter unlocked immediately.
        await TryCompleteChapterAsync(userId, lessonId, ct);

        // Rewards are evaluated after completion is persisted: Sparks and streaks mean nothing
        // if the lesson itself failed to save, whereas reward failures must never fail the request.
        var rewards = await GrantLessonRewardAsync(userId, lessonId, ct);

        return Result<LessonProgressResponse>.Success(
            new LessonProgressResponse(lessonId, progress.UpdatedAt, rewards));
    }

    /// <summary>
    /// لو الدرس ده كمّل مصدر كامل من مصادر الشابتر، الشابتر بيتسجّل إنه خلص.
    ///
    /// ليه ده مهم: المصادر التلاتة (كتاب، سكشن، محاضرة) نفس المادة، فاللي خلّص واحد
    /// منهم خلّص الشابتر. من غير الصف ده كان لازم يعدّي التلاتة عشان يفتح الشابتر
    /// اللي بعده - يعني يدرس نفس الحاجة تلات مرات.
    ///
    /// مابيفشّلش الطلب أبدًا: الدرس اتسجّل، وده اللي المتعلم عمله فعلًا.
    /// </summary>
    private async Task TryCompleteChapterAsync(Guid userId, int lessonId, CancellationToken ct)
    {
        try
        {
            var lesson = await _lessonRepository.GetByIdAsync(lessonId, ct);

            if (lesson is null)
                return;

            var track = await ResolveTrackAsync(lesson.LevelId, ct);

            if (track?.UsesChapters != true)
                return;

            if (await _chapters.GetAsync(userId, lesson.LevelId, ct) is not null)
                return;

            var lessons = (await _lessonRepository.GetVisibleByLevelIdAsync(lesson.LevelId, userId, ct))
                .Select(ToOrder)
                .ToList();

            var completed = (await _repository.GetCompletedLessonIdsAsync(userId, ct)).ToHashSet();

            // Any one complete path — a reference, or a 007 source for older lessons —
            // completes the chapter, and the completion records which.
            var path = ChapterOrdering.FirstCompletedPath(lessons, completed);

            if (path is null)
                return;

            await _chapters.AddAsync(new ChapterCompletion
            {
                UserId = userId,
                LevelId = lesson.LevelId,
                CompletedVia = path.CompletedVia,
                ReferenceId = path.ReferenceId,
                IsSelfDeclared = false,
                CompletedAt = DateTime.UtcNow
            }, ct);

            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // The unique index prevents duplicates, so a concurrent request winning the race is harmless.
            // Any other failure is also not a reason to return an error for a lesson already saved successfully.
            _logger.LogWarning(ex,
                "Lesson {LessonId} was completed by user {UserId}, but the chapter completion it may have "
              + "earned could not be recorded.", lessonId, userId);
        }
    }

    /// <summary>
    /// Awards lesson Sparks and extends the learner's streak. The idempotency <c>ReferenceKey</c>
    /// ensures a lesson is never credited twice regardless of retries.
    /// </summary>
    private async Task<RewardOutcome> GrantLessonRewardAsync(Guid userId, int lessonId, CancellationToken ct)
    {
        try
        {
            return await _rewards.RecordActivityAsync(
                new LearningActivity(userId, LearningActivityKind.LessonCompleted, $"lesson:{lessonId}"),
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Lesson {LessonId} was completed by user {UserId}, but its rewards could not be granted.",
                lessonId, userId);

            return RewardOutcome.None;
        }
    }

    /// <summary>
    /// Issues the exact same call: since the <c>ReferenceKey</c> was already settled, the gamification
    /// module returns the current wallet balance without adding duplicate rewards.
    /// </summary>
    private Task<RewardOutcome> DescribeRewardsAsync(Guid userId, int lessonId, CancellationToken ct) =>
        GrantLessonRewardAsync(userId, lessonId, ct);

    /// <summary>
    /// Gating rule: a learner cannot unlock the next lesson until passing the quiz of the
    /// preceding lesson within the same level.
    ///
    /// Ordering comes from Content (<c>SortOrder</c> within the level), and quiz pass status comes
    /// from Assessment via <see cref="ILessonQuizGate"/> — neither module knows the other, so the
    /// rule is composed here.
    ///
    /// The first lesson in a level is always unlocked, and a preceding lesson without an active
    /// quiz counts as passed so an omitted admin quiz never deadlocks an entire course.
    /// </summary>
    public async Task<Result<LessonAccessResponse>> GetLessonAccessAsync(
        Guid userId, int lessonId, CancellationToken ct = default)
    {
        var lesson = await _lessonRepository.GetByIdAsync(lessonId, ct);

        // A draft is "not found", not "not published": answering LessonNotPublished told a
        // learner the draft existed, which is exactly what must not leak.
        if (lesson is null || !await _lessonRepository.IsVisibleAsync(lessonId, userId, ct))
            return Result<LessonAccessResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound);

        var levelAccess = await BuildLevelAccessAsync(userId, lesson.LevelId, ct);

        var access = levelAccess.FirstOrDefault(a => a.LessonId == lessonId);

        return access is null
            ? Result<LessonAccessResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound)
            : Result<LessonAccessResponse>.Success(access);
    }

    public async Task<Result<List<LessonAccessResponse>>> GetLevelAccessAsync(
        Guid userId, int levelId, CancellationToken ct = default) =>
        Result<List<LessonAccessResponse>>.Success(await BuildLevelAccessAsync(userId, levelId, ct));

    private async Task<List<LessonAccessResponse>> BuildLevelAccessAsync(
        Guid userId, int levelId, CancellationToken ct)
    {
        // Visible lessons only: a draft in the middle of a chapter must neither lock the
        // lesson after it nor be named as the one to pass first.
        var lessons = await _lessonRepository.GetVisibleByLevelIdAsync(levelId, userId, ct);

        if (lessons.Count == 0)
            return [];

        var lessonIds = lessons.Select(l => l.Id).ToList();

        var completed = (await _repository.GetCompletedLessonIdsAsync(userId, ct)).ToHashSet();
        var passed = await _quizGate.GetPassedLessonIdsAsync(userId, lessonIds, ct);

        var track = await ResolveTrackAsync(levelId, ct);
        var usesChapters = track?.UsesChapters == true;

        
        var levelCompletion = await _chapters.GetAsync(userId, levelId, ct);
        var chapterComplete = usesChapters && levelCompletion is not null;

        var levelLock = await ResolveLevelLockAsync(userId, levelId, track, levelCompletion is not null, ct);

        var predecessors = ChapterOrdering.Predecessors(lessons.Select(ToOrder).ToList(), usesChapters);

        var access = new List<LessonAccessResponse>(lessons.Count);

        foreach (var lesson in lessons)
        {
            predecessors.TryGetValue(lesson.Id, out var previous);

            
            var unlocked = levelLock.IsOpen
                && (chapterComplete || previous is null || passed.Contains(previous.Id));

            var reason = !levelLock.IsOpen
                ? LessonAccessReasons.PreviousLevelNotCompleted
                : unlocked
                    ? chapterComplete && previous is not null
                        ? LessonAccessReasons.ChapterAlreadyComplete
                        : LessonAccessReasons.Unlocked
                    : LessonAccessReasons.PreviousLessonQuizNotPassed;

            var blockingLesson = unlocked || !levelLock.IsOpen ? null : previous;

            access.Add(new LessonAccessResponse(
                lesson.Id,
                unlocked,
                completed.Contains(lesson.Id),
                blockingLesson?.Id,
                blockingLesson?.Title,
                null,
                reason,
                reason switch
                {
                    LessonAccessReasons.PreviousLevelNotCompleted =>
                        $"المستوى ده مقفول، لازم تخلّص \"{levelLock.PreviousLevelTitle}\" الأول عشان تفتح دروسه.",
                    LessonAccessReasons.ChapterAlreadyComplete =>
                        "خلصت الشابتر ده خلاص، فالدرس مفتوح لو عايز تراجع.",
                    LessonAccessReasons.Unlocked => "الدرس متاح، يلا نبدأ!",
                    _ => $"لازم تنجح في اختبار درس \"{previous!.Title}\" الأول عشان تفتح الدرس ده."
                }));
        }

        return access;
    }

    /// <summary>
    /// Whether the level itself is open to this learner.
    /// </summary>
    /// <remarks>
    /// A track that lets a learner declare a chapter complete makes its padlock advisory:
    /// they can skip the level themselves, so blocking its lessons first gains nothing.
    /// Every other track enforces the order, which is what the chapters map already shows.
    /// A level that is already complete stays open, so review is never locked out.
    ///
    /// The order is read the way <c>ChapterService</c> reads it for the map - only levels that
    /// count as a chapter (a published lesson, or a completion this learner already has) take
    /// part - so an empty level cannot lock the one after it and the two screens cannot disagree.
    /// </remarks>
    private async Task<LevelLock> ResolveLevelLockAsync(
        Guid userId, int levelId, Track? track, bool levelCompleted, CancellationToken ct)
    {
        if (track is null || track.AllowsSelfDeclaredSkip || levelCompleted)
            return LevelLock.Open;

        var levels = await _levelRepository.GetByTrackIdAsync(track.Id, ct);

        if (levels.Count <= 1)
            return LevelLock.Open;

        var levelIds = levels.Select(l => l.Id).ToList();

        var withLessons = (await _lessonRepository.GetPublishedAsync(userId, ct))
            .Select(l => l.LevelId)
            .ToHashSet();

        var completedLevels = (await _chapters.GetAsync(userId, levelIds, ct))
            .Select(c => c.LevelId)
            .ToHashSet();

        var shown = levels
            .OrderBy(l => l.Order)
            .ThenBy(l => l.Id)
            .Where(l => withLessons.Contains(l.Id) || completedLevels.Contains(l.Id))
            .ToList();

        var index = shown.FindIndex(l => l.Id == levelId);

        if (index <= 0)
            return LevelLock.Open;

        var previous = shown[index - 1];

        return completedLevels.Contains(previous.Id)
            ? LevelLock.Open
            : LevelLock.Closed(previous.Title);
    }

    /// <summary>The level's own padlock: open, or closed behind a named predecessor.</summary>
    private readonly record struct LevelLock(bool IsOpen, string? PreviousLevelTitle)
    {
        public static LevelLock Open => new(true, null);

        public static LevelLock Closed(string previousLevelTitle) => new(false, previousLevelTitle);
    }

    /// <summary>
    /// Resolves the track for a level, or <see langword="null"/> if the level does not exist
    /// or is not yet assigned to a track (legacy rows predating tracks). Called once per gate evaluation.
    /// </summary>
    private async Task<Track?> ResolveTrackAsync(int levelId, CancellationToken ct)
    {
        var level = await _levelRepository.GetByIdAsync(levelId, ct);

        return level?.TrackId is int trackId
            ? await _trackRepository.GetByIdAsync(trackId, ct)
            : null;
    }

    private static LessonOrder ToOrder(Lesson lesson) =>
        new(lesson.Id, lesson.Title, lesson.SortOrder,
            ChapterCompletionSources.NormalizeSource(lesson.ChapterSource), lesson.ReferenceId);
}
