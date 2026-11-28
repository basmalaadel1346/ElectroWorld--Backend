namespace AIIntegration.Tutoring;

/// <summary>
/// Whether the primary AI provider is worth trying right now.
///
/// <b>Why a breaker and not just a try/catch.</b> Failover alone already keeps
/// answers flowing when the primary dies — but it pays the primary's full timeout
/// first, every single time. A FastAPI service that is down for ten minutes would
/// add 45 seconds to every tutoring request in those ten minutes before the
/// direct path even starts. Learners would get answers, very slowly, which is its
/// own kind of outage.
///
/// So after a few consecutive failures the breaker opens and calls go straight to
/// the secondary. After a quiet window it lets exactly one request through to
/// probe (half-open): a success closes it, a failure re-opens it for another
/// window. Exactly one, because a thundering herd of probes against a service
/// that is still down is how a recovering service gets knocked over again.
///
/// Thread-safe and registered as a singleton — the state is per-process, which is
/// the right scope: it is a belief about the provider, and every request in this
/// process shares it. In a multi-instance deployment each instance forms its own
/// belief, which is fine and deliberately not coordinated: a shared breaker would
/// need shared state on the hot path of every AI call, and the worst case here is
/// that one instance probes a few seconds before another.
/// </summary>
public sealed class AiCircuitBreaker
{
    private readonly int _failureThreshold;
    private readonly TimeSpan _openWindow;
    private readonly TimeProvider _time;

    private int _consecutiveFailures;

    /// <summary>
    /// Timestamp the breaker opened, or <see cref="Closed"/> when it is not open.
    /// Read and written through Interlocked.
    ///
    /// The sentinel is long.MinValue rather than 0 because 0 is a legitimate
    /// timestamp: TimeProvider.GetTimestamp() is only documented to be monotonic, not
    /// to start anywhere in particular, and a provider whose clock begins at 0 would
    /// make a breaker that had just opened read as closed. Rare, silent, and exactly
    /// the kind of bug that only shows up in production.
    /// </summary>
    private long _openedAtTicks = Closed;

    /// <summary>"Not open". See <see cref="_openedAtTicks"/>.</summary>
    private const long Closed = long.MinValue;

    /// <summary>1 while a half-open probe is in flight, so only one gets through.</summary>
    private int _probeInFlight;

    public AiCircuitBreaker(int failureThreshold, TimeSpan openWindow, TimeProvider? timeProvider = null)
    {
        _failureThreshold = Math.Max(1, failureThreshold);
        _openWindow = openWindow > TimeSpan.Zero ? openWindow : TimeSpan.FromSeconds(60);
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Closed | Open | HalfOpen — for the admin status endpoint.</summary>
    public AiCircuitState State
    {
        get
        {
            var openedAt = Interlocked.Read(ref _openedAtTicks);

            if (openedAt == Closed)
                return AiCircuitState.Closed;

            return Elapsed(openedAt) >= _openWindow ? AiCircuitState.HalfOpen : AiCircuitState.Open;
        }
    }

    /// <summary>Consecutive failures since the last success. Diagnostics only.</summary>
    public int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);

    /// <summary>
    /// True when this caller should attempt the primary.
    ///
    /// Has a side effect on purpose: in the half-open state the first caller to ask
    /// claims the single probe slot, and everybody else is told no until that probe
    /// reports back. Asking the question IS taking the slot, because a
    /// check-then-act split here would let several probes through.
    /// </summary>
    public bool ShouldTry()
    {
        var openedAt = Interlocked.Read(ref _openedAtTicks);

        if (openedAt == Closed)
            return true;

        if (Elapsed(openedAt) < _openWindow)
            return false;

        // Half-open. Exactly one probe.
        return Interlocked.CompareExchange(ref _probeInFlight, 1, 0) == 0;
    }

    /// <summary>The primary answered. Forget everything and close.</summary>
    public void RecordSuccess()
    {
        Interlocked.Exchange(ref _consecutiveFailures, 0);
        Interlocked.Exchange(ref _openedAtTicks, Closed);
        Interlocked.Exchange(ref _probeInFlight, 0);
    }

    /// <summary>
    /// The primary failed. Opens at the threshold, and re-opens for a fresh window
    /// when the failure was a half-open probe — which is what stops a dead provider
    /// from being probed once per request.
    /// </summary>
    public void RecordFailure()
    {
        var failures = Interlocked.Increment(ref _consecutiveFailures);

        if (failures >= _failureThreshold)
            Interlocked.Exchange(ref _openedAtTicks, _time.GetTimestamp());

        // Released last: while it is held, nobody else can probe, so re-stamping the
        // open time before releasing it guarantees the next caller sees Open and waits
        // the full window rather than racing into another probe.
        Interlocked.Exchange(ref _probeInFlight, 0);
    }

    private TimeSpan Elapsed(long since) => _time.GetElapsedTime(since);
}

/// <summary>The three breaker states, in the usual sense.</summary>
public enum AiCircuitState
{
    /// <summary>The primary is believed healthy; every call tries it.</summary>
    Closed = 0,

    /// <summary>The primary is believed down; calls go straight to the secondary.</summary>
    Open = 1,

    /// <summary>The open window has elapsed; one call may probe the primary.</summary>
    HalfOpen = 2
}
