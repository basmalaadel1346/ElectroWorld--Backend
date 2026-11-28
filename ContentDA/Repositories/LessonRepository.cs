using ContentDA.Context;
using ContentDA.Entities;
using ContentDA.Interfaces;
using ContentDA.Queries;
using Microsoft.EntityFrameworkCore;

namespace ContentDA.Repositories;

public class LessonRepository : ILessonRepository
{
    private readonly ContentDbContext _context;
    public LessonRepository(ContentDbContext context) => _context = context;

    public Task<List<Lesson>> GetByLevelIdAsync(int levelId, CancellationToken ct = default) =>
        _context.Lessons.Where(l => l.LevelId == levelId).OrderBy(l => l.SortOrder).ToListAsync(ct);

    public Task<Lesson?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _context.Lessons.FirstOrDefaultAsync(l => l.Id == id, ct);

    public Task<Lesson?> GetWithContentsAsync(int id, CancellationToken ct = default) =>
        _context.Lessons
            .Include(l => l.LessonContents.OrderBy(c => c.SortOrder))
            .ThenInclude(c => c.ContentType)
            .FirstOrDefaultAsync(l => l.Id == id, ct);

    public async Task<int> GetMaxSortOrderAsync(int levelId, CancellationToken ct = default)
    {
        var query = _context.Lessons.Where(l => l.LevelId == levelId);
        return await query.AnyAsync(ct) ? await query.MaxAsync(l => l.SortOrder, ct) : 0;
    }

    public async Task AddAsync(Lesson lesson, CancellationToken ct = default) =>
        await _context.Lessons.AddAsync(lesson, ct);

    public void Remove(Lesson lesson) => _context.Lessons.Remove(lesson);

    // "Published" here means VISIBLE TO THE LEARNER: published, in a subject that is not a
    // draft, in an active university, from a reference that is not a draft — and in a
    // chapter that is not archived, unless this learner started it. See
    // Queries.LearnerVisibility — a bare IsPublished filter let a suspended university's
    // lessons, or a draft reference's, reach the home feed and the placement test.
    public Task<List<Lesson>> GetPublishedAsync(Guid? learnerId, CancellationToken ct = default) =>
        _context.Lessons
            .Include(l => l.Level)
            .VisibleTo(learnerId)
            .OrderBy(l => l.Level.Order)
            .ThenBy(l => l.SortOrder)
            .ToListAsync(ct);

    public Task<List<Lesson>> GetVisibleByLevelIdAsync(int levelId, Guid? learnerId, CancellationToken ct = default) =>
        _context.Lessons
            .Where(l => l.LevelId == levelId)
            .VisibleTo(learnerId)
            .OrderBy(l => l.SortOrder)
            .ThenBy(l => l.Id)
            .ToListAsync(ct);

    public Task<Lesson?> GetVisibleWithContentsAsync(int id, Guid? learnerId, CancellationToken ct = default) =>
        _context.Lessons
            .Where(l => l.Id == id)
            .VisibleTo(learnerId)
            .Include(l => l.LessonContents.OrderBy(c => c.SortOrder))
            .ThenInclude(c => c.ContentType)
            .FirstOrDefaultAsync(ct);

    public Task<bool> IsVisibleAsync(int id, Guid? learnerId, CancellationToken ct = default) =>
        _context.Lessons.Where(l => l.Id == id).VisibleTo(learnerId).AnyAsync(ct);

    public Task<bool> IsPublishedContentAsync(int id, CancellationToken ct = default) =>
        _context.Lessons.Where(l => l.Id == id).PublishedContent().AnyAsync(ct);

    public async Task<IReadOnlyList<(int LessonId, bool Visible)>> GetLessonsShowingMediaAsync(
        string mediaUrl, Guid? learnerId, CancellationToken ct = default)
    {
        // One round trip, served by IX_LessonContents_MediaUrl (migration 018): the lessons
        // whose content blocks show this file, each with whether this learner may see it.
        var showing = _context.LessonContents
            .Where(c => c.MediaUrl == mediaUrl)
            .Select(c => c.Lesson);

        var visible = showing.VisibleTo(learnerId).Select(l => l.Id);

        var rows = await showing
            .Select(l => new { l.Id, Visible = visible.Contains(l.Id) })
            .Distinct()
            .ToListAsync(ct);

        return rows.Select(r => (r.Id, r.Visible)).ToList();
    }

    public Task<int> CountLearnersAsync(int lessonId, CancellationToken ct = default) =>
        _context.LearningProgresses.Where(p => p.LessonId == lessonId).Select(p => p.UserId).Distinct().CountAsync(ct);
}
