using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Shared.Common.Ai;
using Shared.Tutoring;

namespace AIIntegration.Llm;

/// <summary>
/// OpenAI behind <see cref="ILlmConnection"/> — only ever with a LEARNER's own key (Pro
/// mode); the platform has no OpenAI account. Chat Completions over REST, with the
/// reply constrained by <c>response_format: json_schema</c>.
///
/// <c>strict</c> is off: OpenAI's strict mode demands that every property be required
/// and every object closed, which our provider-neutral schemas do not promise. The
/// verify-and-fix loop above checks the shape instead, as it does for every provider.
/// A <c>refusal</c> or a <c>content_filter</c> stop is a decline; everything else that
/// goes wrong throws, so the route moves on to the platform's free path.
/// </summary>
internal sealed class OpenAiConnection : ILlmConnection
{
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly Uri? _baseUrl;
    private readonly TimeSpan _timeout;
    private readonly int _maxTokens;
    private readonly IAiSpendRecorder _spend;
    private readonly ILogger _logger;

    public OpenAiConnection(
        HttpClient http,
        string apiKey,
        string model,
        Uri? baseUrl,
        TimeSpan timeout,
        int maxTokens,
        IAiSpendRecorder spend,
        ILogger logger)
    {
        _http = http;
        _apiKey = apiKey.Trim();
        Model = model;
        _baseUrl = baseUrl;
        _timeout = timeout;
        _maxTokens = maxTokens;
        _spend = spend;
        _logger = logger;
    }

    public string Provider => AiSpendProviders.UserKey;

    public string Model { get; }

    public bool IsConfigured => _apiKey.Length > 0 && _baseUrl is not null && !string.IsNullOrWhiteSpace(Model);

    public async Task<LlmReply> SendAsync(LlmCall call, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("The OpenAI key, model or base URL is missing. Check IsConfigured before calling.");

        var feature = call.Feature;
        var url = new Uri($"{_baseUrl!.ToString().TrimEnd('/')}/v1/chat/completions");

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(BuildBody(call))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_timeout);

        HttpResponseMessage response;

        try
        {
            response = await _http.SendAsync(request, budget.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogWarning("The OpenAI call for {Feature} did not finish within {Seconds}s.", feature, _timeout.TotalSeconds);
            throw new AiTutorServiceException($"The OpenAI path timed out for {feature}.", ex);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("The OpenAI call for {Feature} could not reach the API.", feature);
            throw new AiTutorServiceException($"The OpenAI path was unreachable for {feature}.", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw Failure(feature, response.StatusCode);

            JsonObject? body;

            try
            {
                body = await response.Content.ReadFromJsonAsync<JsonObject>(budget.Token);
            }
            catch (Exception ex) when (ex is JsonException or HttpRequestException or OperationCanceledException
                                       && !cancellationToken.IsCancellationRequested)
            {
                throw new AiTutorServiceException($"The OpenAI path returned an unreadable body for {feature}.", ex);
            }

            if (body is null)
                throw new AiTutorServiceException($"The OpenAI path returned an empty body for {feature}.");

            var choice = (body["choices"] as JsonArray)?.FirstOrDefault() as JsonObject;
            var message = choice?["message"] as JsonObject;
            var finish = choice?["finish_reason"]?.GetValue<string>();
            var refusal = message?["refusal"]?.GetValue<string>();

            RecordSpend(feature, body, refused: refusal is not null || finish == "content_filter");

            if (refusal is not null || finish == "content_filter")
            {
                _logger.LogInformation("The OpenAI path declined the {Feature} request.", feature);
                return LlmReply.Declined(finish == "content_filter" ? "content_filter" : "refusal");
            }

            if (finish == "length")
                throw new AiTutorServiceException($"The OpenAI path hit the output ceiling for {feature}.");

            var text = message?["content"]?.GetValue<string>();

            if (string.IsNullOrWhiteSpace(text))
                throw new AiTutorServiceException($"The OpenAI path returned no text for {feature}.");

            return LlmReply.Answer(text);
        }
    }

    private JsonObject BuildBody(LlmCall call)
    {
        var content = new JsonArray();

        foreach (var part in call.User)
        {
            switch (part)
            {
                case LlmTextPart text when !string.IsNullOrWhiteSpace(text.Value):
                    content.Add(new JsonObject { ["type"] = "text", ["text"] = text.Value });
                    break;

                case LlmImagePart image when !string.IsNullOrWhiteSpace(image.Base64):
                    content.Add(new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject { ["url"] = $"data:{image.MediaType};base64,{image.Base64}" }
                    });
                    break;
            }
        }

        if (content.Count == 0)
            throw new InvalidOperationException("A model call must carry at least one non-empty user part.");

        return new JsonObject
        {
            ["model"] = Model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = $"{call.Preamble}\n\n{call.Context}" },
                new JsonObject { ["role"] = "user", ["content"] = content }
            },
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = "reply",
                    ["strict"] = false,
                    ["schema"] = JsonSerializer.SerializeToNode(call.Schema)
                }
            },
            ["max_completion_tokens"] = Math.Max(call.MaxTokens ?? 0, _maxTokens)
        };
    }

    private AiTutorServiceException Failure(string feature, HttpStatusCode status)
    {
        var code = (int)status;

        if (status == HttpStatusCode.TooManyRequests)
            return new AiTutorServiceException($"The OpenAI path was rate limited for {feature}.");

        if (code >= 500)
            return new AiTutorServiceException($"The OpenAI path failed server-side for {feature}.");

        // A learner's key: 401 is "your key is wrong", which is theirs to fix. Logged
        // without the key, at warning — it is not a platform fault.
        _logger.LogWarning("The OpenAI call for {Feature} was rejected ({Status}).", feature, code);
        return new AiTutorServiceException($"The OpenAI path rejected the {feature} request ({code}).");
    }

    private void RecordSpend(string feature, JsonObject body, bool refused)
    {
        try
        {
            var usage = body["usage"] as JsonObject;
            var prompt = usage?["prompt_tokens"]?.GetValue<long>() ?? 0;
            var cached = usage?["prompt_tokens_details"]?["cached_tokens"]?.GetValue<long>() ?? 0;

            _spend.Record(new AiSpendSample(
                Provider: Provider,
                Feature: feature,
                Model: Model,
                Refused: refused,
                InputTokens: Math.Max(0, prompt - cached),
                OutputTokens: usage?["completion_tokens"]?.GetValue<long>() ?? 0,
                CacheReadTokens: cached,
                CacheWriteTokens: 0));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record the spend of an OpenAI call for {Feature}.", feature);
        }
    }
}
