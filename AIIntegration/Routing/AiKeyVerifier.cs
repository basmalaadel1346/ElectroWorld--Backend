using System.Text.Json;
using System.Text.Json.Serialization;
using AIIntegration.Llm;
using Microsoft.Extensions.Logging;
using Shared.Common.Ai;
using Shared.Tutoring;
using Shared.Users;

namespace AIIntegration.Routing;

/// <summary>
/// "Does this key work?" — one tiny structured call with the learner's key, before the
/// Pro-mode screen saves it. The reply's content does not matter; that the provider
/// answered with this key and this model does.
/// </summary>
internal sealed class AiKeyVerifier : IAiKeyVerifier
{
    private static readonly Dictionary<string, JsonElement> Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
        """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"],"additionalProperties":false}""")!;

    private readonly AiPaths _paths;
    private readonly ILogger<AiKeyVerifier> _logger;

    public AiKeyVerifier(AiPaths paths, ILogger<AiKeyVerifier> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    public async Task<AiKeyCheck> VerifyAsync(string provider, string apiKey, string? model, CancellationToken cancellationToken = default)
    {
        var normalized = UserAiKeyProviders.Normalize(provider);

        if (normalized is null || string.IsNullOrWhiteSpace(apiKey))
            return new AiKeyCheck(false, null, "نوع المزوّد أو المفتاح غير صحيح", "invalid");

        var connection = _paths.ForUserKey(new UserAiKeyForTask(0, normalized, apiKey.Trim(), model));

        if (connection is null || !connection.IsConfigured)
            return new AiKeyCheck(false, null, "لازم تحدد اسم الموديل لمفتاح OpenAI", "invalid");

        try
        {
            var result = await LlmCompletion.CompleteAsync<KeyCheckOutput>(
                connection,
                new LlmCall("key-check", "Reply with {\"ok\": true}.", "This is a connectivity check.",
                    [LlmUserPart.Text("Reply with {\"ok\": true}.")], Schema, LlmEffort.Low, 64),
                verify: null, maxFixAttempts: 0, _logger, cancellationToken);

            return new AiKeyCheck(true, connection.Model, null);
        }
        catch (AiTutorServiceException ex)
        {
            var outcome = AiOutcomes.Describe(ex) ?? "failed";

            return new AiKeyCheck(false, connection.Model, outcome switch
            {
                "rejected" => "المفتاح اترفض من المزوّد — اتأكد إنه صحيح وإن حسابك مفعّل",
                "rate_limited" => "المزوّد رفض الطلب بسبب الحدود — جرّب بعد شوية",
                "timeout" => "المزوّد مردّش في الوقت المحدد — جرّب تاني",
                _ => "مقدرناش نتواصل مع المزوّد بالمفتاح ده — اتأكد من المفتاح واسم الموديل"
            }, outcome);
        }
    }

    private sealed class KeyCheckOutput
    {
        [JsonPropertyName("ok")]
        public bool Ok { get; init; }
    }
}
