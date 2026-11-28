namespace TutoringBL.DTOs;

/// <summary>
/// GET /api/tutoring/home — the two home-screen cards.
///
/// There is no request DTO: the whole learner picture is assembled server-side, so
/// the endpoint takes nothing but the token and an optional language.
/// </summary>
public class HomeRecommendationsDto
{
    /// <summary>Resume where the child left off.</summary>
    public HomeCardDto ContinueLearning { get; set; } = new();

    /// <summary>Today's one thing to do.</summary>
    public HomeCardDto DailyMission { get; set; } = new();

    /// <summary>
    /// True when these cards came from our own rules rather than the AI service —
    /// it was unreachable, unconfigured, or out of quota. The cards are still
    /// usable; this says not to trust them as personalised.
    /// </summary>
    public bool IsFallback { get; set; }

    public string Language { get; set; } = null!;
}

public class HomeCardDto
{
    /// <summary>continue_learning | daily_mission — which card this is.</summary>
    public string Action { get; set; } = null!;

    /// <summary>
    /// The card's heading, in <see cref="HomeRecommendationsDto.Language"/>.
    ///
    /// ⚠️ Rewritten by us, not passed through. The AI service's home endpoint has no
    /// language field and returns hard-coded ENGLISH text, which is unusable in an
    /// Arabic-first kids' app. We keep its machine-readable decision — the concept,
    /// the activity type, the next action — and write the sentence ourselves.
    /// </summary>
    public string Title { get; set; } = null!;

    /// <summary>What the card is about: a topic name, or a lesson title.</summary>
    public string TargetConcept { get; set; } = null!;

    /// <summary>lesson | practice | challenge | game | lab — what opening it starts.</summary>
    public string ActivityType { get; set; } = null!;

    /// <summary>Why this card, in the response's language. Rewritten by us, like <see cref="Title"/>.</summary>
    public string Reason { get; set; } = null!;

    /// <summary>
    /// continue | start_challenge | practice | play_game | start_lab — the button's
    /// behaviour. Always the one that matches <see cref="ActivityType"/>
    /// (lesson → continue, practice → practice, challenge → start_challenge,
    /// game → play_game, lab → start_lab), whichever path produced the card.
    /// </summary>
    public string NextAction { get; set; } = null!;

    /// <summary>
    /// The lesson to open, when the card points at one. Resolved by us: the AI
    /// service deals in concept names and knows nothing of our lesson ids.
    /// </summary>
    public int? LessonId { get; set; }

    /// <summary>
    /// Lab cards only: the catalogue code of the fault to practise — the learner's most
    /// relevant recent circuit error. <see cref="TargetConcept"/> is that fault's concept.
    /// </summary>
    public string? TargetErrorCode { get; set; }

    /// <summary>Lab cards only: the fault's child-readable label, in the response language.</summary>
    public string? TargetErrorTitle { get; set; }

    /// <summary>Lab cards only: Low | Medium | High.</summary>
    public string? TargetErrorSeverity { get; set; }

    /// <summary>
    /// Lab cards only: the learner's latest attempt with that fault — reopen it in the
    /// simulator, and report the fix to <c>POST /api/tutoring/circuit-attempts/{id}/outcome</c>.
    /// </summary>
    public long? TargetAttemptId { get; set; }
}

/// <summary>GET /api/tutoring/game — which game to offer next.</summary>
public class GameRecommendationDto
{
    /// <summary>
    /// matching | memory | sort | find_mistake | component_catch | circuit_builder |
    /// drag_drop.
    ///
    /// Validated against that list before it reaches you: the AI service's selection
    /// logic is undocumented, so an unrecognised value is treated as no
    /// recommendation rather than passed on as a game the app cannot open.
    /// </summary>
    public string GameType { get; set; } = null!;

    /// <summary>The concept the game should drill.</summary>
    public string TargetConcept { get; set; } = null!;

    /// <summary>Why this game, in the response's language. Rewritten by us — see <see cref="HomeCardDto.Reason"/>.</summary>
    public string Reason { get; set; } = null!;

    /// <summary>play_game | practice.</summary>
    public string NextAction { get; set; } = null!;

    /// <summary>True when this came from our own rules rather than the AI service.</summary>
    public bool IsFallback { get; set; }

    public string Language { get; set; } = null!;
}

/// <summary>
/// GET /api/tutoring/status — Admin. Whether the AI service is configured and
/// answering, without revealing where it lives.
/// </summary>
public class AiServiceStatusDto
{
    /// <summary>A tutoring base URL is configured and usable.</summary>
    public bool IsConfigured { get; set; }

    /// <summary>
    /// GET /health answered 200. False when unconfigured, unreachable, or failing.
    /// The service's URL is deliberately NOT included: an admin endpoint that echoes
    /// internal hostnames is an internal network map one XSS away from leaking.
    /// </summary>
    public bool IsHealthy { get; set; }

    /// <summary>When this was checked (UTC).</summary>
    public DateTime CheckedAt { get; set; }

    /// <summary>Per-learner call limits in force, so an admin can explain a quota message.</summary>
    public int CallsPerMinute { get; set; }

    public int CallsPerDay { get; set; }

    public int MaxConversationTurns { get; set; }

    /// <summary>
    /// Which AI path is configured to answer first: <c>FastApi</c> or <c>Direct</c>.
    /// </summary>
    public string Provider { get; set; } = null!;

    /// <summary>
    /// The path a failure falls back to, or null when automatic failover is off.
    /// </summary>
    public string? FailoverProvider { get; set; }

    /// <summary>
    /// <c>Closed</c> | <c>Open</c> | <c>HalfOpen</c> — the circuit breaker's belief
    /// about the primary path.
    ///
    /// <c>Open</c> is the field to watch: it means calls are going straight to the
    /// failover path right now, because the primary has failed repeatedly. Learners
    /// are still getting answers — that is what the failover is for — so nothing else
    /// in the product will tell you. This is the alarm.
    /// </summary>
    public string CircuitState { get; set; } = null!;

    /// <summary>Primary-path failures since its last success.</summary>
    public int ConsecutiveFailures { get; set; }

    /// <summary>
    /// Every AI seam, each with its own provider plan and breaker: <c>tutoring</c> (the
    /// fields above, repeated), <c>assessment-hints</c> and <c>assessment-essays</c>.
    /// Separate because they are separate upstreams — a hint outage opens only the
    /// hints breaker, and that is exactly what this list lets an admin see.
    /// </summary>
    public List<AiSeamStatusDto> Seams { get; set; } = new();
}

/// <summary>One AI seam's provider plan and breaker.</summary>
public class AiSeamStatusDto
{
    /// <summary>tutoring | assessment-hints | assessment-essays.</summary>
    public string Seam { get; set; } = null!;

    /// <summary>FastApi | Direct.</summary>
    public string Provider { get; set; } = null!;

    /// <summary>Null when this seam does not fail over.</summary>
    public string? FailoverProvider { get; set; }

    /// <summary>Closed | Open | HalfOpen. Open = this seam is running on its failover path right now.</summary>
    public string CircuitState { get; set; } = null!;

    public int ConsecutiveFailures { get; set; }
}
