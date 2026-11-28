using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Ai;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;

namespace AIIntegration.Tutoring;

/// <summary>
/// The HTTP side of the tutoring AI service. One class, because the seven
/// endpoints share a base URL, an API key, a serializer and — most importantly —
/// one set of failure rules that must not drift between them.
///
/// Three things it deliberately does NOT do:
///
/// * **Interpret a fallback.** <c>fallback_required</c> is passed through
///   untouched. Deciding what to show a child is the Tutoring module's job.
/// * **Retry.** The service does not retry internally and neither does this: a
///   model call is expensive, and a child waiting on a second attempt is worse
///   off than one shown a fallback quickly. Retries, if ever wanted, belong where
///   the cost is visible.
/// * **Log payloads.** A request body here contains a child's own words. Only
///   sizes, status codes and field names ever reach a log line.
/// </summary>
internal sealed class HttpAiTutorClient : IAiTutorClient
{
    // The service is snake_case throughout, and every contract type spells its
    // own property names with [JsonPropertyName]. No naming policy is set on
    // purpose: an implicit policy would silently rename any field somebody later
    // adds without an attribute.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
        // A null optional field is simply absent; the service applies its own
        // documented defaults, which is what we want when we have nothing to say.
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private const string HealthPath = "/health";
    private const string TutorPath = "/api/tutor";
    private const string ConversationPath = "/api/tutor/conversation";
    private const string CircuitHintsPath = "/api/circuit/hints";
    private const string ProjectHelpPath = "/api/projects/help";
    private const string HomeRecommendationPath = "/api/home/recommendation";
    private const string GameRecommendationPath = "/api/games/recommendation";

    private readonly HttpClient _httpClient;
    private readonly AiSettings _settings;
    private readonly IAiSpendRecorder _spend;
    private readonly ILogger<HttpAiTutorClient> _logger;
    private readonly Uri? _baseUrl;

    public HttpAiTutorClient(
        HttpClient httpClient,
        IOptions<AiSettings> options,
        IAiSpendRecorder spend,
        ILogger<HttpAiTutorClient> logger)
    {
        _httpClient = httpClient;
        _settings = options.Value;
        _spend = spend;
        _logger = logger;
        _baseUrl = _settings.ResolveTutorBaseUrl();

        if (_baseUrl is null && !string.IsNullOrWhiteSpace(_settings.TutorBaseUrl))
            _logger.LogError(
                "Ai:TutorBaseUrl is set but unusable, so every tutoring feature is disabled. "
              + "It must be an absolute URL, and https unless it is loopback "
              + "(Ai:RequireHttpsForTutor is {RequireHttps}).",
                _settings.RequireHttpsForTutor);
    }

    public bool IsConfigured => _baseUrl is not null;

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        if (_baseUrl is null)
            return false;

        try
        {
            using var budget = Budget(_settings.HealthTimeout, cancellationToken);
            using var request = Build(HttpMethod.Get, HealthPath);
            using var response = await _httpClient.SendAsync(request, budget.Token);

            // The body's schema is empty in the service's OpenAPI, so there is
            // nothing to assert beyond the status. Building logic on an undocumented
            // body would be building on a guess.
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            // An unreachable service is the answer to "is it healthy", not an error.
            _logger.LogDebug(ex, "The AI service health check did not succeed.");
            return false;
        }
    }

    public Task<AiTutorResponse> AskAsync(
        AiTutorRequest request, CancellationToken cancellationToken = default) =>
        PostAsync<AiTutorRequest, AiTutorResponse>(
            "tutor", TutorPath, request, _settings.TutorTimeout, cancellationToken);

    public Task<AiConversationResponse> ContinueConversationAsync(
        AiConversationRequest request, CancellationToken cancellationToken = default) =>
        PostAsync<AiConversationRequest, AiConversationResponse>(
            "conversation", ConversationPath, request, _settings.TutorTimeout, cancellationToken);

    public Task<AiCircuitHintResponse> GetCircuitHintsAsync(
        AiCircuitHintRequest request, CancellationToken cancellationToken = default) =>
        PostAsync<AiCircuitHintRequest, AiCircuitHintResponse>(
            "circuit-hints", CircuitHintsPath, request, _settings.TutorTimeout, cancellationToken);

    public Task<AiProjectHelpResponse> GetProjectHelpAsync(
        AiProjectHelpRequest request, CancellationToken cancellationToken = default) =>
        PostAsync<AiProjectHelpRequest, AiProjectHelpResponse>(
            "project-help", ProjectHelpPath, request, _settings.TutorTimeout, cancellationToken);

    public Task<AiHomeRecommendationResponse> GetHomeRecommendationAsync(
        AiHomeRecommendationRequest request, CancellationToken cancellationToken = default) =>
        PostAsync<AiHomeRecommendationRequest, AiHomeRecommendationResponse>(
            "home-recommendation", HomeRecommendationPath, request, _settings.RecommendationTimeout, cancellationToken);

    public Task<AiGameRecommendationResponse> GetGameRecommendationAsync(
        AiGameRecommendationRequest request, CancellationToken cancellationToken = default) =>
        PostAsync<AiGameRecommendationRequest, AiGameRecommendationResponse>(
            "game-recommendation", GameRecommendationPath, request, _settings.RecommendationTimeout, cancellationToken);

    private async Task<TResponse> PostAsync<TRequest, TResponse>(
        string feature,
        string path,
        TRequest payload,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (_baseUrl is null)
            throw new InvalidOperationException(
                "The tutoring AI service is not configured (Ai:TutorBaseUrl). "
              + "Check IAiTutorClient.IsConfigured before calling.");

        var json = JsonSerializer.Serialize(payload, JsonOptions);

        using var budget = Budget(timeout, cancellationToken);
        using var request = Build(HttpMethod.Post, path);

        // Serialized up front so the request carries a Content-Length: some
        // gateways answer 411 to a chunked body.
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request, budget.Token);

        if (!response.IsSuccessStatusCode)
            throw await DescribeFailureAsync(path, response, json.Length, budget.Token);

        // Volume, not cost: the service does not tell us its model or its tokens. A
        // call count per feature is still what shows how traffic splits between the
        // two paths — and a failover quietly moving it all to the paid one.
        _spend.Record(new AiSpendSample(AiProviders.FastApi, feature, AiProviders.FastApi));

        return await response.Content.ReadFromJsonAsync<TResponse>(JsonOptions, budget.Token)
            ?? throw new AiTutorServiceException($"The AI service returned an empty body for {path}.");
    }

    /// <summary>
    /// Turns a non-success status into an exception whose message is useful in OUR
    /// logs and safe nowhere near a child.
    ///
    /// A 422 gets special treatment because it is the one status that is always
    /// our own fault: the schema refused what we sent. Reading FastAPI's detail
    /// out of the body names the offending field, which is the difference between
    /// a five-minute fix and an afternoon of guessing.
    /// </summary>
    private async Task<AiTutorServiceException> DescribeFailureAsync(
        string path, HttpResponseMessage response, int requestBytes, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            var detail = await TryReadValidationErrorAsync(response, cancellationToken);

            _logger.LogError(
                "The AI service rejected our {Path} request with 422 — this is a contract bug on our side, "
              + "not a learner error. Fields: {Detail}. Request body was {Bytes} bytes.",
                path, detail, requestBytes);

            return new AiTutorServiceException(
                $"The AI service rejected the {path} request as invalid ({detail}).");
        }

        _logger.LogWarning(
            "The AI service answered {StatusCode} for {Path}. Request body was {Bytes} bytes.",
            (int)response.StatusCode, path, requestBytes);

        return new AiTutorServiceException(
            $"The AI service answered {(int)response.StatusCode} for {path}.");
    }

    private async Task<string> TryReadValidationErrorAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<AiValidationError>(JsonOptions, cancellationToken);
            return error?.Describe() ?? "unparseable detail";
        }
        catch
        {
            // The body is not the documented shape. Its content is not worth
            // logging — it may echo the payload, which is a child's own words.
            return "unparseable detail";
        }
    }

    private HttpRequestMessage Build(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(_baseUrl!, path));

        if (!string.IsNullOrWhiteSpace(_settings.ApiKey))
            request.Headers.TryAddWithoutValidation(_settings.ApiKeyHeaderName, _settings.ApiKey);

        return request;
    }

    /// <summary>
    /// The caller's token, bounded by this endpoint's own deadline. Linked rather
    /// than replaced, so a child who closes the app still cancels the call.
    /// </summary>
    private static CancellationTokenSource Budget(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(timeout);
        return budget;
    }
}
