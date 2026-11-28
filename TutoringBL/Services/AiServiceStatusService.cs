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

        return new AiServiceStatusDto
        {
            IsConfigured = _ai.IsConfigured,
            // IsHealthyAsync never throws — an unreachable service is the answer to
            // "is it healthy", not an error to propagate to a dashboard.
            IsHealthy = await _ai.IsHealthyAsync(cancellationToken),
            CheckedAt = _clock.UtcNow,
            CallsPerMinute = _settings.EffectiveCallsPerMinute,
            CallsPerDay = _settings.EffectiveCallsPerDay,
            MaxConversationTurns = _settings.EffectiveMaxConversationTurns,
            // The failover is designed to be invisible to learners, which means an
            // outage it is absorbing is invisible to everybody. These three fields are
            // the only place it shows.
            Provider = providers.Provider,
            FailoverProvider = providers.FailoverProvider,
            CircuitState = providers.CircuitState,
            ConsecutiveFailures = providers.ConsecutiveFailures,
            Seams = _providers.DescribeSeams()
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
