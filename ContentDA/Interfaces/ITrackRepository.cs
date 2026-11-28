using ContentDA.Entities;

namespace ContentDA.Interfaces;

public interface ITrackRepository
{
    /// <summary>كل المسارات المرتبة، مع فلتر اختياري على نوع المتعلم وعلى المفعّل.</summary>
    Task<List<Track>> GetAsync(
        string? learnerType = null, bool? isActive = null, CancellationToken ct = default);

    Task<Track?> GetByIdAsync(int id, CancellationToken ct = default);

    Task<Track?> GetByCodeAsync(string code, CancellationToken ct = default);

    /// <summary>
    /// Whether learners may read this track at all: not a Draft, and its university (if it
    /// has one) Active. An Archived track stays readable — its students continue.
    /// </summary>
    Task<bool> IsReadableByLearnersAsync(int trackId, CancellationToken ct = default);
}

public interface ILearnerEnrollmentRepository
{
    /// <summary>المسار اللي المتعلم فيه حاليًا (Track متحمّل معاه)، أو null لو لسه مااختارش.</summary>
    Task<LearnerEnrollment?> GetCurrentAsync(Guid userId, CancellationToken ct = default);

    /// <summary>كل تسجيلات المتعلم، الحالي الأول.</summary>
    Task<List<LearnerEnrollment>> GetAllAsync(Guid userId, CancellationToken ct = default);

    Task<LearnerEnrollment?> GetAsync(Guid userId, int trackId, CancellationToken ct = default);

    Task AddAsync(LearnerEnrollment enrollment, CancellationToken ct = default);
}

public interface IChapterCompletionRepository
{
    /// <summary>إكمالات الشابترات للمتعلم كلها. نداء واحد، لأن البوابة محتاجة الصورة كاملة.</summary>
    Task<List<ChapterCompletion>> GetAllAsync(Guid userId, CancellationToken ct = default);

    /// <summary>إكمالات المتعلم في مستويات معيّنة بس - للمسار الحالي مثلًا.</summary>
    Task<List<ChapterCompletion>> GetAsync(
        Guid userId, IReadOnlyCollection<int> levelIds, CancellationToken ct = default);

    Task<ChapterCompletion?> GetAsync(Guid userId, int levelId, CancellationToken ct = default);

    Task AddAsync(ChapterCompletion completion, CancellationToken ct = default);

    void Remove(ChapterCompletion completion);
}
