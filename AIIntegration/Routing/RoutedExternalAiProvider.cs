using AIIntegration.Assessment;
using AIIntegration.Tutoring;
using AIIntegration.Verification;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Assessment.AI;
using Shared.Tutoring;
using Shared.Users;

namespace AIIntegration.Routing;

/// <summary>
/// The assessment seam's <see cref="IExternalAiProvider"/> (hints, the Hint button,
/// essay grading): the same routing as tutoring — the learner's own key for the task
/// first, then children FastAPI → Gemini, university students Gemini only.
///
/// Two things specific to this seam:
/// * every path but the last gets its own deadline (<c>Ai:Assessment:Primary*TimeoutSeconds</c>),
///   because the FastAPI client has none of its own and a hang would otherwise use up the
///   caller's whole budget;
/// * a FastAPI answer that the backend would only reject anyway — a hint that leaks the
///   answer, a grade off the scale — moves on to the next path, where the direct client's
///   verify-and-fix loop gets a chance to produce a usable one.
/// </summary>
internal sealed class RoutedExternalAiProvider : IExternalAiProvider
{
    private readonly AiRoutePlan _plan;
    private readonly IAiPathCatalog _paths;
    private readonly AiCircuitBreakerRegistry _breakers;
    private readonly AiCallerResolver _callers;
    private readonly IUserAiKeyStore _keys;
    private readonly AssessmentAiSettings _settings;
    private readonly IHintLeakCheck? _leaks;
    private readonly AiChainPolicy _hints;
    private readonly AiChainPolicy _essays;

    public RoutedExternalAiProvider(
        AiRoutePlan plan,
        IAiPathCatalog paths,
        AiCircuitBreakerRegistry breakers,
        AiCallerResolver callers,
        IUserAiKeyStore keys,
        IOptions<AiSettings> options,
        ILogger<RoutedExternalAiProvider> logger,
        IHintLeakCheck? leaks = null)
    {
        _plan = plan;
        _paths = paths;
        _breakers = breakers;
        _callers = callers;
        _keys = keys;
        _settings = options.Value.Assessment;
        _leaks = leaks;
        _hints = new AiChainPolicy(AiSeams.AssessmentHints, plan.Failover, logger);
        _essays = new AiChainPolicy(AiSeams.AssessmentEssays, plan.Failover, logger);
    }

    public bool SupportsHints => _plan.Child.Concat(_plan.University).Any(p => Client(p).SupportsHints);

    public bool SupportsEssayEvaluation => _plan.Child.Concat(_plan.University).Any(p => Client(p).SupportsEssayEvaluation);

    public async Task<GenerateHintsResponse> GenerateHintsAsync(
        GenerateHintsRequest request, CancellationToken cancellationToken = default)
    {
        var route = await RouteAsync(request.Audience, UserAiTasks.Hints, AiSeams.AssessmentHints, p => p.SupportsHints,
            _settings.UserKeyHintTimeout, cancellationToken);

        return await _hints.RunAsync(
            AiTasks.Hints, route, (p, ct) => p.GenerateHintsAsync(request, ct), cancellationToken,
            _settings.PrimaryHintTimeout,
            response => HintsUsable(response, request));
    }

    public async Task<HintResponse> RequestHintAsync(HintRequest request, CancellationToken cancellationToken = default)
    {
        var route = await RouteAsync(request.Audience, UserAiTasks.Hints, AiSeams.AssessmentHints, p => p.SupportsHints,
            _settings.UserKeyHintTimeout, cancellationToken);

        return await _hints.RunAsync(
            AiTasks.Hint, route, (p, ct) => p.RequestHintAsync(request, ct), cancellationToken,
            _settings.PrimaryHintTimeout,
            response => HintUsable(response, request));
    }

    public async Task<EssayEvaluationResponse> EvaluateEssaysAsync(
        EssayEvaluationRequest request, CancellationToken cancellationToken = default)
    {
        var route = await RouteAsync(request.Audience, UserAiTasks.EssayGrading, AiSeams.AssessmentEssays,
            p => p.SupportsEssayEvaluation, _settings.UserKeyEssayTimeout, cancellationToken);

        return await _essays.RunAsync(
            AiTasks.EssayEvaluation, route, (p, ct) => p.EvaluateEssaysAsync(request, ct), cancellationToken,
            _settings.PrimaryEssayTimeout,
            response => EssaysUsable(response, request));
    }

    private async Task<List<AiCandidate<IExternalAiProvider>>> RouteAsync(
        string? audience, string task, string seam, Func<IExternalAiProvider, bool> supports,
        TimeSpan userKeyTimeout, CancellationToken cancellationToken)
    {
        var caller = await _callers.ResolveAsync(audience, task, cancellationToken);
        var route = new List<AiCandidate<IExternalAiProvider>>();

        if (caller.UserKey is { } key && _paths.UserAssessment(key) is { } own)
        {
            route.Add(new AiCandidate<IExternalAiProvider>(
                AiProviders.UserKey, own, supports(own),
                _breakers.For($"{seam}:userkey:{key.KeyId}"),
                (ok, error) => _keys.RecordOutcomeAsync(key.KeyId, ok, AiOutcomes.Describe(error), CancellationToken.None),
                userKeyTimeout));
        }

        foreach (var provider in _plan.For(caller.Audience))
        {
            var client = Client(provider);
            route.Add(new AiCandidate<IExternalAiProvider>(provider, client, supports(client), _breakers.For($"{seam}:{provider}")));
        }

        if (!route.Any(c => c.Usable))
            throw new AiTutorServiceException($"No AI path is configured for {caller.Audience} {task}.");

        return route;
    }

    private IExternalAiProvider Client(string provider) => _paths.Assessment(provider);

    // A result the backend would only drop anyway is worth the next path's try.

    private bool HintsUsable(GenerateHintsResponse response, GenerateHintsRequest request)
    {
        foreach (var result in response.Results)
        {
            if (!string.Equals(result.Status, AiResultStatuses.Ok, StringComparison.OrdinalIgnoreCase) || result.Hint is null)
                continue;

            var item = request.Items.FirstOrDefault(i => i.QuestionId == result.QuestionId);

            if (item is null || Leaks(result.Hint, item.Options, item.Reference.CorrectOptionId, item.QuestionType))
                return false;
        }

        return true;
    }

    private bool HintUsable(HintResponse response, HintRequest request) =>
        !string.Equals(response.Status, AiResultStatuses.Ok, StringComparison.OrdinalIgnoreCase)
        || response.Hint is null
        || !Leaks(response.Hint, request.Question.Options, request.Question.CorrectAnswer?.OptionId ?? 0, request.Question.Type);

    private static bool EssaysUsable(EssayEvaluationResponse response, EssayEvaluationRequest request)
    {
        var max = request.Items.ToDictionary(i => i.ItemId, i => i.MaxPoints, StringComparer.Ordinal);

        return response.Results.All(r =>
            !string.Equals(r.Status, AiResultStatuses.Ok, StringComparison.OrdinalIgnoreCase)
            || (r.ItemId is not null && max.TryGetValue(r.ItemId, out var limit) && r.Points is int p && p >= 0 && p <= limit));
    }

    private bool Leaks(string hint, IReadOnlyList<AiOption> options, int correctId, string? type) =>
        _leaks is not null
        && AiOutputVerifiers.SingleHint(
               new ModelSingleHintOutput { Status = AiResultStatuses.Ok, Hint = hint },
               new HintRequest { Question = new HintQuestion { Options = options, Type = type ?? string.Empty,
                   CorrectAnswer = new HintCorrectAnswer { OptionId = correctId, Text = options.FirstOrDefault(o => o.OptionId == correctId)?.Text } } },
               _leaks)
           .Count > 0;
}
