using UsersDA.Entities;

namespace UsersDA.Interfaces;

public interface IRefreshTokenRepository
{
    Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct = default);
    Task AddAsync(RefreshToken token, CancellationToken ct = default);

    /// <summary>
    /// Rotation as one step: revoke <paramref name="id"/> and store <paramref name="successor"/>,
    /// but only while the row is still unrevoked. False means another request rotated it first,
    /// and nothing was written.
    /// </summary>
    Task<bool> TryRotateAsync(Guid id, DateTime revokedAt, RefreshToken successor, CancellationToken ct = default);

    /// <summary>
    /// Revokes every token of the family that is still unrevoked, which is what a reused token
    /// costs the chain it came from. Returns how many rows were revoked.
    /// </summary>
    Task<int> RevokeFamilyAsync(Guid familyId, DateTime revokedAt, CancellationToken ct = default);
}
