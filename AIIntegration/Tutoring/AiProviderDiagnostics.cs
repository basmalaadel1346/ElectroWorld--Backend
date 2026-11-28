using AIIntegration.Routing;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;

namespace AIIntegration.Tutoring;

/// <summary>
/// Reads the routes and the circuit breakers, for the admin status endpoint.
///
/// A singleton over singletons: it holds no state of its own and exists only to put
/// the facts behind a contract that TutoringBL is allowed to depend on.
/// </summary>
internal sealed class AiProviderDiagnostics : IAiProviderDiagnostics
{
    private readonly AiRoutePlan _plan;
    private readonly AiCircuitBreakerRegistry _breakers;

    public AiProviderDiagnostics(AiRoutePlan plan, AiCircuitBreakerRegistry breakers)
    {
        _plan = plan;
        _breakers = breakers;
    }

    /// <summary>The children's tutoring route: its first path, and the path it fails over to.</summary>
    public AiProviderStatus Describe()
    {
        var route = _plan.Child;

        if (route.Count == 0)
            return AiProviderStatus.Unknown;

        // State, not ShouldTry(): asking ShouldTry would CLAIM the half-open probe slot,
        // so an admin refreshing a dashboard would spend the one probe the breaker
        // allows and delay the path's actual recovery.
        var breaker = _breakers.For($"{AiSeams.Tutoring}:{route[0]}");

        return new AiProviderStatus(
            Provider: route[0],
            FailoverProvider: _plan.Failover && route.Count > 1 ? route[1] : null,
            CircuitState: breaker.State.ToString(),
            ConsecutiveFailures: breaker.ConsecutiveFailures);
    }

    /// <summary>One row per (seam, audience, path): which path, what it falls back to, and how its breaker is doing.</summary>
    public IReadOnlyList<AiSeamStatus> DescribeSeams()
    {
        var rows = new List<AiSeamStatus>();

        foreach (var seam in AiSeams.All)
        {
            foreach (var audience in AiAudiences.All)
            {
                var route = _plan.For(audience);

                for (var i = 0; i < route.Count; i++)
                {
                    var breaker = _breakers.For($"{seam}:{route[i]}");

                    rows.Add(new AiSeamStatus(
                        Seam: $"{seam}:{audience}",
                        Provider: route[i],
                        FailoverProvider: _plan.Failover && i + 1 < route.Count ? route[i + 1] : null,
                        CircuitState: breaker.State.ToString(),
                        ConsecutiveFailures: breaker.ConsecutiveFailures));
                }
            }
        }

        return rows;
    }
}
