using ContentDA.Entities;

namespace ContentDA.Interfaces;

public interface IReferenceRepository
{
    /// <summary>The reference, only when it is linked to this subject.</summary>
    Task<Reference?> GetLinkedAsync(int trackId, int referenceId, CancellationToken ct = default);

    Task<List<Reference>> GetByIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default);
}
