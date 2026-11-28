using Microsoft.Extensions.Logging;
using Shared.Common.Abstractions;
using Shared.Common.Ai;

namespace TutoringBL.Services;

/// <summary>
/// The real <see cref="IAiSpendRecorder"/>: adds every call's tokens to an in-memory
/// running total, and hands the totals to <c>AiSpendFlushWorker</c> to write.
///
/// In memory because it is called on the hot path of every AI call. A database write
/// per call would add latency to a child's question and a failure mode to an answer
/// that has already arrived; a dictionary increment adds neither. The cost of the
/// choice is bounded and stated: a crash loses at most one flush interval of spend
/// (<c>Tutoring:AiSpendFlushSeconds</c>, 60 s by default) — acceptable for a cost
/// report, which is the only thing this feeds.
///
/// A singleton. The lock is held for a dictionary operation only; contention is
/// irrelevant next to a model call that takes seconds.
/// </summary>
public sealed class AiSpendRecorder : IAiSpendRecorder
{
    private readonly object _gate = new();
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<AiSpendRecorder> _logger;
    private readonly HashSet<string> _warnedProviders = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<AiSpendKey, AiSpendTotals> _pending = new();

    public AiSpendRecorder(IDateTimeProvider clock, ILogger<AiSpendRecorder> logger)
    {
        _clock = clock;
        _logger = logger;
    }

    public void Record(AiSpendSample sample)
    {
        try
        {
            // Dropped at the door, not sanitised. A provider outside the table's CHECK
            // constraint used to become "unknown", which the database refused on every
            // flush — and every refused flush put the batch back, so the row lived in
            // memory forever and took the rest of its batch with it.
            if (AiSpendProviders.Normalize(sample.Provider) is not { } provider)
            {
                WarnOnce(sample.Provider);
                return;
            }

            var key = new AiSpendKey(
                DateOnly.FromDateTime(_clock.UtcNow),
                provider,
                Clip(sample.Feature, 40),
                Clip(sample.Model, 80));

            var increment = new AiSpendTotals(
                Calls: 1,
                Refusals: sample.Refused ? 1 : 0,
                InputTokens: Math.Max(0, sample.InputTokens),
                OutputTokens: Math.Max(0, sample.OutputTokens),
                CacheReadTokens: Math.Max(0, sample.CacheReadTokens),
                CacheWriteTokens: Math.Max(0, sample.CacheWriteTokens));

            lock (_gate)
                _pending[key] = _pending.TryGetValue(key, out var total) ? total + increment : increment;
        }
        catch (Exception ex)
        {
            // The contract: never throws. An accounting bug must not cost an answer.
            _logger.LogWarning(ex, "Could not record an AI call's spend.");
        }
    }

    /// <summary>Takes everything recorded so far and starts a fresh total.</summary>
    public IReadOnlyList<AiSpendIncrement> Drain()
    {
        Dictionary<AiSpendKey, AiSpendTotals> drained;

        lock (_gate)
        {
            drained = _pending;
            _pending = new Dictionary<AiSpendKey, AiSpendTotals>();
        }

        return drained.Select(e => new AiSpendIncrement(e.Key, e.Value)).ToList();
    }

    /// <summary>
    /// Puts back a batch whose write failed, so the next flush retries it rather than
    /// the spend being lost to a database blip.
    /// </summary>
    public void Restore(IEnumerable<AiSpendIncrement> increments)
    {
        lock (_gate)
        {
            foreach (var increment in increments)
                _pending[increment.Key] = _pending.TryGetValue(increment.Key, out var total)
                    ? total + increment.Totals
                    : increment.Totals;
        }
    }

    /// <summary>Once per provider per process: a misnamed provider records on every call.</summary>
    private void WarnOnce(string? provider)
    {
        var name = string.IsNullOrWhiteSpace(provider) ? "(blank)" : provider.Trim();

        lock (_gate)
        {
            if (!_warnedProviders.Add(name))
                return;
        }

        _logger.LogWarning(
            "AI spend from provider '{Provider}' was dropped: it is not one of {Valid}. Fix the caller that records it.",
            name, string.Join(", ", AiSpendProviders.All));
    }

    private static string Clip(string? value, int max)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}

/// <summary>One row of the spend table: the day, the path, the feature, the model.</summary>
public readonly record struct AiSpendKey(DateOnly Day, string Provider, string Feature, string Model);

/// <summary>Running totals for one key.</summary>
public readonly record struct AiSpendTotals(
    long Calls,
    long Refusals,
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens)
{
    public static AiSpendTotals operator +(AiSpendTotals a, AiSpendTotals b) => new(
        a.Calls + b.Calls,
        a.Refusals + b.Refusals,
        a.InputTokens + b.InputTokens,
        a.OutputTokens + b.OutputTokens,
        a.CacheReadTokens + b.CacheReadTokens,
        a.CacheWriteTokens + b.CacheWriteTokens);
}

/// <summary>What one flush adds to one row.</summary>
public sealed record AiSpendIncrement(AiSpendKey Key, AiSpendTotals Totals);
