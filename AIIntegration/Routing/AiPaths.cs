using AIIntegration.Assessment;
using AIIntegration.Claude;
using AIIntegration.Llm;
using AIIntegration.Prompts;
using AIIntegration.Tutoring;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Assessment.AI;
using Shared.Common.Ai;
using Shared.Users;

namespace AIIntegration.Routing;

/// <summary>
/// The model-backed paths: the platform's Claude and Gemini connections with their
/// direct tutor and assessment clients (built once), and the factory for a learner's
/// own key (built per call — a key is looked up per call, so is its connection).
/// The FastAPI clients are not here: they are typed HTTP clients from DI.
/// </summary>
internal sealed class AiPaths
{
    private readonly AiSettings _settings;
    private readonly AssessmentPromptBuilder _assessmentPrompts;
    private readonly ITutorPromptBuilder _tutorPrompts;
    private readonly IHintLeakCheck? _leaks;
    private readonly IAiSpendRecorder _spend;
    private readonly ILoggerFactory _loggers;
    private readonly IOptions<AiSettings> _options;

    public AiPaths(
        IOptions<AiSettings> options,
        ClaudeConnection claude,
        AssessmentPromptBuilder assessmentPrompts,
        ITutorPromptBuilder tutorPrompts,
        IAiSpendRecorder spend,
        ILoggerFactory loggers,
        IHintLeakCheck? leaks = null)
    {
        _options = options;
        _settings = options.Value;
        _assessmentPrompts = assessmentPrompts;
        _tutorPrompts = tutorPrompts;
        _leaks = leaks;
        _spend = spend;
        _loggers = loggers;

        var gemini = _settings.Gemini;

        Claude = claude;
        Gemini = new GeminiConnection(
            AiHttp.Shared, gemini.ResolveApiKey(), gemini.ResolveModel(), gemini.ResolveBaseUrl(),
            gemini.Timeout, gemini.EffectiveMaxTokens, AiSpendProviders.Gemini, spend,
            loggers.CreateLogger<GeminiConnection>());

        var fixes = _settings.VerifyFix.EffectiveMaxAttempts;

        ClaudeTutor = new DirectAiTutorClient(Claude, tutorPrompts, fixes, loggers.CreateLogger<DirectAiTutorClient>());
        GeminiTutor = new DirectAiTutorClient(Gemini, tutorPrompts, fixes, loggers.CreateLogger<DirectAiTutorClient>());
        ClaudeAssessment = new DirectExternalAiProvider(Claude, assessmentPrompts, options, leaks, loggers.CreateLogger<DirectExternalAiProvider>());
        GeminiAssessment = new DirectExternalAiProvider(Gemini, assessmentPrompts, options, leaks, loggers.CreateLogger<DirectExternalAiProvider>());
    }

    public ClaudeConnection Claude { get; }

    public GeminiConnection Gemini { get; }

    public DirectAiTutorClient ClaudeTutor { get; }

    public DirectAiTutorClient GeminiTutor { get; }

    public DirectExternalAiProvider ClaudeAssessment { get; }

    public DirectExternalAiProvider GeminiAssessment { get; }

    /// <summary>A connection for a learner's own key, or null when it cannot be used (e.g. an OpenAI key with no model).</summary>
    public ILlmConnection? ForUserKey(UserAiKeyForTask key)
    {
        var keys = _settings.UserKeys;

        switch (UserAiKeyProviders.Normalize(key.Provider))
        {
            case UserAiKeyProviders.Claude:
                return new ClaudeConnection(
                    key.ApiKey,
                    Pick(key.Model, keys.ClaudeModel, DirectAiSettings.DefaultModel)!,
                    new DirectAiSettings { TimeoutSeconds = keys.TimeoutSeconds, MaxTokens = keys.MaxTokens, Effort = _settings.Direct.Effort },
                    AiHttp.Shared, _spend, _loggers.CreateLogger<ClaudeConnection>());

            case UserAiKeyProviders.Gemini:
                return new GeminiConnection(
                    AiHttp.Shared, key.ApiKey,
                    Pick(key.Model, keys.GeminiModel, _settings.Gemini.ResolveModel())!,
                    _settings.Gemini.ResolveBaseUrl(), keys.Timeout, keys.EffectiveMaxTokens,
                    AiSpendProviders.UserKey, _spend, _loggers.CreateLogger<GeminiConnection>());

            case UserAiKeyProviders.OpenAI:
                var model = Pick(key.Model, keys.OpenAiModel, null);
                return model is null
                    ? null
                    : new OpenAiConnection(
                        AiHttp.Shared, key.ApiKey, model, AiUrls.Validate(keys.OpenAiBaseUrl), keys.Timeout,
                        keys.EffectiveMaxTokens, _spend, _loggers.CreateLogger<OpenAiConnection>());

            default:
                return null;
        }
    }

    public DirectAiTutorClient TutorFor(ILlmConnection connection) =>
        new(connection, _tutorPrompts, _settings.VerifyFix.EffectiveMaxAttempts, _loggers.CreateLogger<DirectAiTutorClient>());

    public DirectExternalAiProvider AssessmentFor(ILlmConnection connection) =>
        new(connection, _assessmentPrompts, _options, _leaks, _loggers.CreateLogger<DirectExternalAiProvider>());

    private static string? Pick(string? chosen, string? configured, string? fallback) =>
        !string.IsNullOrWhiteSpace(chosen) ? chosen.Trim()
        : !string.IsNullOrWhiteSpace(configured) ? configured.Trim()
        : fallback;
}
