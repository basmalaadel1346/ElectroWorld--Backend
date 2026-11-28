using System.ComponentModel.DataAnnotations;

namespace TutoringDA.Entities;

/// <summary>
/// One tutoring dialogue between a child and the AI.
///
/// It exists because the AI service is STATELESS: every turn must resend the
/// question it asked, the feedback it gave and the turn number. Without a stored
/// thread, turn 2 would be indistinguishable from turn 1 and the dialogue could
/// never progress.
///
/// A learner has at most one ACTIVE conversation at a time (see
/// UQ_TutorConversations_OneActivePerUser). That is a product decision — a child
/// holding three half-finished dialogues learns from none of them — and a cost
/// control: each turn is a model call.
///
/// UserId is a plain column with no foreign key, the same cross-module convention
/// Assessment uses for QuizAttempts.UserId.
/// </summary>
public class TutorConversation
{
    public long Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>
    /// Cross-module reference to LearningContent.Lessons, no FK. Null for a
    /// dialogue about a topic with no lesson behind it.
    /// </summary>
    public int? LessonId { get; set; }

    /// <summary>
    /// The lesson title as it stood when the dialogue started. Frozen for the same
    /// reason an attempt freezes its questions: the AI is resent this exact string
    /// on every turn, and a lesson renamed mid-dialogue would make the thread
    /// incoherent to the model.
    /// </summary>
    public string LessonTitle { get; set; } = null!;

    /// <summary>The concept under discussion. Checked against the service's electronics scope.</summary>
    public string Topic { get; set; } = null!;

    /// <summary>What the child is being asked to get out of it. Optional.</summary>
    public string? LearningObjective { get; set; }

    /// <summary>The language the whole dialogue is conducted in; it cannot change mid-thread.</summary>
    public string LanguageCode { get; set; } = null!;

    /// <summary>1 or 2, frozen at the start like the title.</summary>
    public byte LearningLevel { get; set; }

    /// <summary>Active | Finished | Abandoned. Only Active accepts another turn.</summary>
    public string Status { get; set; } = null!;

    /// <summary>
    /// Turns the child has actually answered. The next turn's number is this + 1,
    /// which is what the service is sent and what the turn cap is checked against.
    /// </summary>
    public short TurnsTaken { get; set; }

    /// <summary>The AI's verdict from the last turn — the dialogue's outcome.</summary>
    public bool ConceptUnderstood { get; set; }

    /// <summary>
    /// The question waiting for an answer, resent verbatim on the next turn. Null
    /// before the first turn and once the dialogue has finished.
    /// </summary>
    public string? PendingQuestion { get; set; }

    /// <summary>The feedback from the last turn, resent as previous_feedback.</summary>
    public string? LastFeedback { get; set; }

    public DateTime StartedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// Makes "take the next turn" happen exactly once under concurrency: two taps
    /// on Send cannot both advance the thread, because the second loses here.
    /// </summary>
    [Timestamp] public byte[] RowVersion { get; set; } = null!;

    public virtual ICollection<TutorConversationTurn> Turns { get; set; } = new List<TutorConversationTurn>();
}
