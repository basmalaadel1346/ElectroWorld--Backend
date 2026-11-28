using ContentDA.Interfaces;
using Shared.Content;

namespace ContentBL.Services;
public class LevelCatalogService : ILevelCatalog
{
    private readonly ILevelRepository _levelRepository;

    public LevelCatalogService(ILevelRepository levelRepository) => _levelRepository = levelRepository;

    public async Task<IReadOnlyList<LevelSummary>> GetLevelsInOrderAsync(
        CancellationToken cancellationToken = default)
    {
        var levels = await _levelRepository.GetAllAsync(cancellationToken);
        return levels.Select(l => new LevelSummary(l.Id, l.Title, l.Order, l.TrackId)).ToList();
    }

    /// <summary>
    /// Levels belonging to a single track — the sequence across which a learner is placed.
    ///
    /// Ordering is re-indexed <c>1..n</c> within the track: database <c>Order</c> values are global
    /// (predating tracks), so a course track might start at 17. Placement testing relies on relative
    /// position within the track rather than the raw database number.
    /// </summary>
    public async Task<IReadOnlyList<LevelSummary>> GetLevelsInOrderAsync(
        int trackId, CancellationToken cancellationToken = default)
    {
        var levels = await _levelRepository.GetByTrackIdAsync(trackId, cancellationToken);

        return levels
            .Select((l, index) => new LevelSummary(l.Id, l.Title, index + 1, l.TrackId))
            .ToList();
    }
}
