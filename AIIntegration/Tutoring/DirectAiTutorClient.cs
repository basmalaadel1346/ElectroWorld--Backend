using System.Text.Json;
using AIIntegration.Llm;
using AIIntegration.Prompts;
using AIIntegration.Verification;
using Microsoft.Extensions.Logging;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;

namespace AIIntegration.Tutoring;

/// <summary>
/// The direct path: a model we call ourselves — Claude or Gemini with the platform
/// key, or a learner's own key — with our own system prompt and our own guardrails.
/// One instance per connection; the routing chooses which answers.
///
/// It implements exactly the same <see cref="IAiTutorClient"/> as the FastAPI
/// client, returns exactly the same wire contracts, and throws the same
/// <see cref="AiTutorServiceException"/> on failure — so nothing in TutoringBL
/// changes, and nothing downstream can tell which path answered. Switching
/// between them is one line in appsettings.
///
/// Three decisions worth knowing about:
///
/// * <b>The prompt is not here.</b> It is built by
///   <see cref="ITutorPromptBuilder"/> from types in <c>AIIntegration.Prompts</c>,
///   so the rules are reviewable in one place and testable without a network call.
///   This class only turns a prompt into a request and a response into a contract.
///
/// * <b>A safety refusal is not a failure.</b> When the model's own classifiers
///   decline (<c>stop_reason: "refusal"</c>) this returns
///   <c>fallback_required = true</c> rather than throwing. Throwing would make the
///   route try the next path, which would mean shopping for a
///   provider willing to answer a question that was just refused on safety
///   grounds. Every other failure — transport, 5xx, 429, a truncated body,
///   unparseable JSON — throws, because those are the failures failing over
///   actually fixes.
///
/// * <b>No payload is ever logged.</b> Same rule as the HTTP client: prompts carry
///   a child's own words. Only model ids, token counts, stop reasons and timings
///   reach a log line, and the API key never appears in any of them.
///
/// The request plumbing — the HTTP client, the deadline, the error mapping, the
/// spend record — lives in the <see cref="ILlmConnection"/>, and every reply goes
/// through the verify-and-fix loop (<see cref="LlmCompletion"/>). This class only turns
/// tutoring contracts into prompts and model output back into tutoring contracts.
/// </summary>
internal sealed class DirectAiTutorClient : IAiTutorClient
{
    private readonly ILlmConnection _model;
    private readonly ITutorPromptBuilder _prompts;
    private readonly int _maxFixes;
    private readonly ILogger _logger;

    public DirectAiTutorClient(ILlmConnection model, ITutorPromptBuilder prompts, int maxFixAttempts, ILogger logger)
    {
        _model = model;
        _prompts = prompts;
        _maxFixes = maxFixAttempts;
        _logger = logger;
    }

    /// <summary>The spend label of the connection behind this path (Direct, Gemini, UserKey).</summary>
    public string Provider => _model.Provider;

    /// <summary>
    /// True when a key was found. There is no cheap liveness probe for this path —
    /// see <see cref="IsHealthyAsync"/>.
    /// </summary>
    public bool IsConfigured => _model.IsConfigured;

    /// <summary>
    /// Reports <see cref="IsConfigured"/> without calling anything.
    ///
    /// The Claude API has no free health endpoint: the only way to learn that it is
    /// answering is to send a billable request. Doing that on every admin status
    /// poll would turn a dashboard into a recurring cost, so "healthy" here means
    /// "configured" and the honest liveness signal is whether real calls are
    /// succeeding — which is what the circuit breaker already tracks.
    /// </summary>
    public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(IsConfigured);

    // --------------------------------------------------------------- endpoints

    public async Task<AiTutorResponse> AskAsync(
        AiTutorRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await CompleteAsync<ModelAnswerOutput>(
            "tutor", _prompts.ForTutor(request), TutorJsonSchemas.Answer, AiOutputVerifiers.Answer, cancellationToken);

        if (result.Refused)
            return new AiTutorResponse { Answer = string.Empty, Confidence = 0, FallbackRequired = true };

        return new AiTutorResponse
        {
            Answer = result.Value!.Answer,
            Confidence = Confidence(result.Value.Confidence, fallback: 0.8),
            FallbackRequired = false
        };
    }

    public async Task<AiConversationResponse> ContinueConversationAsync(
        AiConversationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The turn cap belongs to us: the service has no built-in stop, and neither
        // does a model. Telling the prompt where the end is means the last turn closes
        // warmly instead of being cut off mid-thread by the caller.
        var maxTurns = Math.Max(request.Turn, 10);

        var result = await CompleteAsync<ModelConversationOutput>(
            "conversation",
            _prompts.ForConversation(request, maxTurns),
            TutorJsonSchemas.Conversation,
            AiOutputVerifiers.Conversation,
            cancellationToken);

        if (result.Refused)
            return new AiConversationResponse
            {
                Feedback = string.Empty,
                AnswerEvaluation = AiAnswerEvaluations.Unclear,
                NextAction = AiNextActions.Finish,
                NextQuestion = null,
                ConceptUnderstood = false,
                Confidence = 0,
                FallbackRequired = true
            };

        var output = result.Value!;

        // The schema constrains these to the documented sets, but a contract is not a
        // guarantee across model versions — and an unrecognised next_action reaching
        // the app would be an enum the client cannot switch on. Normalized to the
        // safest member of each set instead.
        var evaluation = Member(output.AnswerEvaluation, AiAnswerEvaluations.All, AiAnswerEvaluations.Unclear);
        var nextAction = Member(output.NextAction, AiNextActions.All, AiNextActions.Finish);

        return new AiConversationResponse
        {
            Feedback = output.Feedback,
            AnswerEvaluation = evaluation,
            NextAction = nextAction,
            // "finish" with a trailing question is a contradiction the app would render
            // as a dead end: a question nobody will read the answer to.
            NextQuestion = nextAction == AiNextActions.Finish ? null : Blank(output.NextQuestion),
            ConceptUnderstood = output.ConceptUnderstood,
            Confidence = Confidence(output.Confidence, fallback: 0.8),
            FallbackRequired = false
        };
    }

    public async Task<AiCircuitHintResponse> GetCircuitHintsAsync(
        AiCircuitHintRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await CompleteAsync<ModelHintsOutput>(
            "circuit-hints",
            _prompts.ForCircuitHints(request, request.Audience),
            TutorJsonSchemas.CircuitHints,
            AiOutputVerifiers.CircuitHints,
            cancellationToken);

        if (result.Refused)
            return new AiCircuitHintResponse { Hints = [], Confidence = 0, FallbackRequired = true };

        var hints = result.Value!.Hints
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Trim())
            .Take(3)
            .ToList();

        // No hints is a failed call, not an empty answer: the endpoint's whole job was
        // to produce at least one, and an empty list would render as a blank panel.
        if (hints.Count == 0)
            throw new AiTutorServiceException($"The {_model.Provider} path returned no circuit hints.");

        return new AiCircuitHintResponse
        {
            Hints = hints,
            // This endpoint's documented default is 1, not the 0.75 of the others.
            Confidence = Confidence(result.Value.Confidence, fallback: 1.0),
            FallbackRequired = false
        };
    }

    public async Task<AiProjectHelpResponse> GetProjectHelpAsync(
        AiProjectHelpRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await CompleteAsync<ModelAnswerOutput>(
            "project-help", _prompts.ForProjectHelp(request), TutorJsonSchemas.Answer, AiOutputVerifiers.Answer, cancellationToken);

        if (result.Refused)
            return new AiProjectHelpResponse { Answer = string.Empty, Confidence = 0, FallbackRequired = true };

        return new AiProjectHelpResponse
        {
            Answer = result.Value!.Answer,
            Confidence = Confidence(result.Value.Confidence, fallback: 0.8),
            FallbackRequired = false
        };
    }

    /// <summary>
    /// Runs the documented home rules locally — no model call.
    ///
    /// This endpoint is rule-based on the FastAPI side too, so there is nothing here
    /// for a model to decide. Asking one anyway would spend money and latency to get
    /// a less predictable version of five if-statements, on the screen a learner sees
    /// first and most often. <see cref="HomeRecommendationRules"/> is the single
    /// implementation both paths agree on.
    /// </summary>
    public Task<AiHomeRecommendationResponse> GetHomeRecommendationAsync(
        AiHomeRecommendationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureConfigured();

        return Task.FromResult(HomeRecommendationRules.Apply(request));
    }

    public async Task<AiGameRecommendationResponse> GetGameRecommendationAsync(
        AiGameRecommendationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var context = request.Context ?? new AiLearningContext();

        var result = await CompleteAsync<ModelGameOutput>(
            "game-recommendation",
            _prompts.ForGameRecommendation(context, AiGameTypes.All),
            TutorJsonSchemas.GameRecommendation,
            AiOutputVerifiers.Game,
            cancellationToken,
            // A game choice is four short fields and a bounded enum; the deliberation
            // that a tutoring answer earns would only be latency here.
            effortOverride: LlmEffort.Low,
            maxTokensOverride: 600);

        if (result.Refused)
            throw new AiTutorServiceException($"The {_model.Provider} path declined the game recommendation.");

        var output = result.Value!;
        var gameType = MemberOrNull(output.GameType, AiGameTypes.All);

        // An unknown game type is the one thing the caller documents as "no
        // recommendation", so it must not be smoothed over into a guess.
        if (gameType is null)
            throw new AiTutorServiceException(
                $"The {_model.Provider} path recommended an unknown game type '{Describe(output.GameType)}'.");

        return new AiGameRecommendationResponse
        {
            LearnerId = context.LearnerId,
            GameType = gameType,
            TargetConcept = output.TargetConcept,
            Reason = output.Reason,
            NextAction = string.Equals(output.NextAction, "practice", StringComparison.OrdinalIgnoreCase)
                ? "practice"
                : "play_game"
        };
    }

    // ------------------------------------------------------------------ plumbing

    /// <summary>
    /// One verified model call. A refusal comes back as <see cref="LlmResult{T}.Refused"/>;
    /// every other failure — including a reply that still fails verification after the
    /// fix turn — throws <see cref="AiTutorServiceException"/>, which is what the routing
    /// chain reacts to.
    /// </summary>
    private Task<LlmResult<T>> CompleteAsync<T>(
        string feature,
        TutorPrompt prompt,
        Dictionary<string, JsonElement> schema,
        LlmVerifier<T> verify,
        CancellationToken cancellationToken,
        LlmEffort? effortOverride = null,
        int? maxTokensOverride = null)
        where T : class =>
        LlmCompletion.CompleteAsync(
            _model,
            new LlmCall(
                feature,
                prompt.Preamble,
                prompt.LearnerContext,
                [LlmUserPart.Text(prompt.UserMessage)],
                schema,
                effortOverride,
                maxTokensOverride),
            verify,
            _maxFixes,
            _logger,
            cancellationToken);

    private void EnsureConfigured()
    {
        if (!_model.IsConfigured)
            throw new InvalidOperationException(
                $"The {_model.Provider} path is not configured. Check IAiTutorClient.IsConfigured before calling.");
    }

    /// <summary>Clamped to 0–1, with the endpoint's own documented default when absent.</summary>
    private static double Confidence(double? value, double fallback) =>
        value is double v ? Math.Clamp(v, 0, 1) : fallback;

    /// <summary>The matching member of a documented set, case-insensitively, or the fallback.</summary>
    private static string Member(string? value, IReadOnlyList<string> all, string fallback) =>
        MemberOrNull(value, all) ?? fallback;

    /// <summary>
    /// The matching member, or null when there is none. Separate from
    /// <see cref="Member"/> because one caller — the game type — must be able to tell
    /// "no match" apart from "a safe default", and a nullable fallback parameter would
    /// have hidden that distinction behind a null check at every call site.
    /// </summary>
    private static string? MemberOrNull(string? value, IReadOnlyList<string> all) =>
        all.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// An unexpected enum value, made safe to log: clipped, and stripped of anything
    /// that is not a plain identifier character. It came from a model, so it is not
    /// trusted to be short or to be free of the learner's own words.
    /// </summary>
    private static string Describe(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "(empty)";

        var safe = new string(value.Trim().Take(40).Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());
        return safe.Length == 0 ? "(unprintable)" : safe;
    }
}
