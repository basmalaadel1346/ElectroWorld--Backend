using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shared.Assessment.AI;
using Shared.Tutoring;

namespace AIIntegration.Routing;

/// <summary>
/// Writes the resolved AI routes to the log once at start-up, and says out loud what
/// would otherwise be invisible: a route entry the audience policy dropped (e.g. the
/// FastAPI service listed for university students), and a route whose paths are all
/// unconfigured (no key, no URL) — a feature that silently stopped working.
///
/// It only logs. Refusing to start would be the wrong trade for a learning app whose AI
/// features are designed to degrade — the lessons, quizzes and games need no AI at all.
/// </summary>
internal sealed class AiRoutingStartupValidator : IHostedService
{
    private readonly AiRoutePlan _plan;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<AiRoutingStartupValidator> _logger;

    public AiRoutingStartupValidator(AiRoutePlan plan, IServiceScopeFactory scopes, ILogger<AiRoutingStartupValidator> logger)
    {
        _plan = plan;
        _scopes = scopes;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var problem in _plan.Problems)
            _logger.LogError("AI routing: {Problem}", problem);

        _logger.LogInformation(
            "AI routes — children: {Child}; university students: {University}. Automatic failover: {Failover}.",
            Describe(_plan.Child), Describe(_plan.University), _plan.Failover ? "on" : "off");

        using var scope = _scopes.CreateScope();
        var paths = scope.ServiceProvider.GetRequiredService<AiPaths>();
        var tutor = scope.ServiceProvider.GetRequiredService<IAiTutorClient>();
        var assessment = scope.ServiceProvider.GetRequiredService<IExternalAiProvider>();

        if (!paths.Gemini.IsConfigured && _plan.University.Contains(AiProviders.Gemini))
            _logger.LogWarning(
                "The free Gemini path has no key (Ai:Gemini:ApiKey or GEMINI_API_KEY): university students have no "
              + "platform AI, and children have no fallback when the FastAPI service is down.");

        if (!tutor.IsConfigured)
            _logger.LogWarning("No tutoring AI path is configured; every tutoring feature will use its own fallback.");

        if (!assessment.SupportsHints || !assessment.SupportsEssayEvaluation)
            _logger.LogWarning(
                "AI hints configured: {Hints}; AI essay grading configured: {Essays}. An unconfigured task degrades: "
              + "hints report Unavailable and essays wait for the keyword fallback at the grading deadline.",
                assessment.SupportsHints, assessment.SupportsEssayEvaluation);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static string Describe(IReadOnlyList<string> route) => route.Count == 0 ? "(none)" : string.Join(" → ", route);
}
