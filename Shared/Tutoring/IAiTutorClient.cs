using Shared.Tutoring.Contracts;

namespace Shared.Tutoring;

/// <summary>
/// The seven endpoints of the external AI service, as one contract. Implemented
/// in AIIntegration; consumed by TutoringBL, which never sees an HttpClient.
///
/// Three rules hold for every method here:
///
/// 1. **A failure is not an exception, on the endpoints that say so.** Tutor,
///    conversation, circuit hints and project help answer HTTP 200 with a
///    fallback message and <c>fallback_required = true</c>. Callers branch on
///    that field. A thrown exception means something else went wrong — the
///    network, a 5xx, a 422, or a malformed body.
///
/// 2. **A 422 is OUR bug, not the child's.** It means we sent something the
///    schema refuses. It is logged with the offending field and surfaces as a
///    fallback, never as a validation error shown to a child.
///
/// 3. **The service is stateless.** Everything it needs is in the request. None
///    of it may come from a client: see <see cref="ILearnerPseudonym"/> for why
///    even the learner id is ours to invent.
/// </summary>
public interface IAiTutorClient
{
    /// <summary>False while the service's base URL is not configured — callers skip the call entirely.</summary>
    bool IsConfigured { get; }

    /// <summary>
    /// GET /health. True when the service answered 200. Never throws: an
    /// unreachable service is the answer, not an error.
    /// </summary>
    Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default);

    /// <summary>POST /api/tutor — answer a question about electronics.</summary>
    Task<AiTutorResponse> AskAsync(AiTutorRequest request, CancellationToken cancellationToken = default);

    /// <summary>POST /api/tutor/conversation — one turn of a tutoring dialogue.</summary>
    Task<AiConversationResponse> ContinueConversationAsync(
        AiConversationRequest request, CancellationToken cancellationToken = default);

    /// <summary>POST /api/circuit/hints — hints for a failed circuit attempt.</summary>
    Task<AiCircuitHintResponse> GetCircuitHintsAsync(
        AiCircuitHintRequest request, CancellationToken cancellationToken = default);

    /// <summary>POST /api/projects/help — help with a hands-on project.</summary>
    Task<AiProjectHelpResponse> GetProjectHelpAsync(
        AiProjectHelpRequest request, CancellationToken cancellationToken = default);

    /// <summary>POST /api/home/recommendation — the two home-screen cards. Rule-based.</summary>
    Task<AiHomeRecommendationResponse> GetHomeRecommendationAsync(
        AiHomeRecommendationRequest request, CancellationToken cancellationToken = default);

    /// <summary>POST /api/games/recommendation — which game to offer next.</summary>
    Task<AiGameRecommendationResponse> GetGameRecommendationAsync(
        AiGameRecommendationRequest request, CancellationToken cancellationToken = default);
}
