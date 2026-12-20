using AssessmentBL.DTOs.LevelSkip;
using AssessmentBL.DTOs.QuizAttempt;
using Shared.Content;

namespace AssessmentBL.Interfaces
{
    public interface ILevelSkipService
    {
        /// <summary>
        /// Whether the level-skip challenge is offered for a level, and on what
        /// terms (questions, clock, hearts, pass mark).
        /// </summary>
        Task<LevelSkipStatusDto> GetStatusAsync(
            int levelId,
            LessonGateActor actor,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Starts the challenge, or resumes the learner's open one. Submitted like
        /// any attempt (POST /api/quiz-attempts/{id}/submit); the result carries
        /// the verdict in levelSkip.
        /// </summary>
        Task<QuizAttemptResponseDto> StartAsync(
            int levelId,
            LessonGateActor actor,
            string? language = null,
            CancellationToken cancellationToken = default);
    }
}
