using System.Collections.Concurrent;

namespace AIIntegration.Tutoring;

/// <summary>
/// The AI seams. Every path of every route has its own circuit breaker per seam —
/// keyed <c>{seam}:{path}</c> (<c>tutoring:FastApi</c>, <c>assessment-hints:Gemini</c>,
/// <c>assessment-essays:userkey:42</c>).
///
/// Per seam because the tutor, the hint endpoint and the essay endpoint are three
/// different URLs on the FastAPI path and fail independently: a shared breaker would let
/// a hint outage divert every tutoring call — paying for a failover nobody needed. Per
/// path because Gemini being down says nothing about FastAPI. Per KEY for a learner's own
/// key, because one learner's broken key must not open a breaker for everyone.
/// </summary>
public static class AiSeams
{
    /// <summary>All seven tutoring endpoints: one service, one base URL, one breaker.</summary>
    public const string Tutoring = "tutoring";

    /// <summary>Both hint tasks (after a submission, and the Hint button): one endpoint.</summary>
    public const string AssessmentHints = "assessment-hints";

    /// <summary>Essay grading: its own endpoint.</summary>
    public const string AssessmentEssays = "assessment-essays";

    public static readonly IReadOnlyList<string> All = [Tutoring, AssessmentHints, AssessmentEssays];
}

/// <summary>
/// Hands out one <see cref="AiCircuitBreaker"/> per key, created on first use with the
/// same threshold and window, and the same instance forever after. A singleton, because
/// a breaker is a belief about an upstream that every request in the process shares.
/// </summary>
public sealed class AiCircuitBreakerRegistry
{
    private readonly ConcurrentDictionary<string, AiCircuitBreaker> _breakers = new(StringComparer.Ordinal);
    private readonly int _failureThreshold;
    private readonly TimeSpan _openWindow;
    private readonly TimeProvider? _time;

    public AiCircuitBreakerRegistry(int failureThreshold, TimeSpan openWindow, TimeProvider? timeProvider = null)
    {
        _failureThreshold = failureThreshold;
        _openWindow = openWindow;
        _time = timeProvider;
    }

    public AiCircuitBreaker For(string key) =>
        _breakers.GetOrAdd(key, _ => new AiCircuitBreaker(_failureThreshold, _openWindow, _time));

    /// <summary>Every breaker created so far, by key (<c>{seam}:{path}</c>).</summary>
    public IReadOnlyList<(string Key, AiCircuitBreaker Breaker)> All() =>
        _breakers.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => (b.Key, b.Value)).ToList();
}
