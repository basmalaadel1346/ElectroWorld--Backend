using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using TutoringDA.Context;
using TutoringDA.Entities;

namespace TutoringBL.Services;

/// <summary>
/// The call budget every AI feature is spent from.
///
/// **Why this exists.** Each AI endpoint is authenticated, accepts free text, and
/// costs money per call. That combination has one obvious abuse: a loop. There is
/// no cheaper denial-of-service against a model-backed product than a script on
/// its most expensive endpoint, and the victim is not the server — it is the bill,
/// and then every other child whose quota the provider throttles.
///
/// **How it is enforced.** A budget is CLAIMED before the call, not counted after
/// it. Counting afterwards leaves the window open: a hundred concurrent requests
/// all pass a "have you used too much?" check and all spend. Claiming first, under
/// the row's RowVersion, means a hundred concurrent requests produce one winner per
/// increment and the rest are told to wait.
///
/// **What it deliberately does not do.** It does not refund a failed call. A call
/// that reached the provider cost money whether or not the answer was usable, and a
/// guard that refunds failures is a guard an attacker can hold open by failing.
/// </summary>
public sealed class AiUsageGuard
{
    /// <summary>
    /// Retries on a lost RowVersion race before giving up. Small on purpose: the
    /// contention this sees is a handful of simultaneous taps, and a long retry
    /// loop under real contention would itself be the denial of service.
    /// </summary>
    private const int MaxConcurrencyRetries = 3;

    private readonly TutoringDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly TutoringSettings _settings;
    private readonly ILogger<AiUsageGuard> _logger;

    public AiUsageGuard(
        TutoringDbContext db,
        IDateTimeProvider clock,
        IOptions<TutoringSettings> settings,
        ILogger<AiUsageGuard> logger)
    {
        _db = db;
        _clock = clock;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>
    /// Takes one call off this learner's budget for <paramref name="feature"/>.
    ///
    /// Returns the decision rather than throwing, because "you have asked enough for
    /// now" is an ordinary answer a child should be shown kindly, not an error.
    /// </summary>
    public async Task<AiUsageDecision> TryClaimAsync(
        Guid userId, string feature, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; attempt <= MaxConcurrencyRetries; attempt++)
        {
            try
            {
                return await ClaimOnceAsync(userId, feature, cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another call of the same learner moved the counter between our read
                // and our write. Re-read and decide against the written value — which
                // is exactly the case a post-hoc count would have got wrong.
                _db.ChangeTracker.Clear();
            }
            catch (DbUpdateException ex) when (IsDuplicateCounter(ex))
            {
                // Two first-ever calls created the row at the same instant. The row
                // exists now, so a retry claims from it.
                _db.ChangeTracker.Clear();
            }
        }

        _logger.LogWarning(
            "The {Feature} budget for user {UserId} could not be claimed after {Retries} conflicts; refusing the call.",
            feature, userId, MaxConcurrencyRetries);

        // Fail CLOSED. An unclaimable budget must not become an unlimited one.
        return AiUsageDecision.Denied(AiUsageDenialReason.Contention, TimeSpan.FromSeconds(5));
    }

    private async Task<AiUsageDecision> ClaimOnceAsync(
        Guid userId, string feature, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var minute = Truncate(now, TimeSpan.FromMinutes(1));
        var day = now.Date;

        var counter = await _db.AiUsageCounters
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Feature == feature, cancellationToken);

        if (counter is null)
        {
            counter = new AiUsageCounter
            {
                UserId = userId,
                Feature = feature,
                MinuteWindowStartedAt = minute,
                DayWindowStartedAt = day,
                UpdatedAt = now
            };

            _db.AiUsageCounters.Add(counter);
        }

        // Roll the windows over in place. Doing it here, on the read side of the
        // claim, is what keeps this table one row per learner per feature instead of
        // one row per window forever.
        if (counter.MinuteWindowStartedAt != minute)
        {
            counter.MinuteWindowStartedAt = minute;
            counter.MinuteCalls = 0;
        }

        if (counter.DayWindowStartedAt != day)
        {
            counter.DayWindowStartedAt = day;
            counter.DayCalls = 0;
            counter.RefusalsToday = 0;
        }

        // Refusals first: a learner who keeps tripping the safety filter is the one
        // case where the right answer is to stop calling the provider at all.
        if (counter.RefusalsToday >= _settings.EffectiveMaxRefusalsPerDay)
            return AiUsageDecision.Denied(AiUsageDenialReason.TooManyRefusals, Until(now, day.AddDays(1)));

        if (counter.MinuteCalls >= _settings.EffectiveCallsPerMinute)
            return AiUsageDecision.Denied(AiUsageDenialReason.MinuteLimit, Until(now, minute.AddMinutes(1)));

        if (counter.DayCalls >= _settings.EffectiveCallsPerDay)
            return AiUsageDecision.Denied(AiUsageDenialReason.DayLimit, Until(now, day.AddDays(1)));

        counter.MinuteCalls++;
        counter.DayCalls++;
        counter.TotalCalls++;
        counter.UpdatedAt = now;

        await _db.SaveChangesAsync(cancellationToken);

        return AiUsageDecision.Allowed(
            _settings.EffectiveCallsPerMinute - counter.MinuteCalls,
            _settings.EffectiveCallsPerDay - counter.DayCalls);
    }

    /// <summary>
    /// Records that the service refused a request as unsafe or out of scope.
    ///
    /// Counted, never transcribed: the number is the signal worth acting on, and
    /// storing what a child tried to ask in order to detect that they tried would
    /// create a worse liability than the one it protects against.
    ///
    /// Never throws — a bookkeeping failure must not turn a handled refusal into an
    /// error the child sees.
    /// </summary>
    public async Task RecordRefusalAsync(
        Guid userId, string feature, CancellationToken cancellationToken = default)
    {
        try
        {
            var day = _clock.UtcNow.Date;

            await _db.AiUsageCounters
                .Where(c => c.UserId == userId && c.Feature == feature && c.DayWindowStartedAt == day)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(c => c.RefusalsToday, c => c.RefusalsToday + 1),
                    cancellationToken);
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogWarning(ex,
                "A {Feature} refusal for user {UserId} could not be counted.", feature, userId);
        }
    }

    /// <summary>The learner's remaining allowance, for a status screen. Reads nothing into the budget.</summary>
    public async Task<AiUsageDecision> PeekAsync(
        Guid userId, string feature, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var minute = Truncate(now, TimeSpan.FromMinutes(1));
        var day = now.Date;

        var counter = await _db.AiUsageCounters
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Feature == feature, cancellationToken);

        if (counter is null)
            return AiUsageDecision.Allowed(_settings.EffectiveCallsPerMinute, _settings.EffectiveCallsPerDay);

        // A stale window is a spent-nothing window.
        var minuteCalls = counter.MinuteWindowStartedAt == minute ? counter.MinuteCalls : 0;
        var dayCalls = counter.DayWindowStartedAt == day ? counter.DayCalls : 0;

        return AiUsageDecision.Allowed(
            Math.Max(_settings.EffectiveCallsPerMinute - minuteCalls, 0),
            Math.Max(_settings.EffectiveCallsPerDay - dayCalls, 0));
    }

    private static DateTime Truncate(DateTime value, TimeSpan resolution) =>
        new(value.Ticks - value.Ticks % resolution.Ticks, value.Kind);

    private static TimeSpan Until(DateTime now, DateTime next) =>
        next > now ? next - now : TimeSpan.FromSeconds(1);

    private static bool IsDuplicateCounter(DbUpdateException exception) =>
        exception.InnerException?.Message
            .Contains("UQ_AiUsageCounters_UserId_Feature", StringComparison.OrdinalIgnoreCase) == true;
}

/// <param name="IsAllowed">The call may proceed. One unit has already been spent.</param>
/// <param name="CallsLeftThisMinute">Remaining burst allowance after this call.</param>
/// <param name="CallsLeftToday">Remaining daily allowance after this call.</param>
/// <param name="Reason">Why it was denied. Null when allowed.</param>
/// <param name="RetryAfter">How long until the relevant window rolls over.</param>
public sealed record AiUsageDecision(
    bool IsAllowed,
    int CallsLeftThisMinute,
    int CallsLeftToday,
    AiUsageDenialReason? Reason,
    TimeSpan RetryAfter)
{
    public static AiUsageDecision Allowed(int leftThisMinute, int leftToday) =>
        new(true, Math.Max(leftThisMinute, 0), Math.Max(leftToday, 0), null, TimeSpan.Zero);

    public static AiUsageDecision Denied(AiUsageDenialReason reason, TimeSpan retryAfter) =>
        new(false, 0, 0, reason, retryAfter);
}

public enum AiUsageDenialReason
{
    /// <summary>Too many calls this minute — almost certainly not a person typing.</summary>
    MinuteLimit,

    /// <summary>The day's allowance is spent.</summary>
    DayLimit,

    /// <summary>Too many safety refusals today; the feature is closed until tomorrow.</summary>
    TooManyRefusals,

    /// <summary>The budget could not be claimed under contention. Failing closed.</summary>
    Contention
}
