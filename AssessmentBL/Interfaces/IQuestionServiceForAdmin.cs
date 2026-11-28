using AssessmentBL.DTOs.Question;
using Shared.Content;

namespace AssessmentBL.Interfaces
{
    /// <summary>
    /// Every method takes the caller: a University admin reaches only the questions of
    /// their own university's lesson and level quizzes (see QuizAuthoringScope).
    /// </summary>
    public interface IQuestionServiceForAdmin
    {
        Task<IReadOnlyList<AdminQuestionResponseDto>> GetByQuizIdAsync(int quizId, ContentScopeActor actor, CancellationToken cancellationToken = default);

        Task<AdminQuestionResponseDto> GetByQuestionIdAsync(int questionId, ContentScopeActor actor, CancellationToken cancellationToken = default);

        Task<AdminQuestionResponseDto> CreateQuestionAsync(
            CreateQuestionDto request, ContentScopeActor actor, CancellationToken cancellationToken = default);

        Task<AdminQuestionResponseDto> UpdateQuestionAsync(
            int questionId,
            UpdateQuestionDto request, ContentScopeActor actor, CancellationToken cancellationToken = default);

        /// <summary>
        /// Renumbers a quiz's questions from the absolute ordered list of their
        /// ids. Idempotent: sending the same order twice changes nothing.
        /// </summary>
        Task<IReadOnlyList<AdminQuestionResponseDto>> ReorderAsync(
            int quizId,
            IReadOnlyList<int> orderedQuestionIds,
            ContentScopeActor actor,
            CancellationToken cancellationToken = default);

        Task SetActiveAsync(int questionId, bool isActive, ContentScopeActor actor, CancellationToken cancellationToken = default);
    }
}