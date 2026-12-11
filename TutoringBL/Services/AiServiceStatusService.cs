using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using Shared.Tutoring;
using TutoringBL.DTOs;
using TutoringBL.Interfaces;

namespace TutoringBL.Services;

/// <summary>
/// Admin: is the AI service configured and answering?
///
/// It reports booleans, the limits in force, and which of the two AI paths is
/// answering — and deliberately **not** the service's URL. An admin endpoint that echoes internal hostnames is a map of the
/// internal network one authorization mistake away from leaking, and an admin who
/// needs the URL can read the configuration they set it in.
/// </summary>
public sealed class AiServiceStatusService : IAiServiceStatusService
{
    private readonly IAiTutorClient _ai;
    private readonly IAiProviderDiagnostics _providers;
    private readonly IDateTimeProvider _clock;
    private readonly TutoringSettings _settings;

    public AiServiceStatusService(
        IAiTutorClient ai,
        IAiProviderDiagnostics providers,
        IDateTimeProvider clock,
        IOptions<TutoringSettings> settings)
    {
        _ai = ai;
        _providers = providers;
        _clock = clock;
        _settings = settings.Value;
    }

    public async Task<AiServiceStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var providers = _providers.Describe();
        var seams = _providers.DescribeSeams();
        var configured = _ai.IsConfigured;
        var answering = await _ai.IsHealthyAsync(cancellationToken);

<<<<<<< ours
        var anyPathTripped = seams.Any(seam =>
            !string.Equals(seam.CircuitState, "Closed", StringComparison.OrdinalIgnoreCase));
=======
        // A path whose last call failed is not healthy, whether or not its breaker has
        // opened yet: the breaker needs three failures first, and reporting "healthy"
        // through the first two is the same lie in a smaller dose. Configuration cannot
        // tell a working key from a rejected model, a spent quota or an unreachable host,
        // and the direct paths answer IsHealthyAsync with "is it configured" - which is
        // how this endpoint reported healthy through a total AI outage.
        // "Closed" is the shared contract's spelling (AiSeamStatus.CircuitState), not an
        // enum this layer can see.
        var anyPathFailing = seams.Any(seam =>
            seam.ConsecutiveFailures > 0
            || !string.Equals(seam.CircuitState, "Closed", StringComparison.OrdinalIgnoreCase));
>>>>>>> theirs

        return new AiServiceStatusDto
        {
            IsConfigured = configured,
<<<<<<< ours
            
            IsHealthy = configured && answering && !anyPathTripped,
=======
            // IsHealthyAsync never throws — an unreachable service is the answer to
            // "is it healthy", not an error to propagate to a dashboard.
            IsHealthy = configured && answering && !anyPathFailing,
>>>>>>> theirs
            CheckedAt = _clock.UtcNow,
            CallsPerMinute = _settings.EffectiveCallsPerMinute,
            CallsPerDay = _settings.EffectiveCallsPerDay,
            MaxConversationTurns = _settings.EffectiveMaxConversationTurns,
            
            Provider = providers.Provider,
            FailoverProvider = providers.FailoverProvider,
            CircuitState = providers.CircuitState,
            ConsecutiveFailures = providers.ConsecutiveFailures,
            Seams = seams
                .Select(seam => new AiSeamStatusDto
                {
                    Seam = seam.Seam,
                    Provider = seam.Provider,
                    FailoverProvider = seam.FailoverProvider,
                    CircuitState = seam.CircuitState,
                    ConsecutiveFailures = seam.ConsecutiveFailures
                })
                .ToList()
        };
    }
}
