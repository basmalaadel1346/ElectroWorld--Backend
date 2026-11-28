using System.Text.Json.Serialization;

namespace Shared.Tutoring.Contracts;

/// <summary>
/// POST /api/tutor/conversation — one turn of a tutoring dialogue: the AI asks,
/// the child answers, the AI evaluates and asks again.
///
/// The service keeps NO state, so every turn resends the whole thread: the
/// question it asked last time, the feedback it gave, and the turn number. That
/// is why the Tutoring module persists a conversation — without a stored thread,
/// turn 2 would be indistinguishable from turn 1.
/// </summary>
public sealed class AiConversationRequest
{
    /// <summary>6–14. Required.</summary>
    [JsonPropertyName("age")]
    public int Age { get; init; }

    /// <summary>1 or 2. Required here, unlike the tutor endpoint.</summary>
    [JsonPropertyName("learning_level")]
    public int LearningLevel { get; init; }

    /// <summary>1–200. Required.</summary>
    [JsonPropertyName("current_lesson")]
    public string CurrentLesson { get; init; } = string.Empty;

    /// <summary>
    /// 1–100. Required, and checked against the service's electronics scope: an
    /// off-scope topic comes back as a redirect rather than a lesson.
    /// </summary>
    [JsonPropertyName("current_topic")]
    public string CurrentTopic { get; init; } = string.Empty;

    [JsonPropertyName("language")]
    public string Language { get; init; } = AiTutorLanguages.Arabic;

    /// <summary>Max 500.</summary>
    [JsonPropertyName("learning_objective")]
    public string LearningObjective { get; init; } = string.Empty;

    /// <summary>Max 5 (tighter than the tutor endpoint's 10).</summary>
    [JsonPropertyName("lesson_history")]
    public IReadOnlyList<string> LessonHistory { get; init; } = [];

    /// <summary>Max 5 (tighter than the tutor endpoint's 10).</summary>
    [JsonPropertyName("previous_mistakes")]
    public IReadOnlyList<string> PreviousMistakes { get; init; } = [];

    /// <summary>Max 1000. Empty on turn 1: there is no question yet.</summary>
    [JsonPropertyName("ai_question")]
    public string AiQuestion { get; init; } = string.Empty;

    /// <summary>
    /// Max 2000. UNTRUSTED text. Empty means "not answered yet", and the service
    /// then requires its own evaluation to be <c>not_answered</c>.
    /// </summary>
    [JsonPropertyName("child_answer")]
    public string ChildAnswer { get; init; } = string.Empty;

    /// <summary>Max 2000. The feedback the service gave on the previous turn.</summary>
    [JsonPropertyName("previous_feedback")]
    public string PreviousFeedback { get; init; } = string.Empty;

    /// <summary>
    /// 1–10. Prompt context only: the service has NO built-in stop, so the turn
    /// cap is ours to enforce. Above 10 is a 422.
    /// </summary>
    [JsonPropertyName("turn")]
    public int Turn { get; init; } = 1;

    /// <summary>
    /// Audience facts for the DIRECT Claude path. Never serialized — see
    /// <see cref="AiAudienceHint"/> for why the external service must not see it.
    /// </summary>
    [JsonIgnore]
    public AiAudienceHint? Audience { get; init; }
}

/// <summary>
/// One turn's outcome. Like the tutor endpoint, a failure is a 200 with
/// <see cref="FallbackRequired"/> = true, not an HTTP error.
/// </summary>
public sealed class AiConversationResponse
{
    [JsonPropertyName("feedback")]
    public string Feedback { get; init; } = string.Empty;

    /// <summary>See <see cref="AiAnswerEvaluations"/>.</summary>
    [JsonPropertyName("answer_evaluation")]
    public string AnswerEvaluation { get; init; } = string.Empty;

    /// <summary>See <see cref="AiNextActions"/>.</summary>
    [JsonPropertyName("next_action")]
    public string NextAction { get; init; } = string.Empty;

    /// <summary>Null when the service is not asking anything further.</summary>
    [JsonPropertyName("next_question")]
    public string? NextQuestion { get; init; }

    [JsonPropertyName("concept_understood")]
    public bool ConceptUnderstood { get; init; }

    [JsonPropertyName("confidence")]
    public double? Confidence { get; init; }

    [JsonPropertyName("fallback_required")]
    public bool FallbackRequired { get; init; }
}
