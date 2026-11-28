using System.Text.Json;
using System.Text.Json.Serialization;
using Shared.Tutoring.Contracts;

namespace AIIntegration.Prompts;

/// <summary>
/// The JSON schemas the direct path constrains Claude's output with, plus the
/// small types that output is read into.
///
/// <b>Why separate types instead of deserializing straight into the wire
/// contracts.</b> The wire responses carry two fields the model must never be
/// able to set: <c>fallback_required</c>, which is our judgement about whether the
/// call worked, and <c>learner_id</c>, which is a pseudonym we minted. Parsing
/// model output directly into those types would let a model that echoed
/// <c>"fallback_required": true</c> — or, worse, another learner's id — put it
/// straight into our response. So the model fills these types, and we map.
///
/// The schemas themselves mirror the external service's documented shapes exactly,
/// so both providers deserialize into the same wire contract and nothing
/// downstream can tell which one answered.
/// </summary>
public static class TutorJsonSchemas
{
    private static JsonElement El<T>(T value) => JsonSerializer.SerializeToElement(value);

    private static Dictionary<string, JsonElement> Object(
        object properties, IEnumerable<string> required) =>
        new()
        {
            ["type"] = El("object"),
            ["properties"] = El(properties),
            ["required"] = El(required.ToArray()),
            // Without this, a model is free to add fields; with it, the response either
            // matches what we asked for or fails loudly instead of quietly.
            ["additionalProperties"] = El(false)
        };

    private static object Str(string description) => new { type = "string", description };

    private static object Enum(string description, IEnumerable<string> values) =>
        new { type = "string", description, @enum = values.ToArray() };

    // No minimum/maximum: structured outputs reject numeric constraints (and string
    // length and complex array constraints), and the C# SDK — unlike the Python and
    // TypeScript ones — does not strip them before sending. A schema carrying one is a
    // 400 on every call, which on a failover path means the failover never works. The
    // range is stated in the description and enforced where the value is read
    // (Confidence() clamps to 0–1). SchemaRules.AssertSupported guards the rule.
    private static object Confidence => new
    {
        type = "number",
        description = "Between 0 and 1. Exactly 1 when declining on safety or scope grounds."
    };

    /// <summary>POST /api/tutor and POST /api/projects/help — both answer a question.</summary>
    public static Dictionary<string, JsonElement> Answer { get; } = Object(
        new
        {
            answer = Str("The whole reply the learner reads. Plain sentences, no markdown."),
            confidence = Confidence
        },
        ["answer", "confidence"]);

    /// <summary>POST /api/tutor/conversation — one graded turn.</summary>
    public static Dictionary<string, JsonElement> Conversation { get; } = Object(
        new
        {
            feedback = Str("What the learner reads about the answer they just gave."),
            answer_evaluation = Enum("How their last answer scored.", AiAnswerEvaluations.All),
            next_action = Enum("What happens next in the thread.", AiNextActions.All),
            // A union with null rather than an omitted field: structured outputs require
            // every listed property, so "no next question" has to be expressible as a value.
            next_question = new
            {
                type = new[] { "string", "null" },
                description = "The next question, or null when next_action is finish."
            },
            concept_understood = new
            {
                type = "boolean",
                description = "True only when they demonstrated the idea in their own words."
            },
            confidence = Confidence
        },
        ["feedback", "answer_evaluation", "next_action", "next_question", "concept_understood", "confidence"]);

    /// <summary>POST /api/circuit/hints — 1–3 hints, most useful first.</summary>
    public static Dictionary<string, JsonElement> CircuitHints { get; } = Object(
        new
        {
            // No minItems/maxItems (see Confidence): "one to three" is said in words and
            // enforced by the caller, which keeps the first three and treats none as a
            // failed call.
            hints = new
            {
                type = "array",
                items = new { type = "string" },
                description = "One to three hints, one sentence each, most useful first. "
                            + "Point at the fault; never give the fix."
            },
            confidence = Confidence
        },
        ["hints", "confidence"]);

    /// <summary>POST /api/games/recommendation — one game and one concept.</summary>
    public static Dictionary<string, JsonElement> GameRecommendation { get; } = Object(
        new
        {
            game_type = Enum("Which game to offer.", AiGameTypes.All),
            target_concept = Str("The one concept the game should drill."),
            reason = Str("One sentence to the learner. Never mentions gaps, mistakes or scores."),
            next_action = Enum("play_game, or practice when the concept needs teaching first.",
                new[] { "play_game", "practice" })
        },
        ["game_type", "target_concept", "reason", "next_action"]);
}

/// <summary>What the model returns for <see cref="TutorJsonSchemas.Answer"/>.</summary>
internal sealed class ModelAnswerOutput
{
    [JsonPropertyName("answer")]
    public string Answer { get; init; } = string.Empty;

    [JsonPropertyName("confidence")]
    public double? Confidence { get; init; }
}

/// <summary>What the model returns for <see cref="TutorJsonSchemas.Conversation"/>.</summary>
internal sealed class ModelConversationOutput
{
    [JsonPropertyName("feedback")]
    public string Feedback { get; init; } = string.Empty;

    [JsonPropertyName("answer_evaluation")]
    public string AnswerEvaluation { get; init; } = string.Empty;

    [JsonPropertyName("next_action")]
    public string NextAction { get; init; } = string.Empty;

    [JsonPropertyName("next_question")]
    public string? NextQuestion { get; init; }

    [JsonPropertyName("concept_understood")]
    public bool ConceptUnderstood { get; init; }

    [JsonPropertyName("confidence")]
    public double? Confidence { get; init; }
}

/// <summary>What the model returns for <see cref="TutorJsonSchemas.CircuitHints"/>.</summary>
internal sealed class ModelHintsOutput
{
    [JsonPropertyName("hints")]
    public IReadOnlyList<string> Hints { get; init; } = [];

    [JsonPropertyName("confidence")]
    public double? Confidence { get; init; }
}

/// <summary>What the model returns for <see cref="TutorJsonSchemas.GameRecommendation"/>.</summary>
internal sealed class ModelGameOutput
{
    [JsonPropertyName("game_type")]
    public string GameType { get; init; } = string.Empty;

    [JsonPropertyName("target_concept")]
    public string TargetConcept { get; init; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;

    [JsonPropertyName("next_action")]
    public string NextAction { get; init; } = string.Empty;
}
