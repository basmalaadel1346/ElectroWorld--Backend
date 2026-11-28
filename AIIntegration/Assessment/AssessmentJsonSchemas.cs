using System.Text.Json;
using System.Text.Json.Serialization;
using Shared.Assessment.AI;

namespace AIIntegration.Assessment;

/// <summary>
/// The JSON schemas the direct path constrains Claude's hint and grading output
/// with, and the small types that output is read into.
///
/// Same rule as the tutoring schemas: the model fills its OWN types and we map them
/// onto the wire contracts. The contract's envelope (<c>contractVersion</c>,
/// <c>requestId</c>) is ours to set, not the model's to echo, and an item id the
/// model invents is dropped rather than trusted.
///
/// Ranges the contract states — points 0…maxPoints, confidence 0…1, hint length —
/// are NOT in the schemas: structured outputs reject numeric and length constraints
/// (see <c>Claude.SchemaRules</c>). They are stated in the prompt and enforced by the
/// assessment module's own validation, which runs on every result whichever path
/// produced it.
/// </summary>
internal static class AssessmentJsonSchemas
{
    private static JsonElement El<T>(T value) => JsonSerializer.SerializeToElement(value);

    private static Dictionary<string, JsonElement> Root(object properties, IEnumerable<string> required) =>
        new()
        {
            ["type"] = El("object"),
            ["properties"] = El(properties),
            ["required"] = El(required.ToArray()),
            ["additionalProperties"] = El(false)
        };

    private static object Obj(object properties, IEnumerable<string> required) => new Dictionary<string, object>
    {
        ["type"] = "object",
        ["properties"] = properties,
        ["required"] = required.ToArray(),
        ["additionalProperties"] = false
    };

    private static object Status => new
    {
        type = "string",
        @enum = new[] { AiResultStatuses.Ok, AiResultStatuses.Skipped },
        description = "Ok with a hint or a grade, or Skipped to decline this item."
    };

    private static object NullableString(string description) =>
        new { type = new[] { "string", "null" }, description };

    /// <summary>Task <c>Hints</c>: one result per wrong answer of a submission.</summary>
    public static Dictionary<string, JsonElement> HintBatch { get; } = Root(
        new
        {
            results = new
            {
                type = "array",
                description = "Exactly one result per question you were given, in any order.",
                items = Obj(
                    new
                    {
                        question_id = new { type = "integer", description = "The question's id, copied exactly." },
                        status = Status,
                        hint = NullableString("The hint, when status is Ok. Null when Skipped."),
                        reason = NullableString("Why you skipped, for our logs. Null when Ok. Never quote the learner.")
                    },
                    ["question_id", "status", "hint", "reason"])
            }
        },
        ["results"]);

    /// <summary>Task <c>Hint</c>: the Hint button, one question.</summary>
    public static Dictionary<string, JsonElement> SingleHint { get; } = Root(
        new
        {
            status = Status,
            hint = NullableString("The hint, when status is Ok. Null when Skipped."),
            reason = NullableString("Why you skipped, for our logs. Null when Ok.")
        },
        ["status", "hint", "reason"]);

    /// <summary>Task <c>EssayEvaluation</c>: one grade per essay.</summary>
    public static Dictionary<string, JsonElement> EssayGrades { get; } = Root(
        new
        {
            results = new
            {
                type = "array",
                description = "Exactly one result per essay you were given, in any order.",
                items = Obj(
                    new
                    {
                        item_id = new { type = "string", description = "The essay's item id, copied exactly." },
                        status = Status,
                        points = new
                        {
                            type = new[] { "integer", "null" },
                            description = "A whole number from 0 to that essay's max points. Null only when Skipped."
                        },
                        feedback = NullableString("What the learner reads about their answer. Null only when Skipped."),
                        confidence = new
                        {
                            type = new[] { "number", "null" },
                            description = "How sure you are of the grade, between 0 and 1. Null if you cannot say."
                        },
                        reason = NullableString("Why you skipped, for our logs. Null when Ok. Never quote the learner.")
                    },
                    ["item_id", "status", "points", "feedback", "confidence", "reason"])
            }
        },
        ["results"]);

    /// <summary>Every schema this seam sends — the regression test walks this list.</summary>
    public static IReadOnlyList<Dictionary<string, JsonElement>> All { get; } = [HintBatch, SingleHint, EssayGrades];
}

internal sealed class ModelHintBatchOutput
{
    [JsonPropertyName("results")]
    public IReadOnlyList<ModelHintItem> Results { get; init; } = [];
}

internal sealed class ModelHintItem
{
    [JsonPropertyName("question_id")]
    public int QuestionId { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("hint")]
    public string? Hint { get; init; }

    [JsonPropertyName("reason")]
    public string? Reason { get; init; }
}

internal sealed class ModelSingleHintOutput
{
    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("hint")]
    public string? Hint { get; init; }

    [JsonPropertyName("reason")]
    public string? Reason { get; init; }
}

internal sealed class ModelEssayGradesOutput
{
    [JsonPropertyName("results")]
    public IReadOnlyList<ModelEssayGrade> Results { get; init; } = [];
}

internal sealed class ModelEssayGrade
{
    [JsonPropertyName("item_id")]
    public string? ItemId { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("points")]
    public int? Points { get; init; }

    [JsonPropertyName("feedback")]
    public string? Feedback { get; init; }

    [JsonPropertyName("confidence")]
    public double? Confidence { get; init; }

    [JsonPropertyName("reason")]
    public string? Reason { get; init; }
}
