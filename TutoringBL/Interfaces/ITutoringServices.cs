using Shared.Common.Results;
using TutoringBL.DTOs;

namespace TutoringBL.Interfaces;

/// <summary>
/// The tutor: a question answered, and a dialogue held.
///
/// Every method takes the learner's id from the caller (which takes it from the
/// token) and NEVER from a request body, and every method returns a result rather
/// than throwing for an AI failure — a child who cannot be answered still gets a
/// sentence. Exceptions are reserved for things the caller got wrong: an unknown
/// conversation, a conversation that is not theirs, a blank question.
/// </summary>
public interface ITutorService
{
    /// <summary>One question, one answer. Costs one call from the learner's Tutor budget.</summary>
    Task<TutorAnswerDto> AskAsync(
        Guid userId, AskTutorRequestDto request, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a tutoring dialogue and returns its first question. A learner may have
    /// only one open at a time: an existing one that has gone idle is retired, and a
    /// live one is returned as-is rather than replaced.
    /// </summary>
    Task<ConversationDto> StartConversationAsync(
        Guid userId, StartConversationRequestDto request, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Answers the question a dialogue is waiting on and returns the next one.
    /// Idempotent under a double-tapped Send: the second call reports the turn that
    /// was saved instead of spending another AI call.
    /// </summary>
    Task<ConversationDto> AnswerAsync(
        Guid userId, long conversationId, AnswerConversationRequestDto request, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>The learner's open dialogue, or null when they have none.</summary>
    Task<ConversationDto?> GetActiveConversationAsync(
        Guid userId, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>Ends a dialogue early, at the child's request. Costs no AI call.</summary>
    Task<ConversationDto> EndConversationAsync(
        Guid userId, long conversationId, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>The learner's dialogues, newest first, within the retention period. Costs no AI call.</summary>
    Task<ConversationHistoryPageDto> ListConversationsAsync(
        Guid userId, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default);

    /// <summary>
    /// One of the learner's dialogues with every turn. 404 for a dialogue that is not
    /// theirs, exactly like one that does not exist. Costs no AI call.
    /// </summary>
    Task<ConversationTranscriptDto> GetConversationAsync(
        Guid userId, long conversationId, CancellationToken cancellationToken = default);
}

/// <summary>Help with the hands-on side: a circuit that will not work, a project that is stuck.</summary>
public interface IPracticeHelpService
{
    Task<CircuitHintsDto> GetCircuitHintsAsync(
        Guid userId, CircuitHintRequestDto request, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The learner reports which faults of one of their circuit attempts are now fixed —
    /// the explicit half of "did the hint work". NotFound for an attempt that is not theirs.
    /// </summary>
    Task<Result<CircuitAttemptOutcomeDto>> RecordCircuitOutcomeAsync(
        Guid userId, long attemptId, CircuitOutcomeRequestDto request, CancellationToken cancellationToken = default);

    Task<ProjectHelpDto> GetProjectHelpAsync(
        Guid userId, ProjectHelpRequestDto request, string? language = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// What to put in front of the child next: the two home cards, and a game.
///
/// Both always return something. The home screen of a learning app must never be
/// empty, so when the AI service cannot be reached these fall back to our own
/// implementation of the same documented rules and say so with
/// <c>isFallback</c>.
/// </summary>
public interface IRecommendationService
{
    Task<HomeRecommendationsDto> GetHomeAsync(
        Guid userId, string? language = null, CancellationToken cancellationToken = default);

    Task<GameRecommendationDto> GetGameAsync(
        Guid userId, string? language = null, CancellationToken cancellationToken = default);
}

/// <summary>Admin: is the AI service configured and answering?</summary>
public interface IAiServiceStatusService
{
    Task<AiServiceStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);
}
