namespace Shared.Tutoring;

/// <summary>
/// Which AI path is in charge, and whether the failover has kicked in.
///
/// It exists because of where the answer lives. The provider choice and the circuit
/// breaker are inside AIIntegration, and the admin status endpoint is in TutoringBL —
/// which does not, and must not, reference AIIntegration. This contract is the same
/// seam <see cref="IAiTutorClient"/> uses, for the same reason.
///
/// Worth exposing at all because the dual architecture is deliberately invisible
/// from the outside: a learner whose request crossed a dead FastAPI service and was
/// answered by Claude sees nothing unusual, and that is the point. Somebody has to
/// be able to see it, or an outage that the failover is quietly absorbing would run
/// for weeks unnoticed and the bill would be the first sign.
/// </summary>
public interface IAiProviderDiagnostics
{
    /// <summary>The children's TUTORING route: its first path and what it falls back to. Never throws; costs nothing.</summary>
    AiProviderStatus Describe();

    /// <summary>
    /// Every path of every route: per seam (tutoring, assessment hints, assessment essays)
    /// and audience, each path with its own breaker, because they are different upstreams
    /// that fail independently. Never throws; costs nothing.
    /// </summary>
    IReadOnlyList<AiSeamStatus> DescribeSeams();
}

/// <param name="Seam">"{seam}:{audience}", e.g. tutoring:child or assessment-essays:university_student.</param>
/// <param name="Provider">One path of that route: FastApi | Gemini | Direct.</param>
/// <param name="FailoverProvider">The path tried after it, or null for the route's last path (or with failover off).</param>
/// <param name="CircuitState">Closed | Open | HalfOpen — this path's breaker on this seam.</param>
/// <param name="ConsecutiveFailures">This path's failures on this seam since its last success.</param>
public sealed record AiSeamStatus(
    string Seam,
    string Provider,
    string? FailoverProvider,
    string CircuitState,
    int ConsecutiveFailures);

/// <param name="Provider">The first path of the children's tutoring route: FastApi | Gemini | Direct.</param>
/// <param name="FailoverProvider">The path after it, or null when automatic failover is off or there is none.</param>
/// <param name="CircuitState">
/// Closed | Open | HalfOpen — the breaker's belief about the PRIMARY.
/// <c>Open</c> means calls are going straight to the secondary right now: the
/// primary has failed repeatedly, and this is the field that says so out loud.
/// </param>
/// <param name="ConsecutiveFailures">Primary failures since its last success.</param>
public sealed record AiProviderStatus(
    string Provider,
    string? FailoverProvider,
    string CircuitState,
    int ConsecutiveFailures)
{
    /// <summary>What to report when no diagnostics source is wired up.</summary>
    public static AiProviderStatus Unknown { get; } = new("Unknown", null, "Unknown", 0);
}
