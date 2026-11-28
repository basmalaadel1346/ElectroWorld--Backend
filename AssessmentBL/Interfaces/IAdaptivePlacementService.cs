using AssessmentBL.DTOs.Placement;

namespace AssessmentBL.Interfaces
{
    /// <summary>
    /// The placement test, served and graded a few questions at a time.
    ///
    /// Adaptive because the exhaustive version could not scale: sampling every level
    /// at four questions each puts 160 questions between a new learner and a
    /// forty-level app, which in practice means the test is never completed. This one
    /// bisects to the first level the learner has not mastered — about six probes for
    /// forty levels — under a hard question cap.
    /// </summary>
    public interface IAdaptivePlacementService
    {
        /// <summary>
        /// Whether to show the test, and where the learner is in it.
        ///
        /// `TrackNotChosen` comes first and means exactly that: there is nothing to place
        /// them within until they have picked a track on the landing page.
        /// </summary>
        Task<PlacementStatusDto> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Starts the test and returns its first stage, or RESUMES an open one — a
        /// double-tapped Start must not discard the stages already answered.
        /// </summary>
        Task<PlacementStageDto> StartAsync(
            Guid userId, string? language = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// Grades one stage and returns the next, or the final placement.
        ///
        /// Loop on <c>IsComplete</c>. Answering a stage that was already graded returns
        /// the stage actually waiting, so a repeated Send is harmless.
        /// </summary>
        Task<PlacementStageDto> AnswerStageAsync(
            Guid userId,
            long attemptId,
            short stageNumber,
            AnswerPlacementStageDto request,
            string? language = null,
            CancellationToken cancellationToken = default);

        /// <summary>A stored placement, as the app renders it. Null when the attempt placed nobody.</summary>
        Task<PlacementResultDto?> DescribeAsync(long attemptId, CancellationToken cancellationToken = default);
    }
}
