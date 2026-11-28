using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using AIIntegration.Llm;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Ai;
using Shared.Tutoring;

namespace AIIntegration.Claude;

/// <summary>
/// Claude behind <see cref="ILlmConnection"/>: "send a structured request, enforce the
/// deadline, read the stop reason". Parsing and verification happen above it, in
/// <see cref="LlmCompletion"/>, the same for every provider.
///
/// Both direct seams sit on top of it — the tutor (<c>DirectAiTutorClient</c>) and the
/// assessment hints and essays (<c>DirectExternalAiProvider</c>) — so there is one
/// connection pool, one key, one error mapping and one place that records what a call
/// cost. Before it existed the tutoring client owned all of this privately, which is
/// exactly why the assessment seam never got a direct path: there was nothing to share.
///
/// Rules every call inherits:
///
/// * <b>A safety refusal is a result, not an exception.</b> <c>stop_reason:
///   "refusal"</c> comes back as <see cref="LlmReply.Declined"/>. Throwing would
///   make the route try the next path — shopping for a provider willing to
///   answer what this one declined on safety grounds.
/// * <b>Every other failure throws <see cref="AiTutorServiceException"/></b> —
///   transport, 5xx, 429, a truncated body, unparseable JSON — because those are the
///   failures failing over actually fixes. (The type is named for the seam it was born
///   on; both seams use it.)
/// * <b>No payload is ever logged.</b> Prompts carry a child's words and a quiz's answer
///   key. Only feature names, model ids, token counts, stop reasons and sizes reach a log
///   line, and the API key never does.
/// </summary>
internal sealed class ClaudeConnection : ILlmConnection, IDisposable
{
    /// <summary>
    /// Used when <c>Ai:Direct:Model</c> is blank. The current Opus: the most capable
    /// model at a lower price than its predecessor, and the one these prompts are tuned
    /// against.
    /// </summary>
    public const string DefaultModel = DirectAiSettings.DefaultModel;

    private readonly DirectAiSettings _direct;
    private readonly IAiSpendRecorder _spend;
    private readonly ILogger _logger;
    private readonly string _model;

    private readonly IAnthropicClient? _client;
    private readonly HttpClient? _httpClient;
    private readonly SocketsHttpHandler? _handler;
    private readonly bool _ownsHttpClient;

    public ClaudeConnection(
        IOptions<AiSettings> options,
        IAiSpendRecorder spend,
        ILogger<ClaudeConnection> logger)
        : this(options, spend, logger, transport: null)
    {
    }

    /// <summary>
    /// Tests only: <paramref name="transport"/> replaces the network, so a test can see
    /// the exact request the SDK puts on the wire and hand back a canned response.
    /// </summary>
    internal ClaudeConnection(
        IOptions<AiSettings> options,
        IAiSpendRecorder spend,
        ILogger<ClaudeConnection> logger,
        HttpMessageHandler? transport)
    {
        _direct = options.Value.Direct;
        _spend = spend;
        _logger = logger;
        _model = string.IsNullOrWhiteSpace(_direct.Model) ? DefaultModel : _direct.Model.Trim();
        Provider = Shared.Common.Ai.AiSpendProviders.Direct;

        var apiKey = _direct.ResolveApiKey();

        if (apiKey is null)
        {
            // Not an error on its own: a deployment that only uses the FastAPI and Gemini
            // paths has no reason to hold a Claude key. It becomes a problem only if a
            // route then lists this provider, which the startup validator warns about.
            _logger.LogInformation(
                "The direct Claude path has no API key (Ai:Direct:ApiKey or ANTHROPIC_API_KEY), "
              + "so it reports itself unconfigured and will be skipped.");

            return;
        }

        // One handler and one HttpClient for the process, with a bounded connection
        // lifetime. A long-lived HttpClient over a default SocketsHttpHandler never
        // re-resolves DNS, which turns an endpoint IP change into an outage that
        // outlives the deployment that caused it; five minutes is the usual answer and
        // is what IHttpClientFactory does for its own handlers.
        _handler = transport is null
            ? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }
            : null;

        // Infinite here on purpose: every call sets its own deadline. A second timeout
        // at this level would cut a call off at an unrelated moment and report it as a
        // cancellation rather than as the budget expiring.
        _httpClient = new HttpClient(transport ?? _handler!, disposeHandler: transport is null)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _ownsHttpClient = true;

        var baseUrl = _direct.ResolveBaseUrl();

        if (baseUrl is null && !string.IsNullOrWhiteSpace(_direct.BaseUrl))
            _logger.LogError(
                "Ai:Direct:BaseUrl is set but unusable, so the SDK default endpoint is used instead. "
              + "It must be an absolute https URL (or loopback over http).");

        _client = CreateClient(apiKey, _httpClient, _direct.Timeout, _direct.EffectiveMaxRetries, baseUrl);
    }

    /// <summary>
    /// A learner's own Claude key (Pro mode). Shares the process-wide HTTP client the
    /// user-key connections use; recorded in the spend table as
    /// <see cref="Shared.Common.Ai.AiSpendProviders.UserKey"/>, at no cost to the platform.
    /// </summary>
    internal ClaudeConnection(
        string apiKey,
        string model,
        DirectAiSettings settings,
        HttpClient sharedHttpClient,
        IAiSpendRecorder spend,
        ILogger logger)
    {
        _direct = settings;
        _spend = spend;
        _logger = logger;
        _model = model;
        Provider = Shared.Common.Ai.AiSpendProviders.UserKey;
        _httpClient = sharedHttpClient;
        _ownsHttpClient = false;
        _client = CreateClient(apiKey, sharedHttpClient, settings.Timeout, maxRetries: 0, baseUrl: null);
    }

    private static IAnthropicClient CreateClient(
        string apiKey, HttpClient httpClient, TimeSpan timeout, int maxRetries, Uri? baseUrl)
    {
        IAnthropicClient client = new AnthropicClient
        {
            ApiKey = apiKey,
            HttpClient = httpClient,
            Timeout = timeout,
            // No SDK-level retries. A retry doubles the wait for a learner already
            // watching a spinner, and the routing chain is the recovery path.
            MaxRetries = maxRetries
        };

        // Applied separately because BaseUrl is init-only and non-nullable on the SDK
        // client: "use the default" is not expressible as an assignment. Leaving it
        // untouched also keeps the SDK's own ANTHROPIC_BASE_URL handling working.
        if (baseUrl is not null)
            client = client.WithOptions(o => o with { BaseUrl = baseUrl.ToString() });

        return client;
    }

    /// <inheritdoc />
    public string Provider { get; }

    /// <summary>True when a key was found.</summary>
    public bool IsConfigured => _client is not null;

    /// <summary>The model every call uses, after the blank-means-default rule.</summary>
    public string Model => _model;

    /// <summary>
    /// One model call. See the class summary for what is thrown and what is returned.
    ///
    /// The system prompt goes out as two blocks so the stable half can carry a cache
    /// breakpoint. On a short preamble the cache may fall under the model's minimum
    /// cacheable prefix and simply not engage — a missed saving, never a wrong answer.
    /// </summary>
    public async Task<LlmReply> SendAsync(LlmCall call, CancellationToken cancellationToken)
    {
        EnsureConfigured();

        var feature = call.Feature;
        var model = Model;

        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = call.MaxTokens ?? _direct.EffectiveMaxTokens,
            System = new List<TextBlockParam>
            {
                new() { Text = call.Preamble, CacheControl = new CacheControlEphemeral() },
                new() { Text = call.Context }
            },
            // Adaptive: the model decides how much to think. The answers are short but
            // the judgement in them is not — grading a child's half-right answer is the
            // part worth thinking about.
            Thinking = new ThinkingConfigAdaptive(),
            OutputConfig = new OutputConfig
            {
                Effort = call.Effort is { } effort ? ToEffort(effort) : ResolveEffort(),
                // Structured output rather than "please reply with JSON": the shape is
                // then the API's problem, not a parser's.
                Format = new JsonOutputFormat { Schema = call.Schema }
            },
            Messages = [new() { Role = Role.User, Content = BuildUserContent(call.User) }]
        };

        // The caller's token bounded by this call's budget — linked, not replaced, so a
        // learner closing the app still cancels the request.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_direct.Timeout);

        Message response;

        try
        {
            response = await _client!.Messages.Create(parameters, budget.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller went away. Not a provider failure, so it must not open a
            // circuit breaker or trigger a failover.
            throw;
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogWarning(
                "The direct Claude call for {Feature} did not finish within {Seconds}s.",
                feature, _direct.Timeout.TotalSeconds);

            throw new AiTutorServiceException($"The direct Claude path timed out for {feature}.", ex);
        }
        catch (AnthropicRateLimitException ex)
        {
            _logger.LogWarning("The direct Claude call for {Feature} was rate limited.", feature);
            throw new AiTutorServiceException($"The direct Claude path was rate limited for {feature}.", ex);
        }
        catch (Anthropic5xxException ex)
        {
            _logger.LogWarning("The direct Claude call for {Feature} failed server-side.", feature);
            throw new AiTutorServiceException($"The direct Claude path failed server-side for {feature}.", ex);
        }
        catch (Exception ex) when (ex is AnthropicUnauthorizedException or AnthropicForbiddenException)
        {
            // The key itself was refused — for a learner's key, theirs to fix. The status in
            // the message is what AiOutcomes reads to tell "rejected" from any other failure.
            var status = ex is AnthropicUnauthorizedException ? 401 : 403;
            _logger.LogWarning("The Claude call for {Feature} was refused ({Status}): check the API key.", feature, status);
            throw new AiTutorServiceException($"The {Provider} path refused the API key ({status}) for {feature}.", ex);
        }
        catch (AnthropicApiException ex)
        {
            // 400/401/403/404 land here and are ours to fix: a bad key, a model id that
            // does not exist, a schema the API refused. The message is safe to log
            // because it describes our request, not its contents.
            _logger.LogError(ex,
                "The direct Claude call for {Feature} was rejected. Check Ai:Direct:Model and the API key.",
                feature);

            throw new AiTutorServiceException($"The direct Claude path rejected the {feature} request.", ex);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("The direct Claude call for {Feature} could not reach the API.", feature);
            throw new AiTutorServiceException($"The direct Claude path was unreachable for {feature}.", ex);
        }

        // Recorded as soon as a response exists, whatever happens to it next: a refusal
        // and a truncated reply are both billed, and a cost report that only counted the
        // calls that went well would understate the bill exactly when something is wrong.
        RecordSpend(feature, model, response);

        if (response.StopReason == "refusal")
        {
            var category = response.StopDetails?.Category?.Raw().ToString();

            // A category, never the learner's text. StopDetails describes why the
            // classifier declined; it has nothing of theirs in it.
            _logger.LogInformation(
                "The direct Claude path declined the {Feature} request ({Category}).",
                feature, category ?? "unspecified");

            return LlmReply.Declined(category);
        }

        if (response.StopReason == "max_tokens")
            throw new AiTutorServiceException(
                $"The direct Claude path hit the output ceiling for {feature}; "
              + "raise Ai:Direct:MaxTokens if this recurs.");

        var text = response.Content
            .Select(b => b.Value)
            .OfType<TextBlock>()
            .Select(t => t.Text)
            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));

        if (text is null)
            throw new AiTutorServiceException($"The direct Claude path returned no text for {feature}.");

        _logger.LogDebug(
            "The direct Claude path answered {Feature}: {InputTokens} in, {OutputTokens} out, {CacheRead} cached.",
            feature, response.Usage.InputTokens, response.Usage.OutputTokens,
            response.Usage.CacheReadInputTokens);

        return LlmReply.Answer(text);
    }

    private static List<ContentBlockParam> BuildUserContent(IReadOnlyList<LlmUserPart> parts)
    {
        var content = new List<ContentBlockParam>(parts.Count);

        foreach (var part in parts)
        {
            switch (part)
            {
                case LlmTextPart text when !string.IsNullOrWhiteSpace(text.Value):
                    content.Add(new TextBlockParam { Text = text.Value });
                    break;

                case LlmImagePart image when ToImageMediaType(image.MediaType) is { } mediaType
                                              && !string.IsNullOrWhiteSpace(image.Base64):
                    content.Add(new ImageBlockParam
                    {
                        Source = new Base64ImageSource { Data = image.Base64, MediaType = mediaType }
                    });
                    break;
            }
        }

        // The API rejects an empty user turn; a call with nothing to say is a bug in
        // the caller, and failing here names it instead of surfacing as a 400.
        if (content.Count == 0)
            throw new InvalidOperationException("A Claude call must carry at least one non-empty user part.");

        return content;
    }

    /// <summary>
    /// The SDK's media type for an image, or null for one the API does not accept —
    /// which drops the image and keeps its text description, rather than failing the
    /// whole call over a picture.
    /// </summary>
    private static MediaType? ToImageMediaType(string? mediaType) => mediaType?.Trim().ToLowerInvariant() switch
    {
        "image/png" => MediaType.ImagePng,
        "image/jpeg" or "image/jpg" => MediaType.ImageJpeg,
        "image/webp" => MediaType.ImageWebP,
        "image/gif" => MediaType.ImageGif,
        _ => null
    };

    private void RecordSpend(string feature, string model, Message response)
    {
        try
        {
            var usage = response.Usage;

            _spend.Record(new AiSpendSample(
                Provider: Provider,
                Feature: feature,
                Model: model,
                Refused: response.StopReason == "refusal",
                InputTokens: usage.InputTokens,
                OutputTokens: usage.OutputTokens,
                CacheReadTokens: usage.CacheReadInputTokens ?? 0,
                CacheWriteTokens: usage.CacheCreationInputTokens ?? 0));
        }
        catch (Exception ex)
        {
            // Accounting must never cost a learner their answer.
            _logger.LogWarning(ex, "Could not record the spend of a direct Claude call for {Feature}.", feature);
        }
    }

    private void EnsureConfigured()
    {
        if (_client is null)
            throw new InvalidOperationException(
                "The direct Claude path is not configured (Ai:Direct:ApiKey or ANTHROPIC_API_KEY). "
              + "Check IsConfigured before calling.");
    }

    private static Effort ToEffort(LlmEffort effort) => effort switch
    {
        LlmEffort.Low => Effort.Low,
        LlmEffort.High => Effort.High,
        _ => Effort.Medium
    };

    private Effort ResolveEffort() => _direct.Effort?.Trim().ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "high" => Effort.High,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => Effort.Medium
    };

    public void Dispose()
    {
        if (!_ownsHttpClient)
            return;

        _httpClient?.Dispose();
        _handler?.Dispose();
    }
}
