using ContentBL.DTOs;
using ContentBL.Interfaces;
using ContentDA.Entities;
using ContentDA.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Common.Results;
using Shared.Content;
using Shared.Users;

namespace ContentBL.Services;

/// <summary>
/// Chapters: a level within a university track.
///
/// A single chapter may be presented across three formats — textbook, section, and lecture —
/// representing the same material delivered in three ways. A student who completes
/// "Second-Order Transients" via lectures has completed the chapter; requiring them to also
/// finish the textbook version before unlocking the next chapter makes no sense.
///
/// Lesson-level progress alone cannot express this: it only tracks that specific lessons were
/// finished, not that the chapter as a whole is covered and the remaining sources are now
/// optional. A <see cref="ChapterCompletion"/> record establishes that state, enforced as a
/// single source of truth via a unique index on <c>(UserId, LevelId)</c>.
///
/// Additionally, a student can self-declare a chapter complete without taking a test. They
/// have likely already studied and passed the topic in their university coursework before
/// using the app — forcing them to repeat it or pass a skip exam on material they already
/// have a grade for would drive them away rather than help them study.
/// </summary>
public class ChapterService : IChapterService, IChapterProgress
{
    private readonly IChapterCompletionRepository _completions;
    private readonly ILearnerEnrollmentRepository _enrollments;
    private readonly ITrackRepository _tracks;
    private readonly ILevelRepository _levels;
    private readonly ILessonRepository _lessons;
    private readonly ILearningProgressRepository _progress;
    private readonly IReferenceRepository _references;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILearnerAccount _accounts;
    private readonly ILogger<ChapterService> _logger;

    public ChapterService(
        IChapterCompletionRepository completions,
        ILearnerEnrollmentRepository enrollments,
        ITrackRepository tracks,
        ILevelRepository levels,
        ILessonRepository lessons,
        ILearningProgressRepository progress,
        IReferenceRepository references,
        IUnitOfWork unitOfWork,
        ILearnerAccount accounts,
        ILogger<ChapterService> logger)
    {
        _references = references;
        _completions = completions;
        _enrollments = enrollments;
        _tracks = tracks;
        _levels = levels;
        _lessons = lessons;
        _progress = progress;
        _unitOfWork = unitOfWork;
        _accounts = accounts;
        _logger = logger;
    }

    // ------------------------------------------------------------------ Map of all chapters in a track, with progress and sources

    public async Task<Result<ChapterMapResponse>> GetMapAsync(
        Guid userId, int? trackId = null, CancellationToken ct = default)
    {
        Track? track;

        if (trackId is int id)
        {
            track = await _tracks.GetByIdAsync(id, ct);
        }
        else
        {
            var enrollment = await _enrollments.GetCurrentAsync(userId, ct);

            // A current enrolment of the other account type (an admin changed the type)
            // is no current track: the learner chooses again rather than being sent back.
            if (enrollment is not null
                && !LearnerTypeTransitionRules.CountsAsCurrent(
                    enrollment.IsCurrent, enrollment.LearnerType, await _accounts.GetAccountTypeAsync(userId, ct)))
                enrollment = null;

            if (enrollment is null)
                return Result<ChapterMapResponse>.Failure(
                    "لازم تختار المسار الأول من PUT /api/content/learner-type");

            track = enrollment.Track;
        }

        // A draft subject, or one in a suspended university, does not exist for a learner.
        if (track is null || !await _tracks.IsReadableByLearnersAsync(track.Id, ct))
            return Result<ChapterMapResponse>.Failure("المسار غير موجود", ResultCodes.NotFound);

        var chosenReferenceId = (await _enrollments.GetAsync(userId, track.Id, ct))?.ReferenceId;

        var levels = await _levels.GetByTrackIdAsync(track.Id, ct);

        if (levels.Count == 0)
            return Result<ChapterMapResponse>.Success(new ChapterMapResponse(
                track.Id, track.Code, track.Title, track.UsesChapters, track.AllowsSelfDeclaredSkip, [], chosenReferenceId));

        var levelIds = levels.Select(l => l.Id).ToList();

        // Three queries regardless of chapter count: visible lessons, chapter completions, and lesson completions.
        // "Visible" for this learner: an archived chapter they have not started exposes no lessons here.
        var lessonsByLevel = (await _lessons.GetPublishedAsync(userId, ct))
            .Where(l => levelIds.Contains(l.LevelId))
            .GroupBy(l => l.LevelId)
            .ToDictionary(g => g.Key, g => g.Select(ToOrder).ToList());

        var completions = (await _completions.GetAsync(userId, levelIds, ct))
            .ToDictionary(c => c.LevelId);

        var completedLessons = (await _progress.GetCompletedLessonIdsAsync(userId, ct)).ToHashSet();

        var referenceIds = lessonsByLevel.Values.SelectMany(l => l)
            .Where(l => l.ReferenceId is not null)
            .Select(l => l.ReferenceId!.Value)
            .Distinct()
            .ToList();

        var references = (await _references.GetByIdsAsync(referenceIds, ct)).ToDictionary(r => r.Id);

        var chapters = new List<ChapterResponse>(levels.Count);

        var previousCompleted = true;

        foreach (var level in levels.OrderBy(l => l.Order).ThenBy(l => l.Id))
        {
            var lessons = lessonsByLevel.TryGetValue(level.Id, out var found) ? found : [];
            completions.TryGetValue(level.Id, out var completion);

            // "A chapter is shown if it has a published lesson" — and an archived one only to
            // the learners who already started it. That second half is already in the lessons
            // above: they are this learner's view (LearnerVisibility.VisibleToLearner), so an
            // archived chapter they never started arrives with no lessons and no completion,
            // and is skipped here like an empty one. The same rule opens its lessons by id.
            if (lessons.Count == 0 && completion is null)
                continue;

            var paths = track.UsesChapters ? ChapterOrdering.PathsOf(lessons) : [];

            var sources = paths
                .Where(p => p.Source is not null)
                .Select(p =>
                {
                    var onPath = ChapterOrdering.LessonsOn(lessons, p);
                    var done = onPath.Count(l => completedLessons.Contains(l.Id));
                    return new ChapterSourceResponse(p.Source!, onPath.Count, done, done == onPath.Count);
                })
                .ToList();

            var chapterReferences = paths
                .Where(p => p.ReferenceId is int refId && references.ContainsKey(refId))
                .Select(p =>
                {
                    var reference = references[p.ReferenceId!.Value];
                    var onPath = ChapterOrdering.LessonsOn(lessons, p);
                    var done = onPath.Count(l => completedLessons.Contains(l.Id));

                    return new ChapterReferenceResponse(
                        reference.Id, reference.Title, reference.SourceType, reference.AcademicYear,
                        reference.InstructorName, reference.InstructorRole,
                        onPath.Count, done, done == onPath.Count, reference.Id == chosenReferenceId);
                })
                .ToList();

            chapters.Add(new ChapterResponse(
                LevelId: level.Id,
                Title: level.Title,
                Order: level.Order,
                IsCompleted: completion is not null,
                CompletedVia: completion?.CompletedVia,
                IsSelfDeclared: completion?.IsSelfDeclared ?? false,
                CompletedAt: completion?.CompletedAt,
                IsUnlocked: previousCompleted,
                Sources: sources,
                References: chapterReferences,
                CompletedReferenceId: completion?.ReferenceId));

            previousCompleted = completion is not null;
        }

        return Result<ChapterMapResponse>.Success(new ChapterMapResponse(
            track.Id, track.Code, track.Title, track.UsesChapters, track.AllowsSelfDeclaredSkip, chapters, chosenReferenceId));
    }

    // ------------------------------------------------------- Skipping a chapter by user decision (self-declared completion)

    public async Task<Result<ChapterCompletionResponse>> DeclareCompleteAsync(
        Guid userId, int levelId, CancellationToken ct = default)
    {
        var level = await _levels.GetByIdAsync(levelId, ct);

        // A chapter with no visible lesson (or an archived one) does not exist for a learner
        // — declaring it done would be progress on a draft.
        if (level is null || await _levels.GetVisibleByIdAsync(levelId, userId, ct) is null)
            return Result<ChapterCompletionResponse>.Failure("المستوى غير موجود", ResultCodes.NotFound);

        var track = level.TrackId is int trackId ? await _tracks.GetByIdAsync(trackId, ct) : null;

        if (track is null || !track.AllowsSelfDeclaredSkip)
            // Kids tracks are intentionally excluded: a child clicking "I already know this"
            // is not a reliable signal, and the gamified track relies on sequential progression.
            return Result<ChapterCompletionResponse>.Failure(
                "المسار ده مابيسمحش بتخطي المستويات بقرار المتعلم");

        // Must be enrolled in the track first: skipping a chapter in an unenrolled course is
        // not real progress and would create orphaned progress records.

        if (await _enrollments.GetAsync(userId, track.Id, ct) is null)
            return Result<ChapterCompletionResponse>.Failure(
                "لازم تكون مسجّل في المسار ده الأول");

        var existing = await _completions.GetAsync(userId, levelId, ct);

        if (existing is not null)
            // Already completed (by any method). Return the existing state instead of failing
            // so retried requests keep the client UI consistent.
            return Result<ChapterCompletionResponse>.Success(Describe(
                existing,
                existing.IsSelfDeclared
                    ? "الشابتر ده متعلّم عندك إنك خلصته."
                    : "الشابتر ده خلصته فعلًا."));

        var completion = new ChapterCompletion
        {
            UserId = userId,
            LevelId = levelId,
            CompletedVia = ChapterCompletionSources.SelfDeclared,
            IsSelfDeclared = true,
            CompletedAt = DateTime.UtcNow
        };

        await _completions.AddAsync(completion, ct);

        try
        {
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The unique index on (UserId, LevelId) enforces idempotency; a concurrent request
            // winning the race is not an error since the chapter is now marked complete.
            var raced = await _completions.GetAsync(userId, levelId, ct);

            return raced is null
                ? Result<ChapterCompletionResponse>.Failure("مش قادرين نسجّل تخطي الشابتر ده")
                : Result<ChapterCompletionResponse>.Success(Describe(raced, "الشابتر ده متسجّل إنك خلصته."));
        }

        _logger.LogInformation(
            "User {UserId} self-declared chapter {LevelId} on track {TrackCode} complete; unverified by design.",
            userId, levelId, track.Code);

        return Result<ChapterCompletionResponse>.Success(Describe(
            completion,
            "تمام، سجّلنا إنك خلصت الشابتر ده. تقدر تلغي ده في أي وقت."));
    }

    public async Task<Result<ChapterCompletionResponse>> RevokeSelfDeclaredAsync(
        Guid userId, int levelId, CancellationToken ct = default)
    {
        var existing = await _completions.GetAsync(userId, levelId, ct);

        if (existing is null)
            return Result<ChapterCompletionResponse>.Success(new ChapterCompletionResponse(
                levelId, false, null, false, null, "الشابتر ده مش متسجّل إنك خلصته."));

        if (!existing.IsSelfDeclared)
            // Completions earned through lessons or exams cannot be revoked; allowing revocation
            // here would wipe out legitimate learner progress in a single request.
            return Result<ChapterCompletionResponse>.Failure(
                "الشابتر ده خلصته فعلًا، مش تخطي - مش بيتلغى");

        _completions.Remove(existing);
        await _unitOfWork.SaveChangesAsync(ct);

        return Result<ChapterCompletionResponse>.Success(new ChapterCompletionResponse(
            levelId, false, null, false, null, "لغينا التخطي. الشابتر رجع مفتوح من أوله."));
    }

    // ------------------------------------------------- IChapterProgress (Shared)

    public async Task<IReadOnlySet<int>> GetCompletedChapterLevelIdsAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var completions = await _completions.GetAllAsync(userId, cancellationToken);
        return completions.Select(c => c.LevelId).ToHashSet();
    }

    public async Task<bool> RecordChapterCompletionAsync(
        Guid userId, int levelId, string completedVia, CancellationToken cancellationToken = default)
    {
        // 'reference' needs the reference that completed it, which this contract does not
        // carry; it is recorded only by the lesson path (LearningProgressService).
        if (!ChapterCompletionSources.IsKnown(completedVia)
            || string.Equals(completedVia.Trim(), ChapterCompletionSources.Reference, StringComparison.OrdinalIgnoreCase))
            // Fail fast before persistence: the column has a database check constraint, and a
            // silent failure at save time would appear as lost learner progress.
            throw new ArgumentOutOfRangeException(
                nameof(completedVia), completedVia, "Not a known chapter completion source.");

        var normalized = ChapterCompletionSources.All
            .First(v => string.Equals(v, completedVia.Trim(), StringComparison.OrdinalIgnoreCase));

        if (await _completions.GetAsync(userId, levelId, cancellationToken) is not null)
            return false;

        await _completions.AddAsync(new ChapterCompletion
        {
            UserId = userId,
            LevelId = levelId,
            CompletedVia = normalized,
            IsSelfDeclared = normalized == ChapterCompletionSources.SelfDeclared,
            CompletedAt = DateTime.UtcNow
        }, cancellationToken);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            // A concurrent request recorded it first. The chapter is complete, which satisfies the contract.
            return false;
        }
    }

    public async Task<bool> IsLevelCreditedAsync(
        Guid userId, int levelId, CancellationToken cancellationToken = default)
    {
        if (await _completions.GetAsync(userId, levelId, cancellationToken) is null)
            return false;

        var lessons = await _lessons.GetVisibleByLevelIdAsync(levelId, userId, cancellationToken);

        if (lessons.Count == 0)
            return true;

        var completed = (await _progress.GetCompletedLessonIdsAsync(userId, cancellationToken)).ToHashSet();

        return lessons.All(l => completed.Contains(l.Id));
    }

    private static ChapterCompletionResponse Describe(ChapterCompletion completion, string message) =>
        new(completion.LevelId, true, completion.CompletedVia, completion.IsSelfDeclared,
            completion.CompletedAt, message);

    private static LessonOrder ToOrder(Lesson lesson) =>
        new(lesson.Id, lesson.Title, lesson.SortOrder,
            ChapterCompletionSources.NormalizeSource(lesson.ChapterSource), lesson.ReferenceId);
}
