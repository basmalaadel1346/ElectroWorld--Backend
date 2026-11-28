namespace TutoringBL.DTOs;

/// <summary>
/// POST /api/tutoring/ask — what a client may send.
///
/// Compare it with the AI service's own <c>TutorRequest</c>, which also accepts
/// age, learning level, lesson history, previous mistakes, XP and streak. **None
/// of those are here on purpose.** A client that could set them could rewrite who
/// the model thinks it is talking to — a child sending <c>age: 14</c> gets
/// explanations pitched past themselves, and one sending <c>learning_level: 2</c>
/// skips the scaffolding they need. They are filled from our own database, keyed by
/// the token's user.
///
/// What is left is the only thing a client legitimately owns: the child's words,
/// and which lesson they are looking at.
/// </summary>
public class AskTutorRequestDto
{
    /// <summary>
    /// The child's question. Required, 1–2000 characters after trimming. Untrusted
    /// text: it is passed to the AI as the question and nowhere else.
    /// </summary>
    public string Question { get; set; } = null!;

    /// <summary>
    /// The lesson the child is on, if any. Its title, description and content
    /// blocks are loaded and sent as material, which is the single biggest lever on
    /// answer quality. An unpublished or unknown lesson is ignored, not an error.
    /// </summary>
    public int? LessonId { get; set; }

    /// <summary>
    /// The concept on screen, if any. Worth sending: it unlocks the service's
    /// follow-up exception, so a bare "explain that again" is answered instead of
    /// being rejected as out of scope. Max 100 characters.
    /// </summary>
    public string? Topic { get; set; }
}

/// <summary>An answer from the tutor, or an honest account of why there isn't one.</summary>
public class TutorAnswerDto
{
    /// <summary>Always present and always safe to show — including for every non-Answered outcome.</summary>
    public string Answer { get; set; } = null!;

    /// <summary>
    /// Answered | Refused | Unavailable | QuotaExceeded | NotConfigured.
    ///
    /// Branch on THIS, not on the HTTP status: every one of them is a 200, because
    /// none of them is a server error. `Refused` in particular is a correct answer
    /// to a question that was unsafe or not about electronics — show it as the
    /// tutor speaking, not as a failure.
    /// </summary>
    public string Outcome { get; set; } = null!;

    /// <summary>What the AI reported with its answer, when it reported anything. Diagnostics only.</summary>
    public double? Confidence { get; set; }

    /// <summary>The language the answer is written in.</summary>
    public string Language { get; set; } = null!;

    /// <summary>
    /// Seconds to wait before asking again. Set only for `QuotaExceeded`, where it
    /// is how long until the exhausted window rolls over.
    /// </summary>
    public int? RetryAfterSeconds { get; set; }

    /// <summary>Questions the child may still ask today. Lets the app warn before the wall.</summary>
    public int CallsLeftToday { get; set; }
}

/// <summary>POST /api/tutoring/conversations — open a tutoring dialogue.</summary>
public class StartConversationRequestDto
{
    /// <summary>
    /// The lesson to hold the dialogue about. Its title becomes the dialogue's
    /// subject, and — when no <see cref="Topic"/> is given — its title is the topic
    /// too. Must be a published lesson.
    /// </summary>
    public int? LessonId { get; set; }

    /// <summary>
    /// The concept to work on. Required when no <see cref="LessonId"/> is sent,
    /// because the AI requires a topic and checks it against its electronics scope.
    /// Max 100 characters.
    /// </summary>
    public string? Topic { get; set; }

    /// <summary>What the child should get out of it. Optional, max 500 characters.</summary>
    public string? LearningObjective { get; set; }
}

/// <summary>POST /api/tutoring/conversations/{id}/answer — one turn.</summary>
public class AnswerConversationRequestDto
{
    /// <summary>
    /// The child's answer to the question the dialogue is waiting on. Required,
    /// 1–2000 characters after trimming. Untrusted text.
    /// </summary>
    public string Answer { get; set; } = null!;
}

/// <summary>
/// The state of a tutoring dialogue after the call that returned it. The same
/// shape for opening one, answering a turn, and reading one back, so a client has
/// one renderer.
/// </summary>
public class ConversationDto
{
    public long ConversationId { get; set; }

    /// <summary>Active | Finished | Abandoned. Only Active accepts another answer.</summary>
    public string Status { get; set; } = null!;

    /// <summary>The lesson this dialogue is about, when it has one.</summary>
    public int? LessonId { get; set; }

    public string Topic { get; set; } = null!;

    /// <summary>Turns the child has answered so far.</summary>
    public int TurnsTaken { get; set; }

    /// <summary>
    /// The cap. The AI service has no built-in stop, so this is ours; when
    /// TurnsTaken reaches it the dialogue is Finished whatever the AI suggested.
    /// </summary>
    public int MaxTurns { get; set; }

    /// <summary>
    /// The question the child should answer next, or absent when the dialogue is
    /// over. Send the answer to POST .../answer.
    /// </summary>
    public string? Question { get; set; }

    /// <summary>The AI's reply to the last answer. Absent on the opening turn.</summary>
    public string? Feedback { get; set; }

    /// <summary>
    /// correct | partially_correct | incorrect | unclear | off_topic |
    /// not_answered. Absent on the opening turn.
    /// </summary>
    public string? AnswerEvaluation { get; set; }

    /// <summary>
    /// ask_question | follow_up | retry | finish | redirect — what the AI suggests.
    /// Advisory: <see cref="Status"/> is what actually decides whether the dialogue
    /// continues.
    /// </summary>
    public string? NextAction { get; set; }

    /// <summary>The AI's verdict on whether the concept has landed.</summary>
    public bool ConceptUnderstood { get; set; }

    /// <summary>Answered | Refused | Unavailable | QuotaExceeded | NotConfigured — see <see cref="TutorAnswerDto.Outcome"/>.</summary>
    public string Outcome { get; set; } = null!;

    public string Language { get; set; } = null!;

    /// <summary>Set only for QuotaExceeded.</summary>
    public int? RetryAfterSeconds { get; set; }

    public int CallsLeftToday { get; set; }
}

/// <summary>
/// GET /api/tutoring/conversations — the learner's past dialogues, newest first.
///
/// Only what is still within the retention period: finished and abandoned dialogues
/// are deleted <see cref="RetentionDays"/> days after they end, so an old thread
/// disappearing from this list is the privacy policy working, not data loss.
/// </summary>
public class ConversationHistoryPageDto
{
    public List<ConversationSummaryDto> Items { get; set; } = new();

    public int Page { get; set; }

    public int PageSize { get; set; }

    public int TotalCount { get; set; }

    /// <summary>Days a finished dialogue is kept. 0 = kept indefinitely in this deployment.</summary>
    public int RetentionDays { get; set; }
}

/// <summary>One past dialogue, without its turns.</summary>
public class ConversationSummaryDto
{
    public long ConversationId { get; set; }

    /// <summary>Active | Finished | Abandoned.</summary>
    public string Status { get; set; } = null!;

    public int? LessonId { get; set; }

    /// <summary>The lesson title as it was when the dialogue started.</summary>
    public string LessonTitle { get; set; } = null!;

    public string Topic { get; set; } = null!;

    public int TurnsTaken { get; set; }

    public bool ConceptUnderstood { get; set; }

    /// <summary>The language the dialogue was held in.</summary>
    public string Language { get; set; } = null!;

    public DateTime StartedAt { get; set; }

    /// <summary>Absent while the dialogue is Active.</summary>
    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// When this dialogue will be deleted. Absent while Active (an active dialogue is
    /// never purged) or when the deployment keeps transcripts indefinitely.
    /// </summary>
    public DateTime? DeletesAt { get; set; }
}

/// <summary>GET /api/tutoring/conversations/{id} — one dialogue, turn by turn.</summary>
public class ConversationTranscriptDto
{
    public ConversationSummaryDto Conversation { get; set; } = null!;

    /// <summary>The question still waiting for an answer, when the dialogue is Active.</summary>
    public string? PendingQuestion { get; set; }

    /// <summary>Oldest first.</summary>
    public List<ConversationTurnDto> Turns { get; set; } = new();
}

public class ConversationTurnDto
{
    public int TurnNumber { get; set; }

    /// <summary>What the tutor asked. Absent on the opening turn.</summary>
    public string? Question { get; set; }

    /// <summary>The learner's own answer. Absent on the opening turn.</summary>
    public string? Answer { get; set; }

    /// <summary>The tutor's reply to the answer.</summary>
    public string? Feedback { get; set; }

    /// <summary>correct | partially_correct | incorrect | unclear | off_topic | not_answered.</summary>
    public string? AnswerEvaluation { get; set; }

    /// <summary>The question the tutor asked next, if any.</summary>
    public string? NextQuestion { get; set; }

    public bool ConceptUnderstood { get; set; }

    /// <summary>True when this turn was a fallback message rather than a real exchange.</summary>
    public bool IsFallback { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// DELETE /api/tutoring/conversations/{id} and DELETE /api/tutoring/history — what the
/// learner's own deletion removed. The rows are gone at once, before the retention purge
/// would have taken them.
/// </summary>
public class TutoringHistoryDeletedDto
{
    /// <summary>Dialogues deleted, each with all its turns.</summary>
    public int ConversationsDeleted { get; set; }

    /// <summary>Circuit-lab attempts deleted, each with its recorded faults. Always 0 for a single dialogue.</summary>
    public int CircuitAttemptsDeleted { get; set; }
}
