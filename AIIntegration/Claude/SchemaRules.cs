using System.Text.Json;

namespace AIIntegration.Claude;

/// <summary>
/// What a structured-output schema may and may not contain.
///
/// Claude's structured outputs accept a subset of JSON Schema. Numeric constraints
/// (<c>minimum</c>, <c>maximum</c>, <c>multipleOf</c>…), string length constraints and
/// array size constraints are rejected — and the C# SDK, unlike the Python and
/// TypeScript ones, does not strip them before sending. A schema that carries one is a
/// 400 on EVERY call, so it is not a quality problem but an outage, and on a failover
/// path an invisible one: the path only runs when the primary is already down.
///
/// This class is the guard: every schema the direct seams send is checked by a test
/// against it, so the mistake cannot come back unnoticed.
/// </summary>
internal static class SchemaRules
{
    /// <summary>Keywords the structured-outputs endpoint refuses.</summary>
    public static readonly IReadOnlyList<string> Unsupported =
    [
        "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf",
        "minLength", "maxLength", "pattern",
        "minItems", "maxItems", "uniqueItems", "minProperties", "maxProperties"
    ];

    /// <summary>
    /// Every unsupported keyword in the schema, as a JSON path, plus every object that
    /// does not close itself with <c>additionalProperties: false</c>. Empty = sendable.
    /// </summary>
    public static IReadOnlyList<string> Violations(Dictionary<string, JsonElement> schema)
    {
        var violations = new List<string>();
        Walk(JsonSerializer.SerializeToElement(schema), "$", violations);
        return violations;
    }

    private static void Walk(JsonElement node, string path, List<string> violations)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                var isObjectSchema = node.TryGetProperty("type", out var type)
                    && TypeIncludes(type, "object");

                if (isObjectSchema
                    && (!node.TryGetProperty("additionalProperties", out var additional)
                        || additional.ValueKind != JsonValueKind.False))
                    violations.Add($"{path}: object schema without additionalProperties: false");

                foreach (var property in node.EnumerateObject())
                {
                    // Inside "properties" the keys are field NAMES, not keywords — a field
                    // called "maximum" would be legal.
                    if (path.EndsWith(".properties", StringComparison.Ordinal))
                    {
                        Walk(property.Value, $"{path}.{property.Name}", violations);
                        continue;
                    }

                    if (Unsupported.Contains(property.Name))
                        violations.Add($"{path}.{property.Name}");

                    Walk(property.Value, $"{path}.{property.Name}", violations);
                }

                break;

            case JsonValueKind.Array:
                var index = 0;

                foreach (var item in node.EnumerateArray())
                    Walk(item, $"{path}[{index++}]", violations);

                break;
        }
    }

    private static bool TypeIncludes(JsonElement type, string name) =>
        type.ValueKind switch
        {
            JsonValueKind.String => type.GetString() == name,
            JsonValueKind.Array => type.EnumerateArray().Any(t => t.GetString() == name),
            _ => false
        };
}
