using Microsoft.EntityFrameworkCore;
using UsersDA.Interfaces;
using UsersDA.Context;
using UsersDA.Entities;

namespace UsersDA.Repositories;

public class RefreshTokenRepository : IRefreshTokenRepository
{
    private readonly UsersDbContext _context;
    public RefreshTokenRepository(UsersDbContext context) => _context = context;

    public Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct = default) =>
        _context.RefreshTokens.FirstOrDefaultAsync(r => r.TokenHash == tokenHash, ct);

    public async Task AddAsync(RefreshToken token, CancellationToken ct = default) =>
        await _context.RefreshTokens.AddAsync(token, ct);

    /// <summary>
    /// Rotation is a compare-and-set. The UPDATE only matches while RevokedAt is still NULL, so
    /// of two refreshes holding the same token exactly one writes the successor and the other
    /// gets 0 rows. Both statements share a transaction, so a rotation can never leave the old
    /// token revoked with no successor stored behind it.
    ///
    /// ExecuteUpdate goes straight to the database and bypasses the change tracker: the row this
    /// request read still shows RevokedAt null in memory afterwards. The answer is the rows
    /// affected count, not that object.
    /// </summary>
    public async Task<bool> TryRotateAsync(Guid id, DateTime revokedAt, RefreshToken successor, CancellationToken ct = default)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(ct);

        var revoked = await _context.RefreshTokens
            .Where(r => r.Id == id && r.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, revokedAt), ct);

        if (revoked == 0)
            return false;

        await _context.RefreshTokens.AddAsync(successor, ct);
        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return true;
    }

    public Task<int> RevokeFamilyAsync(Guid familyId, DateTime revokedAt, CancellationToken ct = default) =>
        _context.RefreshTokens
            .Where(r => r.FamilyId == familyId && r.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, revokedAt), ct);
}
