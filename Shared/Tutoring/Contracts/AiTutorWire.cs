using System.Text.Json.Serialization;

namespace Shared.Tutoring.Contracts;

/// <summary>
/// The AI service's own vocabulary. These are WIRE values, spelled exactly as
/// the service spells them, so a typo here is a bug the compiler can catch
/// instead of a 422 a child sees.
/// </summary>
public static class AiTutorLanguages
{
    public const string Arabic = "ar";
    public const string English = "en";

    public static readonly IReadOnlyList<string> Supported = [Arabic, English];

    /// <summary>
    /// The service accepts only "ar" or "en" and defaults to "ar". Anything else
    /// is a 422, so anything unrecognised is normalized here rather than sent —
    /// a stray Accept-Language must never fail a child's question.
    /// </summary>
    public static string Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return Arabic;

        var code = language.Trim().ToLowerInvariant();
        var dash = code.IndexOf('-');

        if (dash > 0)
            code = code[..dash];

        return code == English ? English : Arabic;
    }
}

/// <summary>Affects Arabic phrasing only. The service defaults to "neutral".</summary>
public static class AiTutorGenders
{
    public const string Male = "male";
    public const string Female = "female";
    public const string Neutral = "neutral";

    public static readonly IReadOnlyList<string> Supported = [Male, Female, Neutral];

    public static string Normalize(string? gender) =>
        Supported.FirstOrDefault(g => string.Equals(g, gender?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? Neutral;
}

/// <summary>How the service judged the child's answer in a conversation turn.</summary>
public static class AiAnswerEvaluations
{
    public const string Correct = "correct";
    public const string PartiallyCorrect = "partially_correct";
    public const string Incorrect = "incorrect";
    public const string Unclear = "unclear";
    public const string OffTopic = "off_topic";
    public const string NotAnswered = "not_answered";

    public static readonly IReadOnlyList<string> All =
        [Correct, PartiallyCorrect, Incorrect, Unclear, OffTopic, NotAnswered];
}

/// <summary>What the service suggests doing next in a conversation.</summary>
public static class AiNextActions
{
    public const string AskQuestion = "ask_question";
    public const string FollowUp = "follow_up";
    public const string Retry = "retry";
    public const string Finish = "finish";
    public const string Redirect = "redirect";

    public static readonly IReadOnlyList<string> All = [AskQuestion, FollowUp, Retry, Finish, Redirect];
}

/// <summary>Activity kinds a learning signal may describe.</summary>
public static class AiActivityTypes
{
    public const string Quiz = "quiz";
    public const string Practice = "practice";
    public const string Game = "game";
    public const string Lab = "lab";
    public const string Lesson = "lesson";

    public static readonly IReadOnlyList<string> All = [Quiz, Practice, Game, Lab, Lesson];
}

/// <summary>Outcome a learning signal may carry. Optional on the wire.</summary>
public static class AiSignalResults
{
    public const string Correct = "correct";
    public const string Incorrect = "incorrect";
    public const string Completed = "completed";
    public const string Failed = "failed";
}

/// <summary>What a home-screen card tells the app to open.</summary>
public static class AiHomeActivityTypes
{
    public const string Lesson = "lesson";
    public const string Practice = "practice";
    public const string Challenge = "challenge";
    public const string Game = "game";
    public const string Lab = "lab";

    public static readonly IReadOnlyList<string> All = [Lesson, Practice, Challenge, Game, Lab];

    /// <summary>
    /// The ONE next action each activity implies — the pairing every path must produce.
    ///
    /// It exists because a lab card used to fall through a <c>switch</c> default to
    /// <c>start_challenge</c>: the card said "back to the lab" and its button opened a
    /// challenge. One table, used by the shared rules, the local fallback and the check on
    /// the FastAPI answer, and pinned by a test over <see cref="All"/>, makes a new activity
    /// without a next action a failing test instead of a wrong button. Null for a value
    /// that is not an activity type.
    /// </summary>
    public static string? NextActionFor(string? activityType) => activityType switch
    {
        Lesson => AiHomeNextActions.Continue,
        Practice => AiHomeNextActions.Practice,
        Challenge => AiHomeNextActions.StartChallenge,
        Game => AiHomeNextActions.PlayGame,
        Lab => AiHomeNextActions.StartLab,
        _ => null
    };
}

/// <summary>What a home-screen card's button does. One per <see cref="AiHomeActivityTypes"/> member.</summary>
public static class AiHomeNextActions
{
    public const string Continue = "continue";
    public const string Practice = "practice";
    public const string StartChallenge = "start_challenge";
    public const string PlayGame = "play_game";
    public const string StartLab = "start_lab";

    public static readonly IReadOnlyList<string> All = [Continue, Practice, StartChallenge, PlayGame, StartLab];
}

/// <summary>The games the service may recommend. Its enum, not ours.</summary>
public static class AiGameTypes
{
    public const string Matching = "matching";
    public const string Memory = "memory";
    public const string Sort = "sort";
    public const string FindMistake = "find_mistake";
    public const string ComponentCatch = "component_catch";
    public const string CircuitBuilder = "circuit_builder";
    public const string DragDrop = "drag_drop";

    public static readonly IReadOnlyList<string> All =
        [Matching, Memory, Sort, FindMistake, ComponentCatch, CircuitBuilder, DragDrop];
}

/// <summary>
/// FastAPI's validation-failure body (HTTP 422), the one error shape every
/// endpoint of the service shares. Parsed so a schema mistake on our side shows
/// up in our logs as the field that was wrong, instead of as an opaque 422.
/// </summary>
public sealed class AiValidationError
{
    [JsonPropertyName("detail")]
    public IReadOnlyList<AiValidationErrorDetail> Detail { get; init; } = [];

    /// <summary>"body.age: Input should be greater than or equal to 6" — for a log line.</summary>
    public string Describe() =>
        Detail.Count == 0
            ? "no detail"
            : string.Join("; ", Detail.Select(d => $"{string.Join('.', d.Loc)}: {d.Msg}"));
}

public sealed class AiValidationErrorDetail
{
    /// <summary>Field path, e.g. ["body", "age"]. Values may be numbers (array indexes).</summary>
    [JsonPropertyName("loc")]
    public IReadOnlyList<string> Loc { get; init; } = [];

    [JsonPropertyName("msg")]
    public string Msg { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;
}
