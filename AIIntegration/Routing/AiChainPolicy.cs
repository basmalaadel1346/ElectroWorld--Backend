using AIIntegration.Tutoring;
using Microsoft.Extensions.Logging;

namespace AIIntegration.Routing;

/// <summary>One path of a route, ready to be tried.</summary>
/// <param name="Name">For logs and diagnostics: FastApi, Gemini, Direct, UserKey.</param>
/// <param name="Usable">Configured for this task (a FastAPI endpoint, a key …).</param>
/// <param name="Breaker">This path's breaker for this seam.</param>
/// <param name="OnOutcome">Called with success/failure — how a learner's key learns it stopped working.</param>
/// <param name="Timeout">This path's own deadline when it is not the last one; null = the call's per-attempt deadline.</param>
internal sealed record AiCandidate<TClient>(
    string Name,
    TClient Client,
    bool Usable,
    AiCircuitBreaker Breaker,
    Func<bool, Exception?, Task>? OnOutcome = null,
    TimeSpan? Timeout = null);

/// <summary>
/// Runs a call down a route: the first usable path, then the next when it fails. The
/// generalisation of the old two-path failover to any number of paths (a learner's own
/// key, FastAPI, the free model …), with the same rules:
///
/// 1. A path whose breaker is open is skipped — unless it is the last one left, because
///    "try anyway" beats "fail outright".
/// 2. A thrown exception is that path's failure: its breaker counts it, and the next
///    path is tried. Results are never failures — a refusal, a Skipped, a
///    <c>fallback_required</c> are answers, and passing them on would mean asking
///    another provider to answer what this one declined.
/// 3. Except: a result the caller's <c>verify</c> rejects (a hint that leaks the
///    answer, a grade off the scale) moves on to the next path WITHOUT counting against
///    the breaker — the path is up, its answer was just unusable. On the last path it is
///    returned as-is; the backend's own checks deal with it.
/// 4. The caller cancelling is nobody's failure: rethrown, not counted, not retried.
/// 5. Every path but the last may get its own deadline (<c>perAttemptTimeout</c>), so a
///    path that HANGS ends as a counted failure with time left for the next one, instead
///    of using up the caller's whole budget.
/// 6. Failover off = only the first usable path is ever called.
/// </summary>
internal sealed class AiChainPolicy
{
    private readonly string _seam;
    private readonly bool _failover;
    private readonly ILogger _logger;

    public AiChainPolicy(string seam, bool failover, ILogger logger)
    {
        _seam = seam;
        _failover = failover;
        _logger = logger;
    }

    public async Task<T> RunAsync<TClient, T>(
        string feature,
        IReadOnlyList<AiCandidate<TClient>> route,
        Func<TClient, CancellationToken, Task<T>> call,
        CancellationToken cancellationToken,
        TimeSpan? perAttemptTimeout = null,
        Func<T, bool>? verify = null)
    {
        var usable = route.Where(c => c.Usable).ToList();

        if (usable.Count == 0)
            throw new InvalidOperationException(
                $"No AI path is configured for {_seam} {feature}. Check IsConfigured / Supports* before calling.");

        if (!_failover)
            usable = [usable[0]];

        for (var i = 0; i < usable.Count; i++)
        {
            var candidate = usable[i];
            var isLast = i == usable.Count - 1;

            if (!isLast && !candidate.Breaker.ShouldTry())
            {
                _logger.LogDebug(
                    "The {Path} AI path's circuit is open for {Seam}; {Feature} goes to the next path.",
                    candidate.Name, _seam, feature);

                continue;
            }

            var deadline = isLast ? null : candidate.Timeout ?? perAttemptTimeout;

            using var budget = deadline is not null
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : null;

            budget?.CancelAfter(deadline!.Value);

            T result;

            try
            {
                result = await call(candidate.Client, budget?.Token ?? cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                candidate.Breaker.RecordFailure();
                await Report(candidate, false, ex);

                if (isLast)
                    throw;

                // Logged and swallowed, because the caller is about to get an answer from
                // the next path. This line is the only trace that this path is in trouble.
                _logger.LogWarning(ex,
                    "The {Path} AI path failed for {Seam} {Feature}; trying {Next}. Consecutive failures: {Failures}, circuit: {Circuit}.",
                    candidate.Name, _seam, feature, usable[i + 1].Name,
                    candidate.Breaker.ConsecutiveFailures, candidate.Breaker.State);

                continue;
            }

            candidate.Breaker.RecordSuccess();
            await Report(candidate, true, null);

            if (!isLast && verify is not null && !verify(result))
            {
                _logger.LogInformation(
                    "The {Path} AI path's answer for {Seam} {Feature} failed verification; trying {Next}.",
                    candidate.Name, _seam, feature, usable[i + 1].Name);

                continue;
            }

            return result;
        }

        // Unreachable: the last path either returns or throws.
        throw new InvalidOperationException($"No AI path answered {_seam} {feature}.");
    }

    private async Task Report<TClient>(AiCandidate<TClient> candidate, bool succeeded, Exception? error)
    {
        if (candidate.OnOutcome is null)
            return;

        try
        {
            await candidate.OnOutcome(succeeded, error);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not record the outcome of the {Path} AI path.", candidate.Name);
        }
    }
}
