using System.Text.Json;

namespace AIIntegration.Llm;

/// <summary>How much deliberation a call is worth. Each connection maps it to its provider's knob, or ignores it.</summary>
internal enum LlmEffort
{
    Low,
    Medium,
    High
}

/// <summary>
/// One structured model call, described without any provider's types — so the code
/// that builds calls (tutoring, assessment, import) is the same whether Claude, Gemini
/// or a learner's own OpenAI key answers it.
/// </summary>
/// <param name="Feature">
/// What is being asked for — <c>tutor</c>, <c>hints</c>, <c>essay-evaluation</c>,
/// <c>ocr</c> … It names the call in every log line and is the feature column of the
/// spend table.
/// </param>
/// <param name="Preamble">The stable half of the system prompt: guardrails, task rules, audience.</param>
/// <param name="Context">The volatile half: this learner, this request.</param>
/// <param name="User">The user turn, as text and image parts in order.</param>
/// <param name="Schema">The JSON schema the reply is constrained to (the subset every provider accepts — see SchemaRules).</param>
/// <param name="Effort">Overrides the connection's default effort for this call.</param>
/// <param name="MaxTokens">Overrides the connection's default output ceiling for this call.</param>
internal sealed record LlmCall(
    string Feature,
    string Preamble,
    string Context,
    IReadOnlyList<LlmUserPart> User,
    Dictionary<string, JsonElement> Schema,
    LlmEffort? Effort = null,
    int? MaxTokens = null);

/// <summary>A piece of the user turn: text, or an image the model may look at.</summary>
internal abstract record LlmUserPart
{
    public static LlmUserPart Text(string text) => new LlmTextPart(text);

    public static LlmUserPart Image(string mediaType, string base64) => new LlmImagePart(mediaType, base64);
}

internal sealed record LlmTextPart(string Value) : LlmUserPart;

/// <param name="MediaType">image/png | image/jpeg | image/webp | image/gif.</param>
/// <param name="Base64">The bytes, base64-encoded, no data: prefix.</param>
internal sealed record LlmImagePart(string MediaType, string Base64) : LlmUserPart;

/// <summary>
/// What a provider sent back, before anyone has parsed it: the text, or a refusal.
/// Every other outcome — transport errors, 5xx, 429, timeouts, a truncated reply — is
/// an <c>AiTutorServiceException</c> from the connection, because those are the
/// failures that trying another provider actually fixes.
/// </summary>
internal sealed record LlmReply(string? Text, bool Refused, string? RefusalCategory)
{
    public static LlmReply Answer(string text) => new(text, false, null);

    public static LlmReply Declined(string? category) => new(null, true, category);
}

/// <summary>
/// A call's outcome after parsing and verification: an answer, or a refusal. A refusal
/// is neither an error nor an exception — it is the third thing that can happen, and
/// every seam decides for itself what it means (a tutoring fallback, a skipped hint, a
/// declined essay).
/// </summary>
internal readonly struct LlmResult<T> where T : class
{
    private LlmResult(T? value, bool refused, string? refusalCategory)
    {
        Value = value;
        Refused = refused;
        RefusalCategory = refusalCategory;
    }

    public T? Value { get; }

    public bool Refused { get; }

    /// <summary>The classifier's category, never the learner's text. Logs only.</summary>
    public string? RefusalCategory { get; }

    public static LlmResult<T> Declined(string? category) => new(null, refused: true, category);

    public static LlmResult<T> Answered(T value) => new(value, refused: false, null);
}

/// <summary>
/// One model, reached one way: Claude with the platform key, Gemini with the platform
/// key, or any of them with a learner's own key. Implementations own the HTTP, the
/// deadline, the error mapping and the spend record; they never parse the reply.
/// </summary>
internal interface ILlmConnection
{
    /// <summary>The spend table's provider column — one of <c>AiSpendProviders</c>.</summary>
    string Provider { get; }

    /// <summary>The model id every call uses.</summary>
    string Model { get; }

    /// <summary>True when the connection has a key and can be called.</summary>
    bool IsConfigured { get; }

    Task<LlmReply> SendAsync(LlmCall call, CancellationToken cancellationToken);
}
