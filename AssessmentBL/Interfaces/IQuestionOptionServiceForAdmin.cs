using AssessmentBL.DTOs.Question;
using AssessmentBL.DTOs.QuestionOption;
using Shared.Content;

namespace AssessmentBL.Interfaces
{
    /// <summary>
    /// Every method takes the caller: a University admin reaches only the options of
    /// their own university's lesson and level quizzes (see QuizAuthoringScope).
    /// </summary>
    public interface IQuestionOptionServiceForAdmin
    {
        Task<IReadOnlyList<AdminQuestionOptionResponseDto>> GetByQuestionIdAsync(
            int questionId, ContentScopeActor actor, CancellationToken cancellationToken = default);

        Task<AdminQuestionOptionResponseDto> CreateOptionAsync(
            CreateQuestionOptionDto request, ContentScopeActor actor, CancellationToken cancellationToken = default);

        Task<AdminQuestionOptionResponseDto> UpdateOptionAsync(
            int optionId,
            UpdateQuestionOptionDto request, ContentScopeActor actor, CancellationToken cancellationToken = default);

        /// <summary>
        /// Moves the question's correct answer to another of its options in ONE
        /// transaction, replacing the four-request deactivate → edit → edit →
        /// activate dance. Returns the question's options in display order.
        /// </summary>
        Task<IReadOnlyList<AdminQuestionOptionResponseDto>> SetCorrectOptionAsync(
            int questionId,
            SetCorrectOptionDto request,
            ContentScopeActor actor,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Renumbers a question's options from the absolute ordered list of their
        /// ids. Idempotent: sending the same order twice changes nothing.
        /// </summary>
        Task<IReadOnlyList<AdminQuestionOptionResponseDto>> ReorderAsync(
            int questionId,
            IReadOnlyList<int> orderedOptionIds,
            ContentScopeActor actor,
            CancellationToken cancellationToken = default);

        Task DeleteOptionAsync(int optionId, ContentScopeActor actor, CancellationToken cancellationToken = default);
    }
}