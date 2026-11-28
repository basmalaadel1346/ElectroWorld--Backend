using ContentDA.Context;
using ContentDA.Entities;
using ContentDA.Interfaces;
using ContentDA.Queries;
using Microsoft.EntityFrameworkCore;

namespace ContentDA.Repositories;

public class LevelRepository : ILevelRepository
{
    private readonly ContentDbContext _context;
    public LevelRepository(ContentDbContext context) => _context = context;

    public Task<List<Level>> GetAllAsync(CancellationToken ct = default) =>
        _context.Levels.OrderBy(l => l.Order).ToListAsync(ct);

    public Task<List<Level>> GetByTrackIdAsync(int trackId, CancellationToken ct = default) =>
        _context.Levels.Where(l => l.TrackId == trackId).OrderBy(l => l.Order).ToListAsync(ct);

    public Task<Level?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _context.Levels.FirstOrDefaultAsync(l => l.Id == id, ct);

    public async Task<int> GetMaxOrderAsync(CancellationToken ct = default) =>
        await _context.Levels.AnyAsync(ct) ? await _context.Levels.MaxAsync(l => l.Order, ct) : 0;

    public async Task AddAsync(Level level, CancellationToken ct = default) =>
        await _context.Levels.AddAsync(level, ct);

    public void Remove(Level level) => _context.Levels.Remove(level);

    public Task<List<Level>> GetVisibleAsync(Guid? learnerId, CancellationToken ct = default) =>
        _context.Levels.VisibleTo(learnerId).OrderBy(l => l.Order).ThenBy(l => l.Id).ToListAsync(ct);

    public Task<Level?> GetVisibleByIdAsync(int id, Guid? learnerId, CancellationToken ct = default) =>
        _context.Levels.Where(l => l.Id == id).VisibleTo(learnerId).FirstOrDefaultAsync(ct);

    public async Task<int> GetMaxOrderInTrackAsync(int trackId, CancellationToken ct = default)
    {
        var query = _context.Levels.Where(l => l.TrackId == trackId);
        return await query.AnyAsync(ct) ? await query.MaxAsync(l => l.Order, ct) : 0;
    }

    public async Task<int> CountLearnersAsync(int levelId, CancellationToken ct = default)
    {
        var fromLessons = _context.LearningProgresses
            .Where(p => p.Lesson.LevelId == levelId)
            .Select(p => p.UserId);

        var fromChapters = _context.ChapterCompletions
            .Where(c => c.LevelId == levelId)
            .Select(c => c.UserId);

        return await fromLessons.Union(fromChapters).CountAsync(ct);
    }
}
