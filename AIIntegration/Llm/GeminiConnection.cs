using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Shared.Common.Ai;
using Shared.Tutoring;

namespace AIIntegration.Llm;

internal sealed class GeminiConnection : ILlmConnection
{
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(14);

    private static readonly HashSet<string> BlockedFinishReasons = new(StringComparer.OrdinalIgnoreCase)
    {
        "SAFETY", "PROHIBITED_CONTENT", "BLOCKLIST", "SPII", "RECITATION", "IMAGE_SAFETY"
    };

    private readonly HttpClient _http;
    private readonly string? _apiKey;
    private readonly Uri? _baseUrl;
    private readonly TimeSpan _timeout;
    private readonly int _maxTokens;
    private readonly IAiSpendRecorder _spend;
    private readonly ILogger _logger;

    public GeminiConnection(
        HttpClient http,
        string? apiKey,
        string model,
        Uri? baseUrl,
        TimeSpan timeout,
        int maxTokens,
        string provider,
        IAiSpendRecorder spend,
        ILogger logger)
    {
        _http = http;
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        Model = model;
        _baseUrl = baseUrl;
        _timeout = timeout;
        _maxTokens = maxTokens;
        Provider = provider;
        _spend = spend;
        _logger = logger;
    }

    public string Provider { get; }

    public string Model { get; }

    public bool IsConfigured => _apiKey is not null && _baseUrl is not null;

    public async Task<LlmReply> SendAsync(LlmCall call, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            throw new InvalidOperationException(
                "The Gemini path is not configured (Ai:Gemini:ApiKey or GEMINI_API_KEY). Check IsConfigured before calling.");

        var feature = call.Feature;
        var url = new Uri($"{_baseUrl!.ToString().TrimEnd('/')}/v1beta/models/{Uri.EscapeDataString(Model)}:generateContent");

        var requestBody = BuildBody(call);

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_timeout);

        var retryDelays = new[] { TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1500) };

        HttpResponseMessage response = null!;

        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(requestBody)
            };
            request.Headers.Add("x-goog-api-key", _apiKey);

            using var attemptBudget = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            attemptBudget.CancelAfter(AttemptTimeout);

            var retry = false;

            try
            {
                response = await _http.SendAsync(request, attemptBudget.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException ex)
            {
                if (budget.IsCancellationRequested)
                    throw new AiTutorServiceException($"The Gemini path timed out for {feature}.", ex);

                if (attempt >= retryDelays.Length)
                {
                    _logger.LogWarning("The Gemini call for {Feature} did not finish within {Seconds}s.", feature, _timeout.TotalSeconds);
                    throw new AiTutorServiceException($"The Gemini path timed out for {feature}.", ex);
                }

                retry = true;
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning("The Gemini call for {Feature} could not reach the API.", feature);
                throw new AiTutorServiceException($"The Gemini path was unreachable for {feature}.", ex);
            }

            if (!retry
                && response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests
                && attempt < retryDelays.Length)
            {
                _logger.LogInformation(
                    "The Gemini call for {Feature} answered {Status}; retrying after {Delay}ms.",
                    feature, (int)response.StatusCode, retryDelays[attempt].TotalMilliseconds);

                retry = true;
            }

            if (!retry)
                break;

            if (response is not null)
                response.Dispose();

            response = null!;
            await Task.Delay(retryDelays[attempt], cancellationToken);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    && await KeyRefusedAsync(response, cancellationToken))
                {
                    _logger.LogWarning("The Gemini call for {Feature} was refused: the API key is not valid.", feature);
                    throw new AiTutorServiceException($"The Gemini path refused the API key ({(int)response.StatusCode}) for {feature}.");
                }

                throw Failure(feature, response.StatusCode);
            }

            JsonObject? body;

            try
            {
                body = await response.Content.ReadFromJsonAsync<JsonObject>(budget.Token);
            }
            catch (Exception ex) when (ex is JsonException or HttpRequestException or OperationCanceledException
                                       && !cancellationToken.IsCancellationRequested)
            {
                throw new AiTutorServiceException($"The Gemini path returned an unreadable body for {feature}.", ex);
            }

            if (body is null)
                throw new AiTutorServiceException($"The Gemini path returned an empty body for {feature}.");

            RecordSpend(feature, body);

            if (body["promptFeedback"]?["blockReason"]?.GetValue<string>() is { } blockReason)
            {
                _logger.LogInformation("The Gemini path declined the {Feature} request ({Reason}).", feature, blockReason);
                return LlmReply.Declined(blockReason);
            }

            var candidate = (body["candidates"] as JsonArray)?.FirstOrDefault() as JsonObject;

            if (candidate is null)
                throw new AiTutorServiceException($"The Gemini path returned no candidate for {feature}.");

            var finishReason = candidate["finishReason"]?.GetValue<string>();

            if (finishReason is not null && BlockedFinishReasons.Contains(finishReason))
            {
                _logger.LogInformation("The Gemini path declined the {Feature} request ({Reason}).", feature, finishReason);
                return LlmReply.Declined(finishReason);
            }

            if (string.Equals(finishReason, "MAX_TOKENS", StringComparison.OrdinalIgnoreCase))
                throw new AiTutorServiceException(
                    $"The Gemini path hit the output ceiling for {feature}; raise Ai:Gemini:MaxTokens if this recurs.");

            var text = string.Concat(
                ((candidate["content"]?["parts"] as JsonArray) ?? [])
                .OfType<JsonObject>()
                .Where(p => p["thought"]?.GetValue<bool>() != true)
                .Select(p => p["text"]?.GetValue<string>())
                .Where(t => t is not null));

            if (string.IsNullOrWhiteSpace(text))
                throw new AiTutorServiceException($"The Gemini path returned no text for {feature}.");

            return LlmReply.Answer(text);
        }
    }

    private JsonObject BuildBody(LlmCall call)
    {
        var parts = new JsonArray();

        foreach (var part in call.User)
        {
            switch (part)
            {
                case LlmTextPart text when !string.IsNullOrWhiteSpace(text.Value):
                    parts.Add(new JsonObject { ["text"] = text.Value });
                    break;

                case LlmImagePart image when !string.IsNullOrWhiteSpace(image.Base64):
                    parts.Add(new JsonObject
                    {
                        ["inlineData"] = new JsonObject { ["mimeType"] = image.MediaType, ["data"] = image.Base64 }
                    });
                    break;
            }
        }

        if (parts.Count == 0)
            throw new InvalidOperationException("A model call must carry at least one non-empty user part.");

        return new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = call.Preamble },
                    new JsonObject { ["text"] = call.Context }
                }
            },
            ["contents"] = new JsonArray
            {
                new JsonObject { ["role"] = "user", ["parts"] = parts }
            },
            ["generationConfig"] = new JsonObject
            {
                ["responseMimeType"] = "application/json",
                ["responseSchema"] = GeminiSchema.Convert(call.Schema),
                ["maxOutputTokens"] = Math.Max(call.MaxTokens ?? 0, _maxTokens)
            }
        };
    }

    private static async Task<bool> KeyRefusedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized)
            return true;

        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return body.Contains("API_KEY_INVALID", StringComparison.Ordinal)
                || body.Contains("API key not valid", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return false;
        }
    }

    private AiTutorServiceException Failure(string feature, HttpStatusCode status)
    {
        var code = (int)status;

        if (status == HttpStatusCode.TooManyRequests)
        {
            _logger.LogWarning("The Gemini call for {Feature} was rate limited (429).", feature);
            return new AiTutorServiceException($"The Gemini path was rate limited for {feature}.");
        }

        if (code >= 500)
        {
            _logger.LogWarning("The Gemini call for {Feature} failed server-side ({Status}).", feature, code);
            return new AiTutorServiceException($"The Gemini path failed server-side for {feature}.");
        }

        _logger.LogError(
            "The Gemini call for {Feature} was rejected ({Status}). Check Ai:Gemini:Model and the API key.",
            feature, code);

        return new AiTutorServiceException($"The Gemini path rejected the {feature} request ({code}).");
    }

    private void RecordSpend(string feature, JsonObject body)
    {
        try
        {
            var usage = body["usageMetadata"] as JsonObject;

            long Read(string name) => usage?[name]?.GetValue<long>() ?? 0;

            var prompt = Read("promptTokenCount");
            var cached = Read("cachedContentTokenCount");

            _spend.Record(new AiSpendSample(
                Provider: Provider,
                Feature: feature,
                Model: Model,
                Refused: body["promptFeedback"]?["blockReason"] is not null
                         || ((body["candidates"] as JsonArray)?.FirstOrDefault() as JsonObject)?["finishReason"]?.GetValue<string>() is { } finish
                            && BlockedFinishReasons.Contains(finish),
                InputTokens: Math.Max(0, prompt - cached),
                OutputTokens: Read("candidatesTokenCount") + Read("thoughtsTokenCount"),
                CacheReadTokens: cached,
                CacheWriteTokens: 0));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record the spend of a Gemini call for {Feature}.", feature);

        }
    }
}