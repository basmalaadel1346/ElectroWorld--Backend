using ContentDA.Interfaces;
using Shared.Content;

namespace ContentBL.Services;


public class LessonAvailabilityService : ILessonAvailability, ILessonProgressWriter, ILearnerProgressReader, ILessonMaterial
{
    private readonly ILessonRepository _lessonRepository;
    private readonly ILearningProgressRepository _progressRepository;
    private readonly IUnitOfWork _unitOfWork;

    public LessonAvailabilityService(
        ILessonRepository lessonRepository,
        ILearningProgressRepository progressRepository,
        IUnitOfWork unitOfWork)
    {
        _lessonRepository = lessonRepository;
        _progressRepository = progressRepository;
        _unitOfWork = unitOfWork;
    }

    /// <summary>
    /// Returns <see langword="null"/> when the lesson does not exist; otherwise whether its content
    /// is published (<c>Queries.LearnerVisibility.PublishedContent</c>) — published, in a non-draft
    /// subject, in an active university, from a non-draft reference. The chapter's archive state
    /// is intentionally excluded here since it is learner-specific (<see cref="IsVisibleToAsync"/>),
    /// whereas this serves existence checks and the shared quiz header.
    /// </summary>
    public async Task<bool?> IsPublishedAsync(int lessonId, CancellationToken cancellationToken = default)
    {
        var lesson = await _lessonRepository.GetByIdAsync(lessonId, cancellationToken);

        if (lesson is null)
            return null;

        return await _lessonRepository.IsPublishedContentAsync(lessonId, cancellationToken);
    }

    /// <summary>
    /// Whether this learner may see the lesson (<c>Queries.LearnerVisibility</c>). Assessment gates
    /// starting a lesson's quiz on this, ensuring that hiding a lesson hides its quiz, a suspended
    /// university's quizzes stay closed, and an archived chapter's quizzes remain open only to
    /// learners who already started it.
    /// </summary>
    public Task<bool> IsVisibleToAsync(int lessonId, Guid learnerId, CancellationToken cancellationToken = default) =>
        _lessonRepository.IsVisibleAsync(lessonId, learnerId, cancellationToken);

    public async Task<IReadOnlyList<LessonSummary>> GetPublishedLessonsAsync(
        int levelId, Guid learnerId, CancellationToken cancellationToken = default)
    {
        // Lessons this learner may see, ordered by SortOrder — what Level Skip samples from,
        // and what the placement test credits. An archived chapter they never started has
        // none, so it can be neither sampled nor credited.
        var lessons = await _lessonRepository.GetVisibleByLevelIdAsync(levelId, learnerId, cancellationToken);

        return lessons
            .Select(ToSummary)
            .ToList();
    }

    public async Task<IReadOnlyList<LessonSummary>> GetPublishedLessonsAsync(
        Guid learnerId, CancellationToken cancellationToken = default)
    {
        var lessons = await _lessonRepository.GetPublishedAsync(learnerId, cancellationToken);

        return lessons
            .Select(ToSummary)
            .ToList();
    }

    /// <summary>
    /// Projects a lesson into the cross-module summary shape. <c>ChapterSource</c> is included
    /// because university track gating unlocks lessons per source; without it, callers would see
    /// nine sequential lessons instead of three parallel paths.
    ///
    /// <c>LevelTitle</c> is populated only when the navigation property is already loaded,
    /// avoiding unnecessary <c>Include</c> overhead on callers that do not need it.
    /// </summary>
    private static LessonSummary ToSummary(ContentDA.Entities.Lesson lesson) =>
        new(lesson.Id, lesson.LevelId, lesson.Title, lesson.SortOrder,
            LevelTitle: lesson.Level?.Title,
            ChapterSource: lesson.ChapterSource);

    /// <summary>
    /// Adds a completion row for every lesson that has none yet. The unique
    /// (UserId, LessonId) index is what actually prevents a duplicate, so a
    /// concurrent caller losing that race is not an error: the lesson is complete
    /// either way, which is all this method promises.
    /// </summary>
    public async Task<int> MarkLessonsCompletedAsync(
        Guid userId,
        IReadOnlyCollection<int> lessonIds,
        CancellationToken cancellationToken = default)
    {
        if (lessonIds.Count == 0)
            return 0;

        var alreadyCompleted = (await _progressRepository.GetCompletedLessonIdsAsync(userId, cancellationToken))
            .ToHashSet();

        var missing = lessonIds.Distinct().Where(id => !alreadyCompleted.Contains(id)).ToList();

        if (missing.Count == 0)
            return 0;

        var now = DateTime.UtcNow;

        foreach (var lessonId in missing)
            await _progressRepository.AddAsync(
                new ContentDA.Entities.LearningProgress
                {
                    UserId = userId,
                    LessonId = lessonId,
                    UpdatedAt = now
                },
                cancellationToken);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            // A concurrent caller inserted one of the same rows first, or a lesson
            // was deleted between the read and the write. The rows that mattered
            // are there; nothing here is worth failing a placement over.
            return 0;
        }

        return missing.Count;
    }

    public async Task<IReadOnlyList<int>> GetCompletedLessonIdsAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        await _progressRepository.GetCompletedLessonIdsAsync(userId, cancellationToken);

    //// <summary>
    /// Maps the learner's position in the curriculum: recently completed lessons (oldest first,
    /// matching the history order expected by the AI tutor) and the first uncompleted published lesson.
    /// Executes only two queries (published lessons and completed IDs) and computes the rest in
    /// memory since the home screen invokes this on every load.
    /// </summary>
    public async Task<LearnerJourney> GetJourneyAsync(
        Guid userId, int recentLessons = 5, CancellationToken cancellationToken = default)
    {
        var published = await GetPublishedLessonsAsync(userId, cancellationToken);

        if (published.Count == 0)
            return LearnerJourney.Empty;

        var completed = (await _progressRepository.GetCompletedLessonIdsAsync(userId, cancellationToken))
            .ToHashSet();

        // published is already in level order then lesson order, which is exactly
        // the order the child meets them in.
        var finished = published.Where(l => completed.Contains(l.Id)).ToList();

        var current = published.FirstOrDefault(l => !completed.Contains(l.Id));

        var levelId = current?.LevelId ?? finished.LastOrDefault()?.LevelId;

        var inLevel = levelId is int level
            ? published.Where(l => l.LevelId == level).ToList()
            : [];

        return new LearnerJourney(
            RecentLessonTitles: finished
                .Select(l => l.Title)
                .TakeLast(Math.Max(recentLessons, 0))
                .ToList(),
            CurrentLesson: current,
            CompletedCount: finished.Count,
            LessonsInCurrentLevel: inLevel.Count,
            CompletedInCurrentLevel: inLevel.Count(l => completed.Contains(l.Id)),
            // Uses the last completed lesson in this level rather than the next uncompleted one:
            // on chapter tracks, "next lesson" is not a reliable source indicator because finishing
            // the lecture path still leaves the first textbook lesson uncompleted and ordered earlier.
            CurrentChapterSource: inLevel
                .Where(l => completed.Contains(l.Id))
                .LastOrDefault(l => !string.IsNullOrWhiteSpace(l.ChapterSource))
                ?.ChapterSource);
    }

    /// <summary>
    /// Retrieves ordered lesson material (title, description, and content blocks) for modules
    /// that explain the lesson — primarily the AI tutor.
    ///
    /// Unpublished or hidden lessons return <see langword="null"/> just like missing ones,
    /// leaving nothing to explain if the learner cannot study the lesson.
    /// </summary>
    public async Task<LessonMaterial?> GetAsync(int lessonId, Guid learnerId, CancellationToken cancellationToken = default)
    {
        // Only what this learner may see is explained to them by the tutor.
        var lesson = await _lessonRepository.GetVisibleWithContentsAsync(lessonId, learnerId, cancellationToken);

        if (lesson is null)
            return null;

        var blocks = lesson.LessonContents
            .OrderBy(c => c.SortOrder)
            .Select(c => new LessonMaterialBlock(
                c.Id,
                c.ContentType?.Name ?? string.Empty,
             // Media-only blocks have no readable text and are filtered out rather than sent empty.
             string.IsNullOrWhiteSpace(c.Content) ? null : c.Content))
            .Where(b => b.Text is not null)
            .ToList();

        return new LessonMaterial(
            lesson.Id, lesson.LevelId, lesson.Title, lesson.Description, blocks);
    }
}
