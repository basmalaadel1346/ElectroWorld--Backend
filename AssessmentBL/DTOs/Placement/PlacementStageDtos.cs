using AssessmentBL.DTOs.QuizAttempt;

namespace AssessmentBL.DTOs.Placement
{
    /// <summary>
    /// One stage of the adaptive placement test, or — once the search has converged —
    /// the result.
    ///
    /// The test is served a few questions at a time and graded stage by stage. That is
    /// what caps it: instead of asking about every level (40 levels × 4 = 160 questions
    /// before a child can enter the app), it bisects to the first level the learner has
    /// not mastered in about six probes.
    ///
    /// Loop on <see cref="IsComplete"/>: while it is false, show
    /// <see cref="Questions"/> and post the answers back; when it is true, read
    /// <see cref="Result"/> and the placement is done.
    /// </summary>
    public class PlacementStageDto
    {
        public long AttemptId { get; set; }

        /// <summary>The quiz behind the attempt, for reference. The stage endpoints take the attempt id.</summary>
        public int QuizId { get; set; }

        /// <summary>The track the learner is being placed within.</summary>
        public int? TrackId { get; set; }

        /// <summary>1-based. Post the answers to .../stages/{stageNumber}/answer.</summary>
        public short StageNumber { get; set; }

        /// <summary>The level this stage is checking. Absent once complete.</summary>
        public int? LevelId { get; set; }

        /// <summary>Its title, so the child sees what is being checked rather than a number.</summary>
        public string? LevelTitle { get; set; }

        /// <summary>
        /// Questions asked so far, this stage included. Pair it with
        /// <see cref="MaxQuestions"/> for a progress bar the child can trust — the test
        /// genuinely cannot exceed it.
        /// </summary>
        public int QuestionsAsked { get; set; }

        /// <summary>
        /// The hard cap on the whole test. Not a target: the search stops and places the
        /// learner conservatively rather than asking one question past it.
        /// </summary>
        public int MaxQuestions { get; set; }

        /// <summary>
        /// Roughly how many stages are left, worst case. An ESTIMATE from the range the
        /// search still has to bisect — it can finish sooner, never later.
        /// </summary>
        public int EstimatedStagesRemaining { get; set; }

        /// <summary>The search has finished; read <see cref="Result"/>.</summary>
        public bool IsComplete { get; set; }

        /// <summary>
        /// Only when <see cref="IsComplete"/>. The placed level, the per-level
        /// breakdown, and how many lessons the placement completed.
        /// </summary>
        public PlacementResultDto? Result { get; set; }

        public string Language { get; set; } = null!;

        public bool LanguageFallbackApplied { get; set; }

        /// <summary>
        /// This stage's questions, in display order — never with the answer key. Empty
        /// once complete.
        /// </summary>
        public List<QuizQuestionForAttemptDto> Questions { get; set; } = new();
    }

    /// <summary>The answers to one placement stage. Same shape as any attempt's answers.</summary>
    public class AnswerPlacementStageDto
    {
        /// <summary>
        /// An answer for EVERY question of the stage, right or wrong. The backend grades
        /// each against the key frozen when the stage was served. A missing answer is a
        /// 400: a placement decision made from a partial stage would be wrong in a way
        /// the learner could not see.
        /// </summary>
        public List<QuizAttemptAnswerDto> Answers { get; set; } = new();
    }
}
