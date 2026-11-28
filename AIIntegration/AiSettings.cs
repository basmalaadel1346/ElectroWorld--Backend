namespace AIIntegration;

public sealed class AiSettings
{
    public const string SectionName = "Ai";

    public string HintsEndpoint { get; set; } = string.Empty;

    public string EssayEvaluationEndpoint { get; set; } = string.Empty;

    /// <summary>
    /// Base URL of the tutoring AI service (FastAPI), e.g.
    /// https://ai.example.internal. The seven tutoring endpoints are resolved
    /// against it — one setting instead of seven, because they are one service and
    /// configuring six of seven would be a silent half-outage.
    ///
    /// Empty = the tutoring features are not configured: nothing is called and
    /// every caller degrades to its own fallback.
    /// </summary>
    public string TutorBaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Refuse a plain-http tutoring base URL. On by default: the payloads carry a
    /// child's own words, and the loopback exception below is what keeps local
    /// development working without turning the check off in production.
    /// </summary>
    public bool RequireHttpsForTutor { get; set; } = true;

    /// <summary>
    /// Per-call deadline for the model-backed tutoring endpoints (tutor,
    /// conversation, circuit hints, project help). The service's own
    /// LLM_TIMEOUT_MS is 30 s, so this sits comfortably above it: cutting the call
    /// off before the service can return its own documented fallback would turn a
    /// handled failure into an unhandled one.
    /// </summary>
    public int TutorTimeoutSeconds { get; set; } = 45;

    /// <summary>
    /// Per-call deadline for the rule-based endpoints (home and game
    /// recommendation). No model runs behind them, so a slow answer means the
    /// service is in trouble and waiting longer buys nothing.
    /// </summary>
    public int RecommendationTimeoutSeconds { get; set; } = 10;

    /// <summary>Deadline for GET /health. Short: it is a liveness probe.</summary>
    public int HealthTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// Longest answer, hint or feedback accepted from the tutoring service.
    /// Anything longer is treated as a failed call rather than shown to a child:
    /// a runaway generation is not something to render in a kids' app.
    /// </summary>
    public int MaxTutorTextLength { get; set; } = 4000;

    /// <summary>
    /// Sent in <see cref="ApiKeyHeaderName"/> on every call when set. Keep it in
    /// user-secrets or an environment variable (Ai__ApiKey), never in appsettings.json.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    public string ApiKeyHeaderName { get; set; } = "X-Api-Key";

    /// <summary>
    /// When a path in a route fails — a crash, a 5xx, a timeout, a reply that fails
    /// verification — try the next path of the route instead of returning an error.
    /// The learner sees an answer and never learns which path produced it.
    ///
    /// Off = only the FIRST usable path of each route is ever called (the caller then
    /// shows its own fallback when it fails). Leave it on unless you deliberately want
    /// one provider only, for example to keep a cost ceiling.
    /// </summary>
    public bool EnableAutomaticFailover { get; set; } = true;

    /// <summary>Which platform paths serve each audience, in order. See <see cref="AiRoutingSettings"/>.</summary>
    public AiRoutingSettings Routing { get; set; } = new();

    /// <summary>The platform's Gemini key and model — the free path. See <see cref="GeminiAiSettings"/>.</summary>
    public GeminiAiSettings Gemini { get; set; } = new();

    /// <summary>Learners' own API keys (Pro mode). See <see cref="UserKeyAiSettings"/>.</summary>
    public UserKeyAiSettings UserKeys { get; set; } = new();

    /// <summary>The verify-and-fix loop around direct model calls. See <see cref="VerifyFixSettings"/>.</summary>
    public VerifyFixSettings VerifyFix { get; set; } = new();

    /// <summary>The content import's AI steps (OCR, generated questions). See <see cref="ImportAiSettings"/>.</summary>
    public ImportAiSettings Import { get; set; } = new();

    /// <summary>
    /// Consecutive failures of the primary provider before the breaker opens and
    /// calls go straight to the secondary. Without this, every request would keep
    /// paying the primary's full timeout before failing over — which is the slow
    /// outage the failover exists to prevent.
    /// </summary>
    public int CircuitBreakerFailureThreshold { get; set; } = 3;

    /// <summary>
    /// How long the breaker stays open before letting one trial request through
    /// to the primary again (half-open). A success closes it; a failure re-opens
    /// it for another window.
    /// </summary>
    public int CircuitBreakerOpenSeconds { get; set; } = 60;

    /// <summary>
    /// Folder holding the per-audience prompt data packs
    /// (<c>child.json</c>, <c>university.json</c>). Relative paths resolve
    /// against the content root. Missing or unreadable files are not fatal: the
    /// guardrails live in code and only the curriculum hints are lost.
    /// </summary>
    public string PromptDataPath { get; set; } = "prompt-data";

    /// <summary>The direct Claude client's own settings. See <see cref="DirectAiSettings"/>.</summary>
    public DirectAiSettings Direct { get; set; } = new();

    /// <summary>Settings specific to the assessment seam (hints, essays). See <see cref="AssessmentAiSettings"/>.</summary>
    public AssessmentAiSettings Assessment { get; set; } = new();

    public TimeSpan TutorTimeout => TimeSpan.FromSeconds(Math.Clamp(TutorTimeoutSeconds, 5, 180));

    public TimeSpan RecommendationTimeout => TimeSpan.FromSeconds(Math.Clamp(RecommendationTimeoutSeconds, 2, 60));

    public TimeSpan HealthTimeout => TimeSpan.FromSeconds(Math.Clamp(HealthTimeoutSeconds, 1, 30));

    public int EffectiveMaxTutorTextLength => Math.Clamp(MaxTutorTextLength, 200, 20_000);

    /// <summary>
    /// The tutoring base URL, validated, or null when it is unset or unusable.
    /// Returning null rather than throwing keeps a misconfigured deployment
    /// degraded instead of dead: the learning app works without the tutor.
    /// </summary>
    public Uri? ResolveTutorBaseUrl()
    {
        if (string.IsNullOrWhiteSpace(TutorBaseUrl))
            return null;

        if (!Uri.TryCreate(TutorBaseUrl.Trim(), UriKind.Absolute, out var uri))
            return null;

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            return null;

        // Loopback over http is how this runs on a developer's machine; anything
        // else over http would put a child's question on the wire in clear text.
        if (RequireHttpsForTutor && uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
            return null;

        return uri;
    }

    public int EffectiveCircuitBreakerFailureThreshold =>
        Math.Clamp(CircuitBreakerFailureThreshold, 1, 100);

    public TimeSpan CircuitBreakerOpenWindow =>
        TimeSpan.FromSeconds(Math.Clamp(CircuitBreakerOpenSeconds, 5, 3600));
}

/// <summary>
/// The platform's AI paths — what a route may list. Compared case-insensitively.
/// A learner's own key (Pro mode) is not a route entry: it is put in FRONT of the route
/// for the tasks the learner mapped it to.
/// </summary>
public static class AiProviders
{
    /// <summary>The external FastAPI service, called over HTTP. Children only.</summary>
    public const string FastApi = "FastApi";

    /// <summary>Claude, called directly with the platform's API key and our own prompts.</summary>
    public const string Direct = "Direct";

    /// <summary>Gemini, called directly with the platform's (free-tier) key and our own prompts.</summary>
    public const string Gemini = "Gemini";

    /// <summary>A learner's own key — the spend label, never a route entry.</summary>
    public const string UserKey = "UserKey";

    public static readonly IReadOnlyList<string> All = [FastApi, Direct, Gemini];

    public static bool IsKnown(string? provider) =>
        All.Any(p => string.Equals(p, provider?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The canonical spelling, or null for an unknown provider.</summary>
    public static string? Normalize(string? provider) =>
        All.FirstOrDefault(p => string.Equals(p, provider?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Which platform paths answer each audience, in the order they are tried. Bound from
/// <c>Ai:Routing</c>. The PRODUCT rules are enforced in code on top of whatever this
/// says (<c>AiAudiencePolicy</c>), so a mistaken settings file cannot break them:
///
/// * <b>Children</b> are served by the FastAPI service, and fall back to the free model
///   (Gemini) when it is down — so their hints and essays keep working.
/// * <b>University students never reach the FastAPI service</b> (it is built for
///   children) <b>and only ever get free platform models</b>. Their route may list
///   <c>Gemini</c> only; anything else is dropped at start-up with an error in the log.
///   With their own key (Pro mode) that key is tried first.
/// </summary>
public sealed class AiRoutingSettings
{
    // Null until configured, never pre-filled: the configuration binder APPENDS to a list
    // that already holds items, so a default written into the property could never be
    // dropped or reordered by a settings file ("Child": ["Gemini"] used to bind as
    // FastApi, Gemini, Gemini). The defaults live below and apply only when nothing is set.
    public List<string>? Child { get; set; }

    public List<string>? University { get; set; }

    public static IReadOnlyList<string> DefaultChild { get; } = [AiProviders.FastApi, AiProviders.Gemini];

    public static IReadOnlyList<string> DefaultUniversity { get; } = [AiProviders.Gemini];

    /// <summary>The children's route as configured, or the default when <c>Ai:Routing:Child</c> is absent.</summary>
    public IReadOnlyList<string> ChildRoute => Child ?? DefaultChild;

    /// <summary>The university students' route as configured, or the default when <c>Ai:Routing:University</c> is absent.</summary>
    public IReadOnlyList<string> UniversityRoute => University ?? DefaultUniversity;
}

/// <summary>
/// The platform's Gemini path — the free one. Bound from <c>Ai:Gemini</c>.
/// </summary>
public sealed class GeminiAiSettings
{
    /// <summary>What <see cref="Model"/> means when it is left blank.</summary>
    public const string DefaultModel = "gemini-3.8-flash";

    /// <summary>
    /// The Gemini API key. User-secrets or an environment variable (<c>Ai__Gemini__ApiKey</c>),
    /// never appsettings.json; left empty, <c>GEMINI_API_KEY</c> is used; with neither the
    /// path reports itself unconfigured and every route skips it.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>A fast, free-tier model. Change it only after checking the free-tier list.</summary>
    public string Model { get; set; } = DefaultModel;

    /// <summary>Base URL of the Gemini API (a gateway may replace it). https, or loopback over http.</summary>
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com";

    /// <summary>Per-call deadline.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Output ceiling. Gemini's thinking counts against it, hence larger than Claude's.</summary>
    public int MaxTokens { get; set; } = 8192;

    public TimeSpan Timeout => TimeSpan.FromSeconds(Math.Clamp(TimeoutSeconds, 5, 180));

    public int EffectiveMaxTokens => Math.Clamp(MaxTokens, 512, 65_536);

    public string ResolveModel() => string.IsNullOrWhiteSpace(Model) ? DefaultModel : Model.Trim();

    public string? ResolveApiKey()
    {
        if (!string.IsNullOrWhiteSpace(ApiKey))
            return ApiKey.Trim();

        var fromEnvironment = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        return string.IsNullOrWhiteSpace(fromEnvironment) ? null : fromEnvironment.Trim();
    }

    /// <summary>The base URL, validated, or null when unusable.</summary>
    public Uri? ResolveBaseUrl() => AiUrls.Validate(BaseUrl);
}

/// <summary>
/// Learners' own API keys ("Pro mode"). Bound from <c>Ai:UserKeys</c>. A learner may
/// add a Claude, OpenAI or Gemini key in their profile and map it to tasks (hints,
/// essay grading, tutor); those tasks then try their key first, at their own expense,
/// and fall back to the platform route when it fails.
/// </summary>
public sealed class UserKeyAiSettings
{
    /// <summary>Off = keys can still be stored, but no call uses them.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Whether Child accounts may use their own keys. Off by default: a key is a paid
    /// account, and children are the platform's to serve through its own guarded routes.
    /// </summary>
    public bool AllowChildAccounts { get; set; }

    /// <summary>Model for a Claude key when the learner does not name one.</summary>
    public string ClaudeModel { get; set; } = DirectAiSettings.DefaultModel;

    /// <summary>Model for an OpenAI key when the learner does not name one. Blank = the learner must name it.</summary>
    public string OpenAiModel { get; set; } = string.Empty;

    /// <summary>Model for a Gemini key when the learner does not name one. Blank = the platform Gemini model.</summary>
    public string GeminiModel { get; set; } = string.Empty;

    /// <summary>OpenAI API base URL.</summary>
    public string OpenAiBaseUrl { get; set; } = "https://api.openai.com";

    /// <summary>Per-call deadline for a learner's key.</summary>
    public int TimeoutSeconds { get; set; } = 45;

    /// <summary>Output ceiling for a learner's key.</summary>
    public int MaxTokens { get; set; } = 6000;

    public TimeSpan Timeout => TimeSpan.FromSeconds(Math.Clamp(TimeoutSeconds, 5, 180));

    public int EffectiveMaxTokens => Math.Clamp(MaxTokens, 512, 32_000);
}

/// <summary>
/// Bound from <c>Ai:Import</c>: which platform model paths read scanned pages and write
/// generated questions, in order. Admin-triggered work, so the free model goes first and
/// the platform's Claude key is the fallback; the FastAPI service has no such endpoints.
/// </summary>
public sealed class ImportAiSettings
{
    // Null until configured, for the reason on AiRoutingSettings: the binder appends.
    public List<string>? Providers { get; set; }

    public static IReadOnlyList<string> DefaultProviders { get; } = [AiProviders.Gemini, AiProviders.Direct];

    /// <summary>The configured order, or the default when <c>Ai:Import:Providers</c> is absent.</summary>
    public IReadOnlyList<string> ProvidersInOrder => Providers ?? DefaultProviders;
}

/// <summary>Bound from <c>Ai:VerifyFix</c>. See <c>LlmCompletion</c>.</summary>
public sealed class VerifyFixSettings
{
    /// <summary>
    /// Fix turns after a reply fails verification, before the call counts as failed and
    /// the route moves on. 1 by default: most failures are near misses one correction
    /// fixes; more turns mostly add latency and cost.
    /// </summary>
    public int MaxAttempts { get; set; } = 1;

    public int EffectiveMaxAttempts => Math.Clamp(MaxAttempts, 0, 3);
}

/// <summary>URL checks shared by every configurable endpoint.</summary>
internal static class AiUrls
{
    /// <summary>Absolute, and https unless loopback; null when unset or unusable.</summary>
    public static Uri? Validate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
            return null;

        if (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback))
            return null;

        return uri;
    }
}

/// <summary>
/// Settings for the direct Claude path. Bound from <c>Ai:Direct</c>.
///
/// The system prompt and every guardrail are built in .NET (see
/// <c>AIIntegration.Prompts</c>), not here: this type only says which model to
/// call, how hard to let it think, and how long to wait.
/// </summary>
public sealed class DirectAiSettings
{
    /// <summary>
    /// The Claude API key. Keep it in user-secrets or an environment variable
    /// (<c>Ai__Direct__ApiKey</c>), never in appsettings.json. Left empty, the
    /// <c>ANTHROPIC_API_KEY</c> environment variable is used instead; with
    /// neither, the direct path reports itself unconfigured and is skipped.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Optional base URL override, for a gateway or a regional endpoint. Empty =
    /// the SDK's default. Validated like the FastAPI URL: absolute, and https
    /// unless loopback.
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>What <see cref="Model"/> means when it is left blank.</summary>
    public const string DefaultModel = "claude-opus-5-5";

    /// <summary>
    /// The model id, shared by both direct seams (tutoring, and assessment hints and
    /// essays). Defaults to the current Opus; change it only deliberately, since a
    /// smaller model on a child's tutoring or grading path is a quality decision, not a
    /// config detail.
    /// </summary>
    public string Model { get; set; } = DefaultModel;

    /// <summary>
    /// Reasoning effort: low | medium | high | max. The tutoring answers are
    /// short and a child is waiting, so medium is the default rather than the
    /// API's own high.
    /// </summary>
    public string Effort { get; set; } = "medium";

    /// <summary>
    /// Output ceiling for one tutoring answer. Small on purpose: these are a few
    /// short sentences for a child, and a large ceiling only buys the risk of a
    /// long generation that the output guard would then reject anyway.
    /// </summary>
    public int MaxTokens { get; set; } = 2000;

    /// <summary>
    /// Per-call deadline. Below the FastAPI path's 45 s: when this is the
    /// failover target the learner has already waited once, so it must not be
    /// able to double the wait.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Retries inside the SDK. Zero: a retry doubles the wait for a child who is
    /// already looking at a spinner, and the next path of the route is the
    /// recovery path.
    /// </summary>
    public int MaxRetries { get; set; } = 0;

    public TimeSpan Timeout => TimeSpan.FromSeconds(Math.Clamp(TimeoutSeconds, 5, 180));

    public int EffectiveMaxTokens => Math.Clamp(MaxTokens, 256, 32_000);

    public int EffectiveMaxRetries => Math.Clamp(MaxRetries, 0, 5);

    /// <summary>
    /// The key actually used, from settings or the environment, or null when
    /// neither is set. Trimmed, because a trailing newline in an environment
    /// variable is a 401 that looks like a server fault.
    /// </summary>
    public string? ResolveApiKey()
    {
        if (!string.IsNullOrWhiteSpace(ApiKey))
            return ApiKey.Trim();

        var fromEnvironment = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        return string.IsNullOrWhiteSpace(fromEnvironment) ? null : fromEnvironment.Trim();
    }

    /// <summary>
    /// The base URL override, validated, or null to use the SDK default. Null is
    /// also the answer for an unusable value — the same degrade-not-die rule as
    /// <see cref="AiSettings.ResolveTutorBaseUrl"/>.
    /// </summary>
    public Uri? ResolveBaseUrl() => AiUrls.Validate(BaseUrl);
}

/// <summary>
/// Settings specific to the assessment seam (hints, the Hint button, essay grading),
/// bound from <c>Ai:Assessment</c>. Which path answers is the audience route
/// (<c>Ai:Routing</c>), the same for every seam.
/// </summary>
public sealed class AssessmentAiSettings
{
    /// <summary>
    /// Output ceiling for one direct hint or essay-grading call. Larger than the tutor's
    /// because a batch carries one result per wrong answer or per essay, each with its
    /// own text; a ceiling sized for one answer would truncate a ten-question batch.
    /// </summary>
    public int MaxTokens { get; set; } = 6000;

    public int EffectiveMaxTokens => Math.Clamp(MaxTokens, 512, 32_000);

    /// <summary>
    /// How long EACH path of a route except the last may take on a hint call before the
    /// next one is tried, in seconds — used only when failover is on.
    ///
    /// The FastAPI client has no timeout of its own (the caller's deadline is the only
    /// one), so without this a path that HANGS — rather than failing fast — would spend
    /// the caller's whole budget (Assessment:AiHintTimeoutSeconds, 15 s) and the call
    /// would end as a cancellation: no failover, and the breaker would never count it.
    /// 5 s each leaves room for three paths (own key, FastAPI, Gemini) in 15 s.
    /// </summary>
    public int PrimaryHintTimeoutSeconds { get; set; } = 5;

    /// <summary>The same for essay grading; the caller's budget is Assessment:EssayEvaluationTimeoutSeconds (30 s).</summary>
    public int PrimaryEssayTimeoutSeconds { get; set; } = 10;

    public TimeSpan PrimaryHintTimeout => TimeSpan.FromSeconds(Math.Clamp(PrimaryHintTimeoutSeconds, 1, 60));

    public TimeSpan PrimaryEssayTimeout => TimeSpan.FromSeconds(Math.Clamp(PrimaryEssayTimeoutSeconds, 2, 120));

    /// <summary>
    /// A learner's own key (Pro mode) gets longer than a platform path before the free route
    /// takes over: it is the model they chose and pay for, and a large model writing a batch
    /// of hints needs more than 5 s. 10 s still leaves 5 s of the 15 s hint budget for the
    /// free path behind it.
    /// </summary>
    public int UserKeyHintTimeoutSeconds { get; set; } = 10;

    /// <summary>The same for essay grading: 20 s of the 30 s budget, 10 s left for the free path.</summary>
    public int UserKeyEssayTimeoutSeconds { get; set; } = 20;

    public TimeSpan UserKeyHintTimeout => TimeSpan.FromSeconds(Math.Clamp(UserKeyHintTimeoutSeconds, 1, 60));

    public TimeSpan UserKeyEssayTimeout => TimeSpan.FromSeconds(Math.Clamp(UserKeyEssayTimeoutSeconds, 2, 120));
}
