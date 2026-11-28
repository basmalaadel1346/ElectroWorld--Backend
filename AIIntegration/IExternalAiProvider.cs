using Shared.Assessment.AI;

namespace AIIntegration;

/// <summary>
/// The assessment seam: hints after a submission, the Hint button, and essay grading.
///
/// Implementations, wired in <c>DependencyInjection</c> exactly the way the tutoring
/// seam's are: the external FastAPI service (<c>HttpExternalAiProvider</c>), a model
/// directly — Gemini, Claude or a learner's own key — (<c>Assessment.DirectExternalAiProvider</c>),
/// and the router that runs each audience's route over them
/// (<c>Routing.RoutedExternalAiProvider</c>). Nothing in
/// AssessmentBL knows there is more than one.
///
/// Every implementation honours the same contract (docs/AI_INTEGRATION_CONTRACT.md):
/// per-item <c>Ok</c>/<c>Skipped</c> results, and an EXCEPTION — never a Skipped — for a
/// failure that is worth retrying, because Skipped closes an essay for good.
/// </summary>
internal interface IExternalAiProvider
{
    /// <summary>
    /// True when this provider can produce hints (both hint tasks). Per task rather than
    /// per provider, because the FastAPI path configures the hint and essay endpoints
    /// separately and a deployment may have one without the other.
    /// </summary>
    bool SupportsHints { get; }

    /// <summary>True when this provider can grade essays.</summary>
    bool SupportsEssayEvaluation { get; }

    Task<GenerateHintsResponse> GenerateHintsAsync(
        GenerateHintsRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>One question, on demand, escalating — the Hint button.</summary>
    Task<HintResponse> RequestHintAsync(
        HintRequest request,
        CancellationToken cancellationToken = default);

    Task<EssayEvaluationResponse> EvaluateEssaysAsync(
        EssayEvaluationRequest request,
        CancellationToken cancellationToken = default);
}
