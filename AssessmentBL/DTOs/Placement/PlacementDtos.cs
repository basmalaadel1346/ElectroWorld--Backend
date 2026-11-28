namespace AssessmentBL.DTOs.Placement
{
    /// <summary>GET /api/placement — whether the app should show the placement test.</summary>
    public class PlacementStatusDto
    {
        /// <summary>Required | Optional | InProgress | Completed | Unavailable.</summary>
        public string Status { get; set; } = null!;

        /// <summary>The active placement quiz. Null when Unavailable or Completed.</summary>
        public int? PlacementQuizId { get; set; }

        /// <summary>
        /// The track the learner is being placed within — the one they chose on the
        /// landing page. Null when they have not chosen yet, which is what
        /// <see cref="PlacementStatuses.TrackNotChosen"/> reports.
        /// </summary>
        public int? TrackId { get; set; }

        public string? TrackTitle { get; set; }

        /// <summary>
        /// The hard cap on the number of questions the test will ask. Worth showing
        /// before the child starts: "about 20 questions" is a promise the adaptive test
        /// can keep, and the old one could not.
        /// </summary>
        public int MaxQuestions { get; set; }

        /// <summary>The stage awaiting an answer, when Status is InProgress.</summary>
        public short? CurrentStageNumber { get; set; }

        /// <summary>Questions already asked in an in-progress test.</summary>
        public int QuestionsAsked { get; set; }

        /// <summary>The open attempt (InProgress) or the placing attempt (Completed).</summary>
        public long? AttemptId { get; set; }

        /// <summary>Only when Completed.</summary>
        public PlacementResultDto? Result { get; set; }
    }

    /// <summary>Where the learner was placed, and why.</summary>
    public class PlacementResultDto
    {
        /// <summary>The Content-module level to start the learner at.</summary>
        public int LevelId { get; set; }

        /// <summary>Null only if the level has since been deleted.</summary>
        public string? LevelTitle { get; set; }

        public int? LevelOrder { get; set; }

        /// <summary>
        /// Overall score of the placement attempt: Points of the correct answers ÷
        /// Points of all questions × 100, with the Points frozen at attempt start.
        /// </summary>
        public decimal ScorePercentage { get; set; }

        /// <summary>The per-level mastery threshold that was applied.</summary>
        public decimal PassPercentage { get; set; }

        public DateTime PlacedAt { get; set; }

        /// <summary>
        /// Lessons this placement marked complete: every lesson of every level the
        /// child was shown to have mastered, which are the levels BELOW
        /// <see cref="LevelId"/>. A child placed at level 3 has proven levels 1 and
        /// 2, so their lessons are done, not homework they never did.
        /// </summary>
        public int LessonsCompleted { get; set; }

        /// <summary>The track the learner was placed within.</summary>
        public int? TrackId { get; set; }

        /// <summary>Questions the test actually asked — the number that shows it stayed in budget.</summary>
        public int QuestionsAsked { get; set; }

        /// <summary>
        /// True when the search ran out of questions before it converged, so the
        /// placement is the conservative end of what was still in doubt. Rare, and
        /// worth surfacing: it is the difference between "the learner belongs here" and
        /// "this is as far as we could tell".
        /// </summary>
        public bool StoppedAtQuestionLimit { get; set; }

        /// <summary>
        /// EVERY level, easiest first — not only the ones the test managed to ask
        /// about. A level the child got entirely wrong, and a level with no
        /// placement questions at all, are both still here, with Assessed telling
        /// the two apart, so the app can draw the whole ladder instead of guessing
        /// which rungs the server left out.
        /// </summary>
        public List<PlacementLevelResultDto> Levels { get; set; } = new();
    }

    public class PlacementLevelResultDto
    {
        public int LevelId { get; set; }

        public string LevelTitle { get; set; } = null!;

        /// <summary>A count of questions, whatever their Points.</summary>
        public int QuestionsAsked { get; set; }

        /// <summary>A count of questions, whatever their Points.</summary>
        public int CorrectAnswers { get; set; }

        /// <summary>Sum of the Points of this level's questions, frozen at attempt start.</summary>
        public int TotalPoints { get; set; }

        /// <summary>Sum of the Points of this level's questions answered correctly.</summary>
        public int EarnedPoints { get; set; }

        /// <summary>EarnedPoints ÷ TotalPoints × 100, 2dp.</summary>
        public decimal ScorePercentage { get; set; }

        /// <summary>ScorePercentage reached PassPercentage. False whenever Assessed is false.</summary>
        public bool Mastered { get; set; }

        /// <summary>
        /// The adaptive test actually asked about this level. False for a level the
        /// bisection skipped over — which is most of them, and is the whole point: an
        /// unprobed level is not a level the learner failed.
        /// </summary>
        public bool Probed { get; set; }

        /// <summary>
        /// The test actually asked about this level (QuestionsAsked > 0). False
        /// means the level has no active assessment questions, so nothing could be
        /// concluded about it — which is why the child was never placed above it.
        /// </summary>
        public bool Assessed { get; set; }
    }
}
