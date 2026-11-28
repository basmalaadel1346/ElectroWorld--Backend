using AIIntegration.Tutoring;
using Microsoft.Extensions.Logging;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;
using Shared.Users;

namespace AIIntegration.Routing;

/// <summary>
/// The tutoring seam's <see cref="IAiTutorClient"/>: for every call, works out who it is
/// for and tries their route in order —
///
/// * a learner's own key first, when they mapped it to the tutor (Pro mode);
/// * then the platform route for their audience: children FastAPI → Gemini, university
///   students Gemini only (never the FastAPI service; see <see cref="AiAudiencePolicy"/>).
///
/// TutoringBL resolves <see cref="IAiTutorClient"/> and cannot tell any of this happened.
/// </summary>
internal sealed class RoutedAiTutorClient : IAiTutorClient
{
    private readonly AiRoutePlan _plan;
    private readonly IAiPathCatalog _paths;
    private readonly AiCircuitBreakerRegistry _breakers;
    private readonly AiCallerResolver _callers;
    private readonly IUserAiKeyStore _keys;
    private readonly AiChainPolicy _chain;

    public RoutedAiTutorClient(
        AiRoutePlan plan,
        IAiPathCatalog paths,
        AiCircuitBreakerRegistry breakers,
        AiCallerResolver callers,
        IUserAiKeyStore keys,
        ILogger<RoutedAiTutorClient> logger)
    {
        _plan = plan;
        _paths = paths;
        _breakers = breakers;
        _callers = callers;
        _keys = keys;
        _chain = new AiChainPolicy(AiSeams.Tutoring, plan.Failover, logger);
    }

    /// <summary>True when some route has a configured path; a call for an audience whose route has none fails as unavailable.</summary>
    public bool IsConfigured => _plan.Child.Concat(_plan.University).Any(IsUsable);

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        foreach (var provider in _plan.Child.Concat(_plan.University).Distinct())
        {
            if (!IsUsable(provider))
                continue;

            if (await _paths.Tutor(provider).IsHealthyAsync(cancellationToken))
                return true;
        }

        return false;
    }

    public Task<AiTutorResponse> AskAsync(AiTutorRequest request, CancellationToken cancellationToken = default) =>
        RunAsync("tutor", request.Audience, (c, ct) => c.AskAsync(request, ct), cancellationToken);

    public Task<AiConversationResponse> ContinueConversationAsync(
        AiConversationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync("conversation", request.Audience, (c, ct) => c.ContinueConversationAsync(request, ct), cancellationToken);

    public Task<AiCircuitHintResponse> GetCircuitHintsAsync(
        AiCircuitHintRequest request, CancellationToken cancellationToken = default) =>
        RunAsync("circuit-hints", request.Audience, (c, ct) => c.GetCircuitHintsAsync(request, ct), cancellationToken);

    public Task<AiProjectHelpResponse> GetProjectHelpAsync(
        AiProjectHelpRequest request, CancellationToken cancellationToken = default) =>
        RunAsync("project-help", request.Audience, (c, ct) => c.GetProjectHelpAsync(request, ct), cancellationToken);

    public Task<AiHomeRecommendationResponse> GetHomeRecommendationAsync(
        AiHomeRecommendationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync("home-recommendation", request.Context?.Audience, (c, ct) => c.GetHomeRecommendationAsync(request, ct), cancellationToken);

    public Task<AiGameRecommendationResponse> GetGameRecommendationAsync(
        AiGameRecommendationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync("game-recommendation", request.Context?.Audience, (c, ct) => c.GetGameRecommendationAsync(request, ct), cancellationToken);

    private async Task<T> RunAsync<T>(
        string feature,
        AiAudienceHint? audience,
        Func<IAiTutorClient, CancellationToken, Task<T>> call,
        CancellationToken cancellationToken)
    {
        var caller = await _callers.ResolveAsync(audience?.Audience, UserAiTasks.Tutor, cancellationToken);
        var route = Route(caller, cancellationToken);

        if (!route.Any(c => c.Usable))
            throw new AiTutorServiceException(
                $"No AI path is configured for {caller.Audience} tutoring ({feature}).");

        return await _chain.RunAsync(feature, route, call, cancellationToken);
    }

    private List<AiCandidate<IAiTutorClient>> Route(AiCallerRoute caller, CancellationToken cancellationToken)
    {
        var route = new List<AiCandidate<IAiTutorClient>>();

        if (caller.UserKey is { } key && _paths.UserTutor(key) is { } own)
            route.Add(new AiCandidate<IAiTutorClient>(
                AiProviders.UserKey,
                own,
                own.IsConfigured,
                // Per key: one learner's broken key must not open a breaker for anyone else.
                _breakers.For($"{AiSeams.Tutoring}:userkey:{key.KeyId}"),
                (ok, error) => _keys.RecordOutcomeAsync(key.KeyId, ok, AiOutcomes.Describe(error), CancellationToken.None)));

        foreach (var provider in _plan.For(caller.Audience))
        {
            var client = Client(provider);
            route.Add(new AiCandidate<IAiTutorClient>(
                provider, client, client.IsConfigured, _breakers.For($"{AiSeams.Tutoring}:{provider}")));
        }

        return route;
    }

    private IAiTutorClient Client(string provider) => _paths.Tutor(provider);

    private bool IsUsable(string provider) => Client(provider).IsConfigured;
}

/// <summary>What a learner's key screen says when their key failed — never the provider's raw message.</summary>
internal static class AiOutcomes
{
    public static string? Describe(Exception? error) => error switch
    {
        null => null,
        // A key the provider refused: the learner's to fix, so the screen says so.
        AiTutorServiceException e when e.Message.Contains("refused the API key")
                                     || e.Message.Contains("(401)") || e.Message.Contains("(403)") => "rejected",
        AiTutorServiceException e when e.Message.Contains("rate limited") => "rate_limited",
        AiTutorServiceException e when e.Message.Contains("timed out") => "timeout",
        AiTutorServiceException e when e.Message.Contains("unusable reply") => "unusable_reply",
        _ => "failed"
    };
}
