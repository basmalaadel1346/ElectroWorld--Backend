using System.Text.Json.Serialization;

namespace Shared.Tutoring.Contracts;

/// <summary>
/// POST /api/tutor — answer a child's question, restricted to Electronics
/// Fundamentals.
///
/// Every property name here is the AI service's, spelled its way (snake_case);
/// that is why each one carries an explicit <see cref="JsonPropertyNameAttribute"/>
/// rather than relying on a naming policy. The service is STATELESS: everything
/// it needs to know about the learner is in this object, assembled by us on every
/// call.
///
/// Nothing on this type may be filled from a client request. The learner's age,
/// level, history and mistakes come from our own database, keyed by the token's
/// user — a child who could set their own <c>age</c> or <c>learning_level</c>
/// could talk the model out of its age-appropriate framing.
/// </summary>
public sealed class AiTutorRequest
{
    /// <summary>The child's question. 1–2000 characters. UNTRUSTED text.</summary>
    [JsonPropertyName("question")]
    public string Question { get; init; } = string.Empty;

    /// <summary>6–14. Drives the explanation style; outside that range is a 422.</summary>
    [JsonPropertyName("age")]
    public int Age { get; init; }

    /// <summary>male | female | neutral. Affects Arabic phrasing.</summary>
    [JsonPropertyName("gender")]
    public string Gender { get; init; } = AiTutorGenders.Neutral;

    [JsonPropertyName("language")]
    public string Language { get; init; } = AiTutorLanguages.Arabic;

    /// <summary>Max 10; the service uses the last 5.</summary>
    [JsonPropertyName("lesson_history")]
    public IReadOnlyList<string> LessonHistory { get; init; } = [];

    /// <summary>Max 10; the service uses the last 5.</summary>
    [JsonPropertyName("previous_mistakes")]
    public IReadOnlyList<string> PreviousMistakes { get; init; } = [];

    /// <summary>
    /// 1 or 2, or null. Worth sending: omitted, the model is explicitly told not
    /// to guess it, which costs the answer its pitch.
    /// </summary>
    [JsonPropertyName("learning_level")]
    public int? LearningLevel { get; init; }

    /// <summary>Max 200.</summary>
    [JsonPropertyName("current_lesson")]
    public string CurrentLesson { get; init; } = string.Empty;

    /// <summary>
    /// Max 100. Sending it enables the service's "explain this" follow-up
    /// exception, so a bare "explain that again" is answered instead of being
    /// rejected as out of scope.
    /// </summary>
    [JsonPropertyName("current_topic")]
    public string CurrentTopic { get; init; } = string.Empty;

    /// <summary>Max 500.</summary>
    [JsonPropertyName("learning_objective")]
    public string LearningObjective { get; init; } = string.Empty;

    /// <summary>Admin-authored lesson material. TRUSTED content from our database.</summary>
    [JsonPropertyName("lesson_content")]
    public AiLessonContent? LessonContent { get; init; }

    /// <summary>
    /// Prompt context only. The AI never computes XP, levels or streaks — that
    /// stays in the Gamification module.
    /// </summary>
    [JsonPropertyName("current_level")]
    public int? CurrentLevel { get; init; }

    /// <summary>Prompt context only. See <see cref="CurrentLevel"/>.</summary>
    [JsonPropertyName("xp")]
    public int? Xp { get; init; }

    /// <summary>Prompt context only. See <see cref="CurrentLevel"/>.</summary>
    [JsonPropertyName("streak_days")]
    public int? StreakDays { get; init; }

    /// <summary>
    /// Audience facts for the DIRECT Claude path. Never serialized — see
    /// <see cref="AiAudienceHint"/> for why the external service must not see it.
    /// </summary>
    [JsonIgnore]
    public AiAudienceHint? Audience { get; init; }
}

/// <summary>
/// The lesson the child is on, as material for the answer. Assembled from the
/// Content module; the service truncates the whole thing at 10,000 characters
/// before it reaches the prompt, so we trim to the documented per-field limits
/// first rather than letting it decide what to cut.
/// </summary>
public sealed class AiLessonContent
{
    [JsonPropertyName("id")]
    public int? Id { get; init; }

    [JsonPropertyName("levelId")]
    public int? LevelId { get; init; }

    /// <summary>Max 200.</summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    /// <summary>Max 1000.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>Max 50 items; the service uses the first 20.</summary>
    [JsonPropertyName("contents")]
    public IReadOnlyList<AiLessonContentItem> Contents { get; init; } = [];

    /// <summary>Max 10.</summary>
    [JsonPropertyName("key_concepts")]
    public IReadOnlyList<string> KeyConcepts { get; init; } = [];

    /// <summary>Max 10.</summary>
    [JsonPropertyName("prerequisites")]
    public IReadOnlyList<string> Prerequisites { get; init; } = [];

    /// <summary>Max 5.</summary>
    [JsonPropertyName("examples")]
    public IReadOnlyList<string> Examples { get; init; } = [];

    /// <summary>Max 2000.</summary>
    [JsonPropertyName("context_text")]
    public string? ContextText { get; init; }
}

public sealed class AiLessonContentItem
{
    [JsonPropertyName("id")]
    public int? Id { get; init; }

    /// <summary>Max 50. The service uses it as a prefix for the content below.</summary>
    [JsonPropertyName("contentTypeName")]
    public string? ContentTypeName { get; init; }

    /// <summary>Max 5000. An empty item is ignored by the service.</summary>
    [JsonPropertyName("content")]
    public string? Content { get; init; }

    /// <summary>
    /// Max 1000, and the service does NOT put it in the prompt. We leave it out
    /// entirely: our media URLs are server-relative paths the AI cannot fetch, so
    /// sending them would be payload that buys nothing and leaks our layout.
    /// </summary>
    [JsonPropertyName("mediaUrl")]
    public string? MediaUrl { get; init; }
}

/// <summary>
/// POST /api/tutor response.
///
/// ⚠️ A failure is NOT an HTTP error. The service answers 200 with a fallback
/// message and <see cref="FallbackRequired"/> = true, so callers must branch on
/// that field and never on the status code.
/// </summary>
public sealed class AiTutorResponse
{
    [JsonPropertyName("answer")]
    public string Answer { get; init; } = string.Empty;

    /// <summary>
    /// 0–1. Null only when the service omitted it; its documented default for
    /// this endpoint is 0.75. Left nullable on purpose rather than defaulted
    /// here, so a caller can tell "the service said nothing" from "the service
    /// said 0.75".
    ///
    /// Observed values: 1.0 for a refusal (unsafe or out of scope), 0.8 for a
    /// successful answer, 0.0 for a failure.
    /// </summary>
    [JsonPropertyName("confidence")]
    public double? Confidence { get; init; }

    /// <summary>
    /// True when the answer is the service's fixed fallback text rather than a
    /// real explanation. It is NOT set for a refusal: an unsafe or out-of-scope
    /// question is answered deliberately, with confidence 1.0.
    /// </summary>
    [JsonPropertyName("fallback_required")]
    public bool FallbackRequired { get; init; }
}
