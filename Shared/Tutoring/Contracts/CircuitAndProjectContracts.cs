using System.Text.Json.Serialization;

namespace Shared.Tutoring.Contracts;

/// <summary>
/// POST /api/circuit/hints — hints for a failed circuit-building attempt.
///
/// ⚠️ Only the schema of this endpoint is confirmed. Whether it calls a model,
/// and what safety or scope checks gate it, was not documented — so the Tutoring
/// module applies its OWN output checks to the hints it returns rather than
/// assuming the service guards them the way the tutor endpoint does.
/// </summary>
public sealed class AiCircuitHintRequest
{
    /// <summary>
    /// 1–100 characters. A PSEUDONYM, never our user id: see
    /// <c>Shared/Tutoring/ILearnerPseudonym</c>. The service is a third party and
    /// this field is the only learner identifier it ever receives.
    /// </summary>
    [JsonPropertyName("learner_id")]
    public string LearnerId { get; init; } = string.Empty;

    /// <summary>
    /// 1–100 characters. What the child was trying to build or wire — SERVER-VALIDATED:
    /// a catalogue concept, the learner's current lesson title, or (when the app sent
    /// anything else) the concept of the most severe reported fault. Never client free
    /// text, so it is safe in a prompt.
    /// </summary>
    [JsonPropertyName("concept")]
    public string Concept { get; init; } = string.Empty;

    /// <summary>
    /// Max 20 items. Codes are from the live circuit catalogue
    /// (<c>Tutoring.CircuitErrorTypes</c>) and the message, concept and severity are the
    /// catalogue's own — never the client's text.
    /// </summary>
    [JsonPropertyName("errors")]
    public IReadOnlyList<AiCircuitError> Errors { get; init; } = [];

    /// <summary>
    /// Which of <see cref="Errors"/> this learner also hit in an EARLIER attempt within
    /// <c>Tutoring:LabErrorWindowDays</c>, fixed since or not. Null (omitted) when none.
    ///
    /// Sent to both paths since 2026-10-05. It used to be <c>[JsonIgnore]</c>, which meant
    /// only the direct path could say "this one has caught you before" — the two paths
    /// answered the same learner differently. One request object, read whole by both, is
    /// the rule now; <c>Tutoring.Tests</c> fails if the direct prompt reads a field that is
    /// not on the wire.
    /// </summary>
    [JsonPropertyName("previously_seen_codes")]
    public IReadOnlyList<string>? PreviouslySeenCodes { get; init; }

    /// <summary>
    /// The subset of <see cref="PreviouslySeenCodes"/> still UNRESOLVED from that earlier
    /// attempt: the learner did not report it fixed and no later attempt showed it gone.
    /// Distinct from "seen before" on purpose — a fault that keeps coming back after being
    /// fixed is a habit to name, while one that was never fixed means the last hint did not
    /// land and a different explanation is needed. Null (omitted) when none.
    /// </summary>
    [JsonPropertyName("unresolved_codes")]
    public IReadOnlyList<string>? UnresolvedCodes { get; init; }

    /// <summary>
    /// Audience facts for the DIRECT Claude path. Never serialized — see
    /// <see cref="AiAudienceHint"/> for why the external service must not see it.
    /// </summary>
    [JsonIgnore]
    public AiAudienceHint? Audience { get; init; }
}

public sealed class AiCircuitError
{
    /// <summary>1–100 characters. Required. A stable code from the circuit simulator.</summary>
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    /// <summary>Max 500 characters.</summary>
    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    /// <summary>
    /// Low | Medium | High, from the catalogue (since 2026-10-05). High faults would damage
    /// a part in a real circuit, so they are the ones a hint should lead with.
    /// </summary>
    [JsonPropertyName("severity")]
    public string? Severity { get; init; }

    /// <summary>The catalogue concept the fault exercises, e.g. "polarity" (since 2026-10-05).</summary>
    [JsonPropertyName("concept")]
    public string? Concept { get; init; }
}

public sealed class AiCircuitHintResponse
{
    [JsonPropertyName("hints")]
    public IReadOnlyList<string> Hints { get; init; } = [];

    /// <summary>
    /// 0–1. Note the service's documented default for THIS endpoint is 1, not the
    /// 0.75 of tutor and project help — which is exactly why it is nullable here
    /// and normalized per endpoint rather than by shared client code.
    /// </summary>
    [JsonPropertyName("confidence")]
    public double? Confidence { get; init; }

    [JsonPropertyName("fallback_required")]
    public bool FallbackRequired { get; init; }
}

/// <summary>
/// POST /api/projects/help — help with a hands-on project the child is building.
///
/// ⚠️ Schema confirmed, internal flow not. Do not assume it applies the tutor
/// endpoint's safety and scope guardrails; the Tutoring module checks the output
/// itself.
/// </summary>
public sealed class AiProjectHelpRequest
{
    /// <summary>1–2000 characters. UNTRUSTED text.</summary>
    [JsonPropertyName("question")]
    public string Question { get; init; } = string.Empty;

    /// <summary>6–14.</summary>
    [JsonPropertyName("age")]
    public int Age { get; init; }

    [JsonPropertyName("language")]
    public string Language { get; init; } = AiTutorLanguages.Arabic;

    /// <summary>1 or 2. The service defaults it to 1.</summary>
    [JsonPropertyName("learning_level")]
    public int LearningLevel { get; init; } = 1;

    /// <summary>Max 4000.</summary>
    [JsonPropertyName("project_context")]
    public string ProjectContext { get; init; } = string.Empty;

    /// <summary>Max 10.</summary>
    [JsonPropertyName("lesson_history")]
    public IReadOnlyList<string> LessonHistory { get; init; } = [];

    /// <summary>Max 500.</summary>
    [JsonPropertyName("project_goal")]
    public string ProjectGoal { get; init; } = string.Empty;

    /// <summary>Max 500.</summary>
    [JsonPropertyName("current_step")]
    public string CurrentStep { get; init; } = string.Empty;

    /// <summary>Max 30.</summary>
    [JsonPropertyName("components")]
    public IReadOnlyList<string> Components { get; init; } = [];

    /// <summary>Max 10.</summary>
    [JsonPropertyName("previous_attempts")]
    public IReadOnlyList<string> PreviousAttempts { get; init; } = [];

    /// <summary>Max 10.</summary>
    [JsonPropertyName("previous_mistakes")]
    public IReadOnlyList<string> PreviousMistakes { get; init; } = [];

    /// <summary>Prompt context only; the AI computes no gamification state.</summary>
    [JsonPropertyName("current_level")]
    public int? CurrentLevel { get; init; }

    /// <summary>Prompt context only.</summary>
    [JsonPropertyName("xp")]
    public int? Xp { get; init; }

    /// <summary>Prompt context only.</summary>
    [JsonPropertyName("streak_days")]
    public int? StreakDays { get; init; }

    /// <summary>
    /// Audience facts for the DIRECT Claude path. Never serialized — see
    /// <see cref="AiAudienceHint"/> for why the external service must not see it.
    /// </summary>
    [JsonIgnore]
    public AiAudienceHint? Audience { get; init; }
}

public sealed class AiProjectHelpResponse
{
    [JsonPropertyName("answer")]
    public string Answer { get; init; } = string.Empty;

    /// <summary>0–1. Documented default 0.75.</summary>
    [JsonPropertyName("confidence")]
    public double? Confidence { get; init; }

    [JsonPropertyName("fallback_required")]
    public bool FallbackRequired { get; init; }
}
