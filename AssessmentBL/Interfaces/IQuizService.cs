using AssessmentBL.DTOs.Quiz;
using AssessmentBL.DTOs.Quiz.Common;
using Shared.Content;
namespace AssessmentBL.Interfaces
{
    /// <summary>
    /// Every admin method takes the caller (<see cref="ContentScopeActor"/>): a University
    /// admin may author only the lesson and level quizzes of their own university (see
    /// QuizAuthoringScope), so no admin read or write can happen without saying who asks.
    /// </summary>
    public interface IQuizService
    {
        Task<QuizResponseDto> GetByIdAsync(int quizId, ContentScopeActor actor, CancellationToken cancellationToken = default);

        Task<PagedResult<QuizResponseDto>> GetAsync(QuizFilterDto filter, ContentScopeActor actor, CancellationToken cancellationToken = default);

        /// <summary>
        /// Child-facing: the active LessonQuiz of a published lesson, as a summary
        /// (title, question count, points). The questions themselves come from
        /// POST /api/quiz-attempts, which is the only place they are frozen.
        ///
        /// 404 when the lesson is unpublished or missing, 403 when it is locked for this
        /// learner — the same padlock GET /api/content/lessons/{id} answers with.
        /// </summary>
        Task<LessonQuizResponseDto> GetForLessonAsync(
            int lessonId,
            LessonGateActor actor,
            string? language = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Child-facing: the active LevelAssessment quiz of a level, by level id.
        /// 404 when the level is not one this learner may see, or has no active quiz with
        /// questions; 403 when the level is locked for them.
        /// </summary>
        Task<LevelQuizResponseDto> GetForLevelAsync(
            int levelId,
            LessonGateActor actor,
            string? language = null,
            CancellationToken cancellationToken = default);

        Task<QuizResponseDto> CreateAsync(CreateQuizDto request, ContentScopeActor actor, CancellationToken cancellationToken = default);

        Task<QuizResponseDto> UpdateAsync(int quizId, UpdateQuizDto request, ContentScopeActor actor, CancellationToken cancellationToken = default);

        Task SetActiveAsync(int quizId, bool isActive, ContentScopeActor actor, CancellationToken cancellationToken = default);
    }
}