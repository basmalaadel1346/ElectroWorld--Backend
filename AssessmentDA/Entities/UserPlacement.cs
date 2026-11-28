using System;
using System.Collections.Generic;

namespace AssessmentDA.Entities;

/// <summary>
/// The level a learner was placed at by the first-run placement test. One row
/// per user, written in the same transaction that completes the placement
/// attempt.
/// </summary>
public partial class UserPlacement
{
    public long Id { get; set; }

    public Guid UserId { get; set; }

    public long QuizAttemptId { get; set; }

    /// <summary>
    /// Loose reference to LearningContent.Levels — no FK, the same convention
    /// as Quizzes.LevelId.
    /// </summary>
    public int PlacedLevelId { get; set; }

    /// <summary>
    /// The curriculum the learner was placed WITHIN. Placement is per track: a
    /// university student takes Circuits 1 and Logic 1 independently and is placed
    /// separately in each, so the uniqueness rule is one placement per
    /// (learner, track) rather than one per learner.
    ///
    /// Nullable only for rows written before tracks existed; migration 006 assigns
    /// those to the seeded "kids" track.
    /// </summary>
    public int? TrackId { get; set; }

    /// <summary>
    /// Questions the adaptive test actually asked. Worth storing: it is the number
    /// that shows the test stayed inside its budget, and it cannot be recovered from
    /// the snapshot once a level's questions change.
    /// </summary>
    public short QuestionsAsked { get; set; }

    /// <summary>
    /// True when the search stopped because it hit the question cap rather than
    /// because it converged. Such a placement is deliberately conservative, and
    /// knowing that is the difference between "the learner belongs here" and "this is
    /// as far as we could tell".
    /// </summary>
    public bool StoppedAtQuestionLimit { get; set; }

    public decimal ScorePercentage { get; set; }

    /// <summary>
    /// The mastery threshold in force when the learner was placed, so the
    /// per-level breakdown always explains the stored level even if the setting
    /// changes later.
    /// </summary>
    public byte PassPercentage { get; set; }

    public DateTime PlacedAt { get; set; }

    public virtual QuizAttempt QuizAttempt { get; set; } = null!;
}
