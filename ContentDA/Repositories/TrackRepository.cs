using ContentDA.Context;
using ContentDA.Entities;
using ContentDA.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ContentDA.Repositories;

public class TrackRepository : ITrackRepository
{
    private readonly ContentDbContext _context;
    public TrackRepository(ContentDbContext context) => _context = context;

    public Task<List<Track>> GetAsync(
        string? learnerType = null, bool? isActive = null, CancellationToken ct = default)
    {
        var query = _context.Tracks.AsQueryable();

        if (!string.IsNullOrWhiteSpace(learnerType))
            query = query.Where(t => t.LearnerType == learnerType);

        if (isActive.HasValue)
            query = query.Where(t => t.IsActive == isActive.Value);

        // بترتيب العرض على الشاشة، وبعدين بالـ Id عشان الترتيب يبقى ثابت لو SortOrder متساوي.
        return query.OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToListAsync(ct);
    }

    public Task<Track?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _context.Tracks.FirstOrDefaultAsync(t => t.Id == id, ct);

    public Task<bool> IsReadableByLearnersAsync(int trackId, CancellationToken ct = default) =>
        _context.Tracks.AnyAsync(t => t.Id == trackId
                                   && t.Status != ContentStatuses.Draft
                                   && (t.UniversityId == null || t.University!.Status == UniversityStatuses.Active), ct);

    public Task<Track?> GetByCodeAsync(string code, CancellationToken ct = default) =>
        _context.Tracks.FirstOrDefaultAsync(t => t.Code == code, ct);
}

public class LearnerEnrollmentRepository : ILearnerEnrollmentRepository
{
    private readonly ContentDbContext _context;
    public LearnerEnrollmentRepository(ContentDbContext context) => _context = context;

    public Task<LearnerEnrollment?> GetCurrentAsync(Guid userId, CancellationToken ct = default) =>
        _context.LearnerEnrollments
            .Include(e => e.Track)
            .FirstOrDefaultAsync(e => e.UserId == userId && e.IsCurrent, ct);

    public Task<List<LearnerEnrollment>> GetAllAsync(Guid userId, CancellationToken ct = default) =>
        _context.LearnerEnrollments
            .Include(e => e.Track)
            .Where(e => e.UserId == userId)
            .OrderByDescending(e => e.IsCurrent)
            .ThenByDescending(e => e.UpdatedAt)
            .ToListAsync(ct);

    public Task<LearnerEnrollment?> GetAsync(Guid userId, int trackId, CancellationToken ct = default) =>
        _context.LearnerEnrollments
            .Include(e => e.Track)
            .FirstOrDefaultAsync(e => e.UserId == userId && e.TrackId == trackId, ct);

    public async Task AddAsync(LearnerEnrollment enrollment, CancellationToken ct = default) =>
        await _context.LearnerEnrollments.AddAsync(enrollment, ct);
}

public class ChapterCompletionRepository : IChapterCompletionRepository
{
    private readonly ContentDbContext _context;
    public ChapterCompletionRepository(ContentDbContext context) => _context = context;

    public Task<List<ChapterCompletion>> GetAllAsync(Guid userId, CancellationToken ct = default) =>
        _context.ChapterCompletions.Where(c => c.UserId == userId).ToListAsync(ct);

    public Task<List<ChapterCompletion>> GetAsync(
        Guid userId, IReadOnlyCollection<int> levelIds, CancellationToken ct = default)
    {
        if (levelIds.Count == 0)
            return Task.FromResult(new List<ChapterCompletion>());

        return _context.ChapterCompletions
            .Where(c => c.UserId == userId && levelIds.Contains(c.LevelId))
            .ToListAsync(ct);
    }

    public Task<ChapterCompletion?> GetAsync(Guid userId, int levelId, CancellationToken ct = default) =>
        _context.ChapterCompletions
            .FirstOrDefaultAsync(c => c.UserId == userId && c.LevelId == levelId, ct);

    public async Task AddAsync(ChapterCompletion completion, CancellationToken ct = default) =>
        await _context.ChapterCompletions.AddAsync(completion, ct);

    public void Remove(ChapterCompletion completion) => _context.ChapterCompletions.Remove(completion);
}
