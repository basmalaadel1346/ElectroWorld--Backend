namespace AssessmentBL.DTOs.LevelSkip
{
    /// <summary>GET /api/level-skip/{levelId} — whether the child may try to skip a level.</summary>
    public class LevelSkipStatusDto
    {
        public int LevelId { get; set; }

        /// <summary>Available | InProgress | Passed | Unavailable.</summary>
        public string Status { get; set; } = null!;

        /// <summary>The quiz to start. Null when Unavailable.</summary>
        public int? QuizId { get; set; }

        /// <summary>The open attempt, when one is in progress.</summary>
        public long? AttemptId { get; set; }

        /// <summary>Questions the challenge will ask.</summary>
        public int QuestionCount { get; set; }

        public int TimeLimitSeconds { get; set; }

        public byte Hearts { get; set; }

        /// <summary>Score needed to skip the level, for a run that keeps a heart.</summary>
        public decimal PassPercentage { get; set; }

        /// <summary>How many times this child has already tried. 0 the first time.</summary>
        public int PreviousAttempts { get; set; }

        /// <summary>
        /// Why it is <see cref="LevelSkipStatuses.Unavailable"/>: one of
        /// <see cref="LevelSkipUnavailableReasons"/>. Absent for every other status.
        /// </summary>
        public string? UnavailableReason { get; set; }

        /// <summary>
        /// With <c>NotEnoughQuestions</c>: the answerable questions the level's published
        /// lessons hold now ("7 of 10"). Absent otherwise.
        /// </summary>
        public int? AvailableQuestions { get; set; }

        /// <summary>With <c>NotEnoughQuestions</c>: the questions a full paper needs. Absent otherwise.</summary>
        public int? RequiredQuestions { get; set; }
    }

    /// <summary>
    /// Why a level-skip challenge is Unavailable, machine-readable, in the order they are
    /// checked. The app shows "not available"; an author reading the same answer learns what
    /// to fix.
    /// </summary>
    public static class LevelSkipUnavailableReasons
    {
        /// <summary>The level has no active LevelSkip quiz. An admin has to create and activate one.</summary>
        public const string NoQuiz = "NoQuiz";

        /// <summary>
        /// The level is not the one this learner is on, nor the one after it: a skip is
        /// proof of a level already reached, never a shortcut past levels not reached.
        /// </summary>
        public const string LevelNotReached = "LevelNotReached";

        /// <summary>No lesson of the level is visible to this learner (all drafts, hidden, or an archived chapter they never started).</summary>
        public const string NoPublishedLessons = "NoPublishedLessons";

        /// <summary>
        /// The visible lessons' active quizzes hold fewer answerable questions than a full
        /// paper; <c>availableQuestions</c> and <c>requiredQuestions</c> say how many.
        /// </summary>
        public const string NotEnoughQuestions = "NotEnoughQuestions";
    }

    /// <summary>What GET /api/level-skip/{levelId} tells the app to do.</summary>
    public static class LevelSkipStatuses
    {
        /// <summary>The challenge can be started now.</summary>
        public const string Available = "Available";

        /// <summary>An attempt is open: starting again resumes it.</summary>
        public const string InProgress = "InProgress";

        /// <summary>The level is already skipped (or finished normally). Nothing to do.</summary>
        public const string Passed = "Passed";

        /// <summary>No active level-skip quiz, or the level has nothing to sample.</summary>
        public const string Unavailable = "Unavailable";
    }
}
