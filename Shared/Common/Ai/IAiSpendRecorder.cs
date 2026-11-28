namespace Shared.Common.Ai;

/// <summary>
/// Where an AI call reports what it cost.
///
/// It exists because the clients that know the cost — the token counts on a Claude
/// response — live in AIIntegration, which has no database, and the table that keeps
/// the running totals lives in Tutoring, which must not reference AIIntegration. This
/// contract is the seam between the two, the same way <c>IAiTutorClient</c> is.
///
/// <b>Never throws and never blocks.</b> It is called on the hot path of every AI
/// call, after the answer has arrived; an accounting failure must not turn a good
/// answer into an error, and a database write must not add latency to a child's
/// question. Implementations aggregate in memory and flush in the background.
///
/// <b>No learner identity, by design.</b> The direct clients only ever see a
/// pseudonym, and a per-learner spend table would be a per-child profile of how much
/// help they needed. Cost is accounted per (day, provider, feature, model) — which is
/// what answers "what did the tutor cost last week", and nothing more.
/// </summary>
public interface IAiSpendRecorder
{
    void Record(AiSpendSample sample);
}

/// <summary>One call's worth of spend.</summary>
/// <param name="Provider">
/// Which path answered — one of <see cref="AiSpendProviders"/>. Anything else is dropped
/// by the recorder: the spend table's CHECK constraint would refuse it, and a refused
/// row would sit in the flush queue forever.
/// </param>
/// <param name="Feature">
/// The feature that paid for it: <c>tutor</c>, <c>conversation</c>, <c>hints</c>,
/// <c>essay-evaluation</c> … the same names the failover logs use.
/// </param>
/// <param name="Model">
/// The model id the direct path called, or the provider name for a path that does not
/// report one (the FastAPI service hides its model from us).
/// </param>
/// <param name="Refused">The model's safety classifier declined the request.</param>
/// <param name="InputTokens">Uncached input tokens. Zero when the provider reports none.</param>
/// <param name="OutputTokens">Output tokens, thinking included.</param>
/// <param name="CacheReadTokens">Input tokens served from the prompt cache.</param>
/// <param name="CacheWriteTokens">Input tokens written to the prompt cache.</param>
/// <summary>
/// The providers the spend table accepts (<c>CK_AiSpend_Provider</c>). One list, in
/// Shared, because the clients that record (AIIntegration) and the store that writes
/// (Tutoring) must agree on it exactly.
/// </summary>
public static class AiSpendProviders
{
    /// <summary>The external FastAPI service (children only).</summary>
    public const string FastApi = "FastApi";

    /// <summary>Claude, with the platform's own key.</summary>
    public const string Direct = "Direct";

    /// <summary>Gemini, with the platform's free-tier key.</summary>
    public const string Gemini = "Gemini";

    /// <summary>A learner's own API key (Pro mode). The learner pays, not the platform.</summary>
    public const string UserKey = "UserKey";

    public static readonly IReadOnlyList<string> All = [FastApi, Direct, Gemini, UserKey];

    /// <summary>The canonical spelling, or null for a provider the table would refuse.</summary>
    public static string? Normalize(string? provider) =>
        All.FirstOrDefault(p => string.Equals(p, provider?.Trim(), StringComparison.OrdinalIgnoreCase));
}

public sealed record AiSpendSample(
    string Provider,
    string Feature,
    string Model,
    bool Refused = false,
    long InputTokens = 0,
    long OutputTokens = 0,
    long CacheReadTokens = 0,
    long CacheWriteTokens = 0);

/// <summary>
/// Used when no spend store is registered — the AI integration then runs exactly as it
/// did before spend accounting existed.
/// </summary>
public sealed class NullAiSpendRecorder : IAiSpendRecorder
{
    public static readonly NullAiSpendRecorder Instance = new();

    public void Record(AiSpendSample sample)
    {
    }
}
