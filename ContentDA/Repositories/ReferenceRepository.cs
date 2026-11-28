using ContentDA.Context;
using ContentDA.Entities;
using ContentDA.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ContentDA.Repositories;

public class ReferenceRepository : IReferenceRepository
{
    private readonly ContentDbContext _context;

    public ReferenceRepository(ContentDbContext context) => _context = context;

    public Task<Reference?> GetLinkedAsync(int trackId, int referenceId, CancellationToken ct = default) =>
        _context.References.FirstOrDefaultAsync(
            r => r.Id == referenceId && r.Subjects.Any(s => s.TrackId == trackId), ct);

    public Task<List<Reference>> GetByIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default) =>
        ids.Count == 0
            ? Task.FromResult(new List<Reference>())
            : _context.References.AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(ct);
}
