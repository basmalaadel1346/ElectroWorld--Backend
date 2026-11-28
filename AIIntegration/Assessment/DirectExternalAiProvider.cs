using AIIntegration.Llm;
using AIIntegration.Verification;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Assessment.AI;

namespace AIIntegration.Assessment;

/// <summary>
/// The assessment seam's direct path: hints and essay grading from a model we call
/// ourselves — Claude or Gemini with the platform key, or a learner's own key — with our
/// own prompts and guardrails. One instance per connection; the routing chooses which.
///
/// It returns exactly the wire contracts the FastAPI service returns, so the
/// assessment module's validation — the leak checks on every hint, the range and
/// shape checks on every grade — runs unchanged on its output, and nothing in
/// AssessmentBL can tell which path answered.
///
/// How it maps the three outcomes the contract cares about:
///
/// * <b>Failure → exception.</b> Transport errors, 5xx, 429, timeouts, a truncated reply,
///   and a reply that still fails verification after the fix turn all throw (from the
///   connection, or from <see cref="LlmCompletion"/>). For essays this
///   is the difference that matters most: an exception leaves the essay Pending to be
///   retried, while a Skipped would close it for good with no grade.
/// * <b>Safety refusal → Skipped.</b> The model's classifier declined. That is a
///   decision, not an outage, and failing over on it would mean shopping for a provider
///   willing to answer what this one would not. One refinement for essays: a batch
///   refusal is retried ONE ESSAY AT A TIME, so a single unsafe answer cannot cost the
///   other essays of the same attempt their grades.
/// * <b>Anything the model invents is dropped.</b> A result for an id we did not ask
///   about, or a second result for the same id, never reaches the backend.
/// </summary>
internal sealed class DirectExternalAiProvider : IExternalAiProvider
{
    private const string RefusalReason = "Declined by the model's safety classifier.";

    private readonly ILlmConnection _model;
    private readonly AssessmentPromptBuilder _prompts;
    private readonly AssessmentAiSettings _settings;
    private readonly int _maxFixes;
    private readonly IHintLeakCheck? _leaks;
    private readonly ILogger _logger;

    public DirectExternalAiProvider(
        ILlmConnection model,
        AssessmentPromptBuilder prompts,
        IOptions<AiSettings> options,
        IHintLeakCheck? leaks,
        ILogger logger)
    {
        _model = model;
        _prompts = prompts;
        _settings = options.Value.Assessment;
        _maxFixes = options.Value.VerifyFix.EffectiveMaxAttempts;
        _leaks = leaks;
        _logger = logger;
    }

    /// <summary>The spend label of the connection behind this path (Direct, Gemini, UserKey).</summary>
    public string Provider => _model.Provider;

    public bool SupportsHints => _model.IsConfigured;

    public bool SupportsEssayEvaluation => _model.IsConfigured;

    // ----------------------------------------------------------------- Hints

    public async Task<GenerateHintsResponse> GenerateHintsAsync(
        GenerateHintsRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var prompt = _prompts.ForHints(request);

        var result = await LlmCompletion.CompleteAsync<ModelHintBatchOutput>(
            _model,
            Call(AiTasks.Hints, prompt, AssessmentJsonSchemas.HintBatch, request.Items.Count,
                // Off the request thread, but a child is waiting for the retry screen to
                // fill in: the judgement in a hint is small, the latency is not.
                LlmEffort.Low),
            output => AiOutputVerifiers.HintBatch(output, request, _leaks),
            _maxFixes, _logger, cancellationToken);

        if (result.Refused)
            return new GenerateHintsResponse
            {
                ContractVersion = AiContract.Version,
                RequestId = request.RequestId.ToString(),
                Results = request.Items
                    .Select(i => new HintResult { QuestionId = i.QuestionId, Status = AiResultStatuses.Skipped, Reason = RefusalReason })
                    .ToList()
            };

        var asked = request.Items.Select(i => i.QuestionId).ToHashSet();
        var seen = new HashSet<int>();
        var results = new List<HintResult>(request.Items.Count);

        foreach (var item in result.Value!.Results)
        {
            // Not asked about, or answered twice: dropped, never guessed at. A missing
            // result means "no hint" to the backend, which is the safe reading.
            if (!asked.Contains(item.QuestionId) || !seen.Add(item.QuestionId))
            {
                _logger.LogWarning(
                    "The {Provider} path returned an unexpected or duplicate hint result ({QuestionId}); it was dropped.",
                    _model.Provider, item.QuestionId);

                continue;
            }

            if (NormalizeStatus(item.Status) is not { } status)
                continue;

            results.Add(new HintResult
            {
                QuestionId = item.QuestionId,
                Status = status,
                Hint = status == AiResultStatuses.Ok ? Clean(item.Hint) : null,
                Reason = status == AiResultStatuses.Skipped ? Clean(item.Reason) : null
            });
        }

        return new GenerateHintsResponse
        {
            ContractVersion = AiContract.Version,
            RequestId = request.RequestId.ToString(),
            Results = results
        };
    }

    public async Task<HintResponse> RequestHintAsync(
        HintRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var prompt = _prompts.ForHint(request);

        var result = await LlmCompletion.CompleteAsync<ModelSingleHintOutput>(
            _model,
            // The one synchronous AI call in the assessment module: a child is looking at
            // the question and the button they just pressed. Low effort, small ceiling.
            Call(AiTasks.Hint, prompt, AssessmentJsonSchemas.SingleHint, items: 1, LlmEffort.Low),
            output => AiOutputVerifiers.SingleHint(output, request, _leaks),
            _maxFixes, _logger, cancellationToken);

        if (result.Refused)
            return new HintResponse
            {
                ContractVersion = AiContract.Version,
                RequestId = request.RequestId.ToString(),
                Status = AiResultStatuses.Skipped,
                Reason = RefusalReason
            };

        var output = result.Value!;
        var status = NormalizeStatus(output.Status);

        // An unrecognised status is an unusable answer. Throwing makes it a failed call
        // — the press does not use up a level, and the child can press again — instead
        // of a Skipped, which the backend would treat as a deliberate decline.
        if (status is null)
            throw new Shared.Tutoring.AiTutorServiceException(
                $"The {_model.Provider} path returned a hint with an unrecognised status.");

        return new HintResponse
        {
            ContractVersion = AiContract.Version,
            RequestId = request.RequestId.ToString(),
            Status = status,
            Hint = status == AiResultStatuses.Ok ? Clean(output.Hint) : null,
            Reason = status == AiResultStatuses.Skipped ? Clean(output.Reason) : null
        };
    }

    // ----------------------------------------------------------------- Essays

    public async Task<EssayEvaluationResponse> EvaluateEssaysAsync(
        EssayEvaluationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await GradeAsync(request, cancellationToken);

        if (!result.Refused)
            return Map(request, result.Value!);

        if (request.Items.Count == 1)
            return Declined(request, request.Items);

        // A batch refusal says SOMETHING in the batch was unsafe, not which essay. Grading
        // them one by one confines the decline to the answer that caused it; the rest of
        // the attempt is graded normally. Rare, so the extra calls are affordable.
        _logger.LogInformation(
            "The {Provider} path declined a batch of {Count} essays; grading them one at a time.",
            _model.Provider, request.Items.Count);

        var results = new List<EssayEvaluationResult>(request.Items.Count);

        foreach (var item in request.Items)
        {
            var single = new EssayEvaluationRequest
            {
                RequestId = request.RequestId,
                Language = request.Language,
                Audience = request.Audience,
                Items = [item]
            };

            var one = await GradeAsync(single, cancellationToken);

            results.AddRange(one.Refused
                ? Declined(single, single.Items).Results
                : Map(single, one.Value!).Results);
        }

        return new EssayEvaluationResponse
        {
            ContractVersion = AiContract.Version,
            RequestId = request.RequestId.ToString(),
            Results = results
        };
    }

    private Task<LlmResult<ModelEssayGradesOutput>> GradeAsync(
        EssayEvaluationRequest request, CancellationToken cancellationToken) =>
        LlmCompletion.CompleteAsync<ModelEssayGradesOutput>(
            _model,
            // Background work, and a grade is final: the configured effort, not a
            // latency-driven override.
            Call(AiTasks.EssayEvaluation, _prompts.ForEssays(request), AssessmentJsonSchemas.EssayGrades,
                request.Items.Count, effort: null),
            output => AiOutputVerifiers.EssayGrades(output, request),
            _maxFixes, _logger, cancellationToken);

    private EssayEvaluationResponse Map(EssayEvaluationRequest request, ModelEssayGradesOutput output)
    {
        var asked = request.Items.Select(i => i.ItemId).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<EssayEvaluationResult>(request.Items.Count);

        foreach (var grade in output.Results)
        {
            var itemId = grade.ItemId?.Trim();

            if (itemId is null || !asked.Contains(itemId) || !seen.Add(itemId))
            {
                _logger.LogWarning(
                    "The {Provider} path returned an unexpected or duplicate essay result; it was dropped.", _model.Provider);

                continue;
            }

            // Unknown status: omitted, which the backend reads as "unusable, retry later"
            // — never as Skipped, which would close the essay for good.
            if (NormalizeStatus(grade.Status) is not { } status)
                continue;

            results.Add(status == AiResultStatuses.Skipped
                ? new EssayEvaluationResult
                {
                    ItemId = itemId,
                    Status = AiResultStatuses.Skipped,
                    Reason = Clean(grade.Reason)
                }
                : new EssayEvaluationResult
                {
                    ItemId = itemId,
                    Status = AiResultStatuses.Ok,
                    // Passed through unclamped: an out-of-range grade is the backend's to
                    // reject (and retry), and silently clamping it would hide a model that
                    // ignored the scale.
                    Points = grade.Points,
                    Feedback = Clean(grade.Feedback),
                    // Monitoring only — and out of range it would make the WHOLE result
                    // unusable, so a model that wrote 1.2 is clamped rather than costing
                    // the child a valid grade.
                    Confidence = grade.Confidence is double c
                        ? Math.Round((decimal)Math.Clamp(c, 0, 1), 2, MidpointRounding.AwayFromZero)
                        : null
                });
        }

        return new EssayEvaluationResponse
        {
            ContractVersion = AiContract.Version,
            RequestId = request.RequestId.ToString(),
            Results = results
        };
    }

    private static EssayEvaluationResponse Declined(EssayEvaluationRequest request, IEnumerable<EssayRequestItem> items) => new()
    {
        ContractVersion = AiContract.Version,
        RequestId = request.RequestId.ToString(),
        Results = items
            .Select(i => new EssayEvaluationResult { ItemId = i.ItemId, Status = AiResultStatuses.Skipped, Reason = RefusalReason })
            .ToList()
    };

    // ----------------------------------------------------------------- plumbing

    private LlmCall Call(
        string feature,
        AssessmentPrompt prompt,
        Dictionary<string, System.Text.Json.JsonElement> schema,
        int items,
        LlmEffort? effort) =>
        new(
            Feature: feature,
            Preamble: prompt.Preamble,
            Context: prompt.Context,
            User: prompt.User,
            Schema: schema,
            Effort: effort,
            // Sized to the batch: thinking plus one result per item. A ceiling sized for
            // one answer would truncate a ten-question batch, and a truncated reply is a
            // failed call for every item in it.
            MaxTokens: Math.Min(_settings.EffectiveMaxTokens, 1_024 + 768 * Math.Max(1, items)));

    /// <summary>Ok | Skipped, case-insensitively; missing means Ok, as the contract says; anything else is null.</summary>
    private static string? NormalizeStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return AiResultStatuses.Ok;

        if (string.Equals(status.Trim(), AiResultStatuses.Ok, StringComparison.OrdinalIgnoreCase))
            return AiResultStatuses.Ok;

        if (string.Equals(status.Trim(), AiResultStatuses.Skipped, StringComparison.OrdinalIgnoreCase))
            return AiResultStatuses.Skipped;

        return null;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
