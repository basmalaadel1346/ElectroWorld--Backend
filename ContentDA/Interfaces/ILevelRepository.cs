using ContentDA.Entities;

namespace ContentDA.Interfaces;

public interface ILevelRepository
{
    Task<List<Level>> GetAllAsync(CancellationToken ct = default);

    /// <summary>مستويات مسار واحد بس، مرتبة - دي القايمة اللي المتعلم بيتحدد فيها ويتقدّم فيها.</summary>
    Task<List<Level>> GetByTrackIdAsync(int trackId, CancellationToken ct = default);
    Task<Level?> GetByIdAsync(int id, CancellationToken ct = default);

    /// <summary>أعلى قيمة Order موجودة حاليًا (0 لو مفيش مستويات خالص).</summary>
    Task<int> GetMaxOrderAsync(CancellationToken ct = default);

    Task AddAsync(Level level, CancellationToken ct = default);
    void Remove(Level level);

    /// <summary>Levels a learner may see (not archived, with a visible lesson), in order.</summary>
    /// <remarks>
    /// Archived levels only for a learner who started them. Null: the view shared by every
    /// learner (the cached level list) — no archived level at all.
    /// </remarks>
    Task<List<Level>> GetVisibleAsync(Guid? learnerId, CancellationToken ct = default);

    /// <summary>One level, or null when a learner may not see it.</summary>
    Task<Level?> GetVisibleByIdAsync(int id, Guid? learnerId, CancellationToken ct = default);

    /// <summary>The highest Order within one track (0 when it has none).</summary>
    Task<int> GetMaxOrderInTrackAsync(int trackId, CancellationToken ct = default);

    /// <summary>Learners with progress or a completion in this level — the "students started it" test.</summary>
    Task<int> CountLearnersAsync(int levelId, CancellationToken ct = default);
}
