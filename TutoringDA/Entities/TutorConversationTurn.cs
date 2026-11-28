namespace TutoringDA.Entities;

/// <summary>
/// One exchange within a dialogue: what the AI asked, what the child answered,
/// and how the AI judged it.
///
/// Kept as its own table rather than folded into the conversation because the
/// whole thread is the useful artefact — a teacher reviewing where a child got
/// stuck, and the next turn's context. It also makes the turn number a unique key,
/// which is what makes a double-tapped Send idempotent.
///
/// ⚠️ <see cref="ChildAnswer"/> is a child's own words. It is never written to a
/// log, never included in an error message, and never sent anywhere except the AI
/// service call it belongs to.
/// </summary>
public class TutorConversationTurn
{
    public long Id { get; set; }

    public long TutorConversationId { get; set; }

    /// <summary>1-based. Unique within the conversation.</summary>
    public short TurnNumber { get; set; }

    /// <summary>What the AI asked at the start of this turn. Null on the opening turn.</summary>
    public string? AiQuestion { get; set; }

    /// <summary>The child's answer. Null on the opening turn, which only asks.</summary>
    public string? ChildAnswer { get; set; }

    /// <summary>The AI's reply to the answer.</summary>
    public string? Feedback { get; set; }

    /// <summary>correct | partially_correct | incorrect | unclear | off_topic | not_answered.</summary>
    public string? AnswerEvaluation { get; set; }

    /// <summary>ask_question | follow_up | retry | finish | redirect.</summary>
    public string? NextAction { get; set; }

    /// <summary>The question the AI asked for the NEXT turn, if any.</summary>
    public string? NextQuestion { get; set; }

    public bool ConceptUnderstood { get; set; }

    /// <summary>What the AI reported with its judgement. Monitoring only.</summary>
    public decimal? Confidence { get; set; }

    /// <summary>
    /// True when this turn is the service's fixed fallback rather than a real
    /// exchange — the model failed, or we could not reach it. Counted, because a
    /// dialogue that is mostly fallbacks is not a dialogue.
    /// </summary>
    public bool FallbackRequired { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual TutorConversation TutorConversation { get; set; } = null!;
}
