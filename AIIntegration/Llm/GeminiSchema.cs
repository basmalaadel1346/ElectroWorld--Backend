using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIIntegration.Llm;

/// <summary>
/// Turns our JSON Schemas into Gemini's <c>responseSchema</c> dialect (the OpenAPI
/// subset <c>generateContent</c> accepts).
///
/// The schemas are written once, as plain JSON Schema, and shared by every provider.
/// Gemini's dialect differs in small ways that each turn a valid request into a 400:
/// type names are upper-case (<c>OBJECT</c>, <c>STRING</c>), a nullable field is
/// <c>nullable: true</c> rather than a <c>["string","null"]</c> type list, and keywords
/// it does not know (<c>additionalProperties</c>, <c>$schema</c>, <c>title</c>) are
/// rejected rather than ignored. Converting here keeps the schemas themselves
/// provider-neutral.
/// </summary>
internal static class GeminiSchema
{
    /// <summary>Keywords carried over as-is (after their children are converted).</summary>
    private static readonly HashSet<string> Kept =
        ["description", "enum", "format", "required", "propertyOrdering", "minItems", "maxItems", "minimum", "maximum"];

    public static JsonObject Convert(Dictionary<string, JsonElement> schema)
    {
        var node = JsonSerializer.SerializeToNode(schema) as JsonObject
                   ?? throw new ArgumentException("A schema must be a JSON object.", nameof(schema));

        return ConvertNode(node);
    }

    internal static JsonObject ConvertNode(JsonObject source)
    {
        var result = new JsonObject();

        // type: "string" | ["string", "null"]  →  type: "STRING" (+ nullable: true)
        if (source["type"] is JsonNode typeNode)
        {
            string? type = null;
            var nullable = false;

            if (typeNode is JsonArray types)
            {
                foreach (var t in types)
                {
                    var name = t?.GetValue<string>();

                    if (string.Equals(name, "null", StringComparison.OrdinalIgnoreCase))
                        nullable = true;
                    else
                        type ??= name;
                }
            }
            else
            {
                type = typeNode.GetValue<string>();
            }

            if (type is not null)
                result["type"] = type.ToUpperInvariant();

            if (nullable)
                result["nullable"] = true;
        }

        if (source["properties"] is JsonObject properties)
        {
            var converted = new JsonObject();
            var order = new JsonArray();

            foreach (var (name, value) in properties)
            {
                if (value is JsonObject child)
                {
                    converted[name] = ConvertNode(child);
                    order.Add(name);
                }
            }

            result["properties"] = converted;

            // Gemini orders output properties alphabetically unless told otherwise; the
            // declaration order is the one the prompts describe.
            if (source["propertyOrdering"] is null && order.Count > 1)
                result["propertyOrdering"] = order;
        }

        if (source["items"] is JsonObject items)
            result["items"] = ConvertNode(items);

        if (source["anyOf"] is JsonArray anyOf)
        {
            var converted = new JsonArray();

            foreach (var option in anyOf)
                if (option is JsonObject o)
                    converted.Add(ConvertNode(o));

            result["anyOf"] = converted;
        }

        foreach (var (name, value) in source)
        {
            if (Kept.Contains(name) && value is not null && result[name] is null)
                result[name] = value.DeepClone();
        }

        return result;
    }
}
