using ContentDA.Entities;

namespace ContentDA.Interfaces;

public interface ILessonRepository
{
    Task<List<Lesson>> GetByLevelIdAsync(int levelId, CancellationToken ct = default);
    Task<Lesson?> GetByIdAsync(int id, CancellationToken ct = default);

    /// <summary>الدرس مع كل عناصر المحتوى بتاعته (Include)، مرتبة حسب SortOrder.</summary>
    Task<Lesson?> GetWithContentsAsync(int id, CancellationToken ct = default);

    /// <summary>أعلى SortOrder داخل المستوى ده (0 لو مفيش دروس خالص فيه).</summary>
    Task<int> GetMaxSortOrderAsync(int levelId, CancellationToken ct = default);

    Task AddAsync(Lesson lesson, CancellationToken ct = default);
    void Remove(Lesson lesson);

    /// <summary>الدروس المنشورة بس (IsPublished = true) مع الـ Level بتاعها (Include)،
    /// مرتبة حسب ترتيب المستوى ثم ترتيب الدرس جوه المستوى - للـ Home Feed.</summary>
    /// <remarks>
    /// Visible to THIS learner (Queries.LearnerVisibility): archived chapters they started
    /// are included. Null is the view of a learner with no history (archived chapters left out).
    /// </remarks>
    Task<List<Lesson>> GetPublishedAsync(Guid? learnerId, CancellationToken ct = default);

    /// <summary>
    /// A level's lessons that a LEARNER may see (Queries.LearnerVisibility), ordered.
    /// The admin view is <see cref="GetByLevelIdAsync"/>.
    /// </summary>
    Task<List<Lesson>> GetVisibleByLevelIdAsync(int levelId, Guid? learnerId, CancellationToken ct = default);

    /// <summary>The lesson with its contents, or null when a learner may not see it — exactly like a missing one.</summary>
    Task<Lesson?> GetVisibleWithContentsAsync(int id, Guid? learnerId, CancellationToken ct = default);

    /// <summary>True when a learner may see this lesson.</summary>
    Task<bool> IsVisibleAsync(int id, Guid? learnerId, CancellationToken ct = default);

    /// <summary>
    /// True when the lesson itself is published content (LearnerVisibility.PublishedContent),
    /// whatever its chapter's archive state — for existence checks and shared, cached reads.
    /// </summary>
    Task<bool> IsPublishedContentAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// The lessons whose content blocks show this media URL, each with whether this learner
    /// may see it. Empty when no lesson shows it (a question image, say).
    /// </summary>
    Task<IReadOnlyList<(int LessonId, bool Visible)>> GetLessonsShowingMediaAsync(
        string mediaUrl, Guid? learnerId, CancellationToken ct = default);

    /// <summary>Learners with any progress in this lesson — the "students started it" test.</summary>
    Task<int> CountLearnersAsync(int lessonId, CancellationToken ct = default);
}
