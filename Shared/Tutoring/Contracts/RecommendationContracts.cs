using System.Text.Json.Serialization;

namespace Shared.Tutoring.Contracts;

/// <summary>
/// The learner picture both recommendation endpoints take. One shape, so the
/// home cards and the game suggestion are computed from the same facts.
///
/// Most of it is prompt/rule context; the fields the home endpoint actually reads
/// are marked. Everything here is assembled server-side from Content, Assessment,
/// Gamification and Tutoring — none of it may come from a client request.
///
/// The service's schema also has <c>current_world</c>, <c>current_activity</c> and
/// <c>difficulty</c>. They are deliberately NOT here: nothing in this product produces
/// them (there are no worlds, and no per-activity difficulty), and all three are
/// optional on the service with the same defaults we used to send. Leaving them on the
/// contract only promised data that would never exist.
/// </summary>
public sealed class AiLearningContext
{
    /// <summary>
    /// 1–100 characters. A PSEUDONYM, never our user id. It is echoed back in the
    /// response, which is the only reason it is sent at all.
    /// </summary>
    [JsonPropertyName("learner_id")]
    public string LearnerId { get; init; } = string.Empty;

    /// <summary>6–14. Required.</summary>
    [JsonPropertyName("age")]
    public int Age { get; init; }

    /// <summary>1 or 2. The service defaults it to 1.</summary>
    [JsonPropertyName("learning_level")]
    public int LearningLevel { get; init; } = 1;

    /// <summary>1–100. Gamification context.</summary>
    [JsonPropertyName("current_level")]
    public int? CurrentLevel { get; init; }

    /// <summary>Gamification context.</summary>
    [JsonPropertyName("xp")]
    public int? Xp { get; init; }

    /// <summary>Gamification context.</summary>
    [JsonPropertyName("streak_days")]
    public int? StreakDays { get; init; }

    /// <summary>Max 200. <b>Read by the home endpoint</b> — it becomes the card title.</summary>
    [JsonPropertyName("current_lesson")]
    public string CurrentLesson { get; init; } = string.Empty;

    /// <summary>
    /// Max 100. <b>Read by the home endpoint</b>: with a lesson, it switches the
    /// Continue card to "resume", and its text is quoted in the reason — so send
    /// something a child can read, like "3/5".
    /// </summary>
    [JsonPropertyName("lesson_progress")]
    public string LessonProgress { get; init; } = string.Empty;

    /// <summary>
    /// Max 500. <b>Read by the home endpoint</b>: when
    /// <see cref="KnowledgeGaps"/> is empty, the gap is derived from these.
    /// </summary>
    [JsonPropertyName("signals")]
    public IReadOnlyList<AiLearningSignal> Signals { get; init; } = [];

    /// <summary>Max 10.</summary>
    [JsonPropertyName("lesson_history")]
    public IReadOnlyList<string> LessonHistory { get; init; } = [];

    /// <summary>Max 20.</summary>
    [JsonPropertyName("previous_mistakes")]
    public IReadOnlyList<string> PreviousMistakes { get; init; } = [];

    /// <summary>Max 10.</summary>
    [JsonPropertyName("previous_hints")]
    public IReadOnlyList<string> PreviousHints { get; init; } = [];

    /// <summary>
    /// Max 20. <b>Read by the home endpoint</b>, which takes the FIRST item as
    /// the gap and ignores the rest — so send them most-important-first.
    /// </summary>
    [JsonPropertyName("knowledge_gaps")]
    public IReadOnlyList<string> KnowledgeGaps { get; init; } = [];

    /// <summary>
    /// Max 20, most recent first: "game_type: concept" for each recent game session
    /// (Gamification.GameSessions). Read by the game recommendation, which avoids
    /// offering the same game twice in a row.
    /// </summary>
    [JsonPropertyName("game_history")]
    public IReadOnlyList<string> GameHistory { get; init; } = [];

    /// <summary>Max 20, most recent first: the concepts of recent PRACTICE sessions.</summary>
    [JsonPropertyName("practice_history")]
    public IReadOnlyList<string> PracticeHistory { get; init; } = [];

    /// <summary>
    /// Max 20, MOST RELEVANT FIRST. <b>Read by the home endpoint</b> for presence: a
    /// non-empty list turns the daily mission into a lab activity.
    ///
    /// Since 2026-10-05 it holds only the lab errors whose relevance score reaches
    /// <c>Tutoring:LabErrorRelevanceThreshold</c> (frequency, recency, severity, unresolved
    /// status and closeness to the current lesson — see <c>LabErrorRelevance</c>). It used
    /// to hold every recent code, so one forgotten switch made every mission a lab mission
    /// for a week. Filtering here keeps the service's documented presence rule unchanged
    /// while making it the scoring rule on every path. The first item is the mission's
    /// target.
    /// </summary>
    [JsonPropertyName("lab_errors")]
    public IReadOnlyList<string> LabErrors { get; init; } = [];

    /// <summary>
    /// Max 20, most relevant first: every recent lab error, above the threshold or not,
    /// with what was used to score it. Null (omitted) when the learner has none. Prompt and
    /// rule context: the home rule still decides on <see cref="LabErrors"/>.
    /// </summary>
    [JsonPropertyName("lab_error_details")]
    public IReadOnlyList<AiLabError>? LabErrorDetails { get; init; }

    /// <summary>Max 500.</summary>
    [JsonPropertyName("project_progress")]
    public string ProjectProgress { get; init; } = string.Empty;

    /// <summary>
    /// Audience facts for the DIRECT Claude path. Never serialized — see
    /// <see cref="AiAudienceHint"/> for why the external service must not see it.
    /// </summary>
    [JsonIgnore]
    public AiAudienceHint? Audience { get; init; }
}

/// <summary>
/// One recent circuit fault, as the relevance score saw it. Codes, concepts and severity
/// come from the server's catalogue; the counts from <c>Tutoring.CircuitAttemptErrors</c>.
/// </summary>
public sealed class AiLabError
{
    /// <summary>A catalogue code, e.g. "reversed_polarity".</summary>
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    /// <summary>The catalogue concept the fault exercises, e.g. "polarity".</summary>
    [JsonPropertyName("concept")]
    public string Concept { get; init; } = string.Empty;

    /// <summary>Low | Medium | High.</summary>
    [JsonPropertyName("severity")]
    public string Severity { get; init; } = string.Empty;

    /// <summary>How many recent attempts reported it (within <c>Tutoring:LabErrorWindowDays</c>).</summary>
    [JsonPropertyName("occurrences")]
    public int Occurrences { get; init; }

    /// <summary>Whole hours since the latest of those attempts.</summary>
    [JsonPropertyName("hours_since_last_seen")]
    public int HoursSinceLastSeen { get; init; }

    /// <summary>True when the latest occurrence is not resolved (not reported fixed, not inferred fixed).</summary>
    [JsonPropertyName("unresolved")]
    public bool Unresolved { get; init; }

    /// <summary>0–100. The score <see cref="AiLearningContext.LabErrors"/> was filtered on.</summary>
    [JsonPropertyName("relevance")]
    public int Relevance { get; init; }
}

/// <summary>
/// One thing the child did, as evidence. The home endpoint derives a knowledge
/// gap from these when no explicit gap is supplied.
/// </summary>
public sealed class AiLearningSignal
{
    /// <summary>1–100 characters. Required.</summary>
    [JsonPropertyName("concept")]
    public string Concept { get; init; } = string.Empty;

    /// <summary>Required.</summary>
    [JsonPropertyName("correct")]
    public bool Correct { get; init; }

    /// <summary>0–86400 seconds.</summary>
    [JsonPropertyName("time_on_task_seconds")]
    public double TimeOnTaskSeconds { get; init; }

    /// <summary>0–20.</summary>
    [JsonPropertyName("hint_count")]
    public int HintCount { get; init; }

    /// <summary>1–100.</summary>
    [JsonPropertyName("attempt_number")]
    public int AttemptNumber { get; init; } = 1;

    /// <summary>See <see cref="AiActivityTypes"/>. The service defaults it to "quiz".</summary>
    [JsonPropertyName("activity_type")]
    public string ActivityType { get; init; } = AiActivityTypes.Quiz;

    /// <summary>See <see cref="AiSignalResults"/>. Optional.</summary>
    [JsonPropertyName("result")]
    public string? Result { get; init; }
}

/// <summary>POST /api/home/recommendation — the two home-screen cards.</summary>
public sealed class AiHomeRecommendationRequest
{
    [JsonPropertyName("context")]
    public AiLearningContext Context { get; init; } = new();

    /// <summary>
    /// 0–20. How much of today's goal is left. It only changes the mission's
    /// REASON text, never the activity: 0 makes it "optional practice".
    /// </summary>
    [JsonPropertyName("daily_goal_remaining")]
    public int DailyGoalRemaining { get; init; } = 1;
}

/// <summary>
/// Rule-based, so there is no <c>fallback_required</c> on this response and no
/// failure path other than a 422. A 200 means the rules ran.
/// </summary>
public sealed class AiHomeRecommendationResponse
{
    [JsonPropertyName("learner_id")]
    public string LearnerId { get; init; } = string.Empty;

    [JsonPropertyName("continue_learning")]
    public AiHomeRecommendation ContinueLearning { get; init; } = new();

    [JsonPropertyName("daily_mission")]
    public AiHomeRecommendation DailyMission { get; init; } = new();
}

public sealed class AiHomeRecommendation
{
    /// <summary>continue_learning | daily_mission.</summary>
    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;

    /// <summary>
    /// ⚠️ ENGLISH ONLY and hard-coded by the service — it has no language field.
    /// The Tutoring module localizes these itself rather than showing an Arabic
    /// child an English card.
    /// </summary>
    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("target_concept")]
    public string TargetConcept { get; init; } = string.Empty;

    /// <summary>See <see cref="AiHomeActivityTypes"/>.</summary>
    [JsonPropertyName("activity_type")]
    public string ActivityType { get; init; } = string.Empty;

    /// <summary>⚠️ English only, like <see cref="Title"/>.</summary>
    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;

    /// <summary>
    /// continue | start_challenge | practice | play_game | start_lab. Must be the one
    /// <see cref="AiHomeActivityTypes.NextActionFor"/> gives for <see cref="ActivityType"/>;
    /// the Tutoring module replaces a mismatched value rather than send the app a card
    /// whose button does something other than what it says.
    /// </summary>
    [JsonPropertyName("next_action")]
    public string NextAction { get; init; } = string.Empty;
}

/// <summary>POST /api/games/recommendation — which game to offer next.</summary>
public sealed class AiGameRecommendationRequest
{
    [JsonPropertyName("context")]
    public AiLearningContext Context { get; init; } = new();
}

/// <summary>
/// ⚠️ No <c>fallback_required</c> field, and it is NOT documented whether this
/// endpoint is rule-based or model-backed. The Tutoring module therefore treats
/// an unrecognised <see cref="GameType"/> as "no recommendation" rather than
/// passing an unknown enum value to the app.
/// </summary>
public sealed class AiGameRecommendationResponse
{
    [JsonPropertyName("learner_id")]
    public string LearnerId { get; init; } = string.Empty;

    /// <summary>See <see cref="AiGameTypes"/>.</summary>
    [JsonPropertyName("game_type")]
    public string GameType { get; init; } = string.Empty;

    [JsonPropertyName("target_concept")]
    public string TargetConcept { get; init; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;

    /// <summary>play_game | practice.</summary>
    [JsonPropertyName("next_action")]
    public string NextAction { get; init; } = string.Empty;
}
