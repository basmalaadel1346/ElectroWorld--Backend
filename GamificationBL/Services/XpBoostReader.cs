using GamificationDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Gamification;

namespace GamificationBL.Services;

public sealed class XpBoostReader : IXpBoostReader
{
    private readonly GamificationDbContext _db;
    private readonly GamificationSettings _settings;

    public XpBoostReader(GamificationDbContext db, IOptions<GamificationSettings> settings)
    {
        _db = db;
        _settings = settings.Value;
    }

    public async Task<byte> GetXpMultiplierForAttemptAsync(
        Guid userId, DateTime startedAt, DateTime submittedAt, CancellationToken cancellationToken = default)
    {
        var graceCutoff = submittedAt - _settings.EffectiveBoostFinishGrace;

        return await _db.LearnerBoosts
            .AsNoTracking()
            .Where(b => b.UserId == userId
                     && ((b.StartedAt <= startedAt && startedAt < b.ExpiresAt && b.ExpiresAt >= graceCutoff)
                         || (b.StartedAt <= submittedAt && submittedAt < b.ExpiresAt)))
            .OrderByDescending(b => b.Multiplier)
            .Select(b => (byte?)b.Multiplier)
            .FirstOrDefaultAsync(cancellationToken) ?? 1;
    }
}
