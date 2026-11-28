namespace AssessmentDA.Entities;

/// <summary>
/// One probe of the adaptive placement test: the questions asked about a single
/// level, and what they showed.
///
/// **Why this table exists.** Adaptive placement serves its questions a few at a
/// time, so the backend has to know which questions belong to the stage currently
/// awaiting an answer. It cannot be derived from the attempt alone: only WRONG
/// answers are stored, so "answered correctly" and "not answered yet" look
/// identical in QuizAttemptMistakes, and insertion order of the snapshot rows is
/// not something SQL Server guarantees for a batched insert.
///
/// Making the stage explicit also makes the search state explicit. The bisection in
/// <c>PlacementSearch</c> is a pure function of these rows — the level each probe
/// asked about and whether it was mastered — so there is no search cursor to
/// persist, go stale, or disagree with the answers.
///
/// The stage awaiting an answer is the one with <see cref="Mastered"/> still null.
/// </summary>
public partial class UserPlacementStage
{
    public long Id { get; set; }

    public long QuizAttemptId { get; set; }

    /// <summary>1-based. Unique within the attempt.</summary>
    public short StageNumber { get; set; }

    /// <summary>
    /// The level this stage probes. Loose reference to LearningContent.Levels — no
    /// FK, the same convention as Quizzes.LevelId. Unique within the attempt: the
    /// search never asks about a level twice.
    /// </summary>
    public int LevelId { get; set; }

    /// <summary>
    /// The level's position in its track's ladder when the stage was created, 0-based.
    /// Frozen because the bisection works in ranks, and an admin reordering levels
    /// mid-test would otherwise change what the earlier answers meant.
    /// </summary>
    public short LevelRank { get; set; }

    public short QuestionsAsked { get; set; }

    /// <summary>Null until the stage is graded.</summary>
    public short? CorrectAnswers { get; set; }

    /// <summary>Sum of the Points of this stage's questions, frozen at attempt start.</summary>
    public short TotalPoints { get; set; }

    /// <summary>Null until graded.</summary>
    public short? EarnedPoints { get; set; }

    /// <summary>Earned ÷ total × 100, 2dp. Null until graded.</summary>
    public decimal? ScorePercentage { get; set; }

    /// <summary>
    /// Whether the learner cleared this level's threshold. **Null means the stage is
    /// still awaiting an answer** — which is how the service finds the current stage,
    /// and why it is nullable rather than defaulted to false.
    /// </summary>
    public bool? Mastered { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? GradedAt { get; set; }

    public virtual QuizAttempt QuizAttempt { get; set; } = null!;
}
