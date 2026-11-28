using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIIntegration.Prompts;
using Shared.Tutoring.Contracts;

namespace Tutoring.Tests;

/// <summary>
/// ONE request object, read whole by both paths: whatever the direct path's prompt tells
/// Claude about a learner, the FastAPI service must be sent too.
///
/// The circuit-hints request used to carry <c>PreviouslySeenCodes</c> as
/// <c>[JsonIgnore]</c>: the direct prompt said "this one has caught you before" and the
/// FastAPI service was never told, so the same learner got different help depending on
/// which path was up. These tests fill every property of each request with a unique
/// sentinel, build the direct prompt, serialize the request exactly as the FastAPI client
/// does, and fail if any sentinel that reached the prompt is missing from the JSON.
///
/// The ONE by-design exception is <see cref="AiAudienceHint"/>: the audience profile (real
/// age, track, chapter) selects the direct path's system prompt and cannot travel on the
/// FastAPI wire, whose <c>age</c> is capped at 6–14 by the service's own schema. It is
/// excluded below, and <see cref="TheDetectorWouldCatchAServerOnlyField"/> proves the check
/// is real by catching it.
/// </summary>
public class PromptWireParityTests
{
    /// <summary>The FastAPI client's serializer settings (HttpAiTutorClient).</summary>
    private static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static TutorPromptBuilder Builder() => new(new EmptyCurriculum());

    public static TheoryData<string> Features => new()
    {
        "tutor", "conversation", "circuit-hints", "project-help", "game-recommendation"
    };

    [Theory]
    [MemberData(nameof(Features))]
    public void EverythingTheDirectPromptSaysAboutTheLearnerIsOnTheFastApiWire(string feature)
    {
        var sentinels = new Sentinels();
        var (request, prompt) = Build(feature, sentinels, includeAudience: false);

        var json = JsonSerializer.Serialize(request, request.GetType(), Wire);
        var text = prompt.Preamble + prompt.LearnerContext + prompt.UserMessage;

        var used = sentinels.Issued.Where(s => text.Contains(s, StringComparison.Ordinal)).ToList();
        var missing = used.Where(s => !json.Contains(s, StringComparison.Ordinal)).ToList();

        // Guard against a vacuous pass: the prompt must actually have read request fields.
        Assert.NotEmpty(used);
        Assert.True(missing.Count == 0,
            $"{feature}: the direct prompt uses {string.Join(", ", missing.Select(sentinels.Describe))}, " +
            "which the FastAPI request does not carry. Serialize it (snake_case) or stop reading it in the prompt.");
    }

    [Fact]
    public void TheCircuitPromptUsesEveryNewContextField()
    {
        // The fields added for the circuit lab must not only be on the wire — the direct
        // path must actually use them, or the two paths diverge the other way round.
        var sentinels = new Sentinels();
        var (request, prompt) = Build("circuit-hints", sentinels, includeAudience: false);
        var circuit = (AiCircuitHintRequest)request;
        var text = prompt.LearnerContext + prompt.UserMessage;

        Assert.Contains(circuit.Concept, text);
        Assert.All(circuit.PreviouslySeenCodes!, c => Assert.Contains(c, text));
        Assert.All(circuit.UnresolvedCodes!, c => Assert.Contains(c, text));
        Assert.All(circuit.Errors, e =>
        {
            Assert.Contains(e.Severity!, text);
            Assert.Contains(e.Concept!, text);
        });
    }

    [Fact]
    public void TheCircuitPromptKeepsRecurringAndUnresolvedApart()
    {
        var prompt = Builder().ForCircuitHints(new AiCircuitHintRequest
        {
            Concept = "polarity",
            Errors = [new AiCircuitError { Code = "reversed_polarity", Message = "m", Severity = "Medium", Concept = "polarity" }],
            PreviouslySeenCodes = ["reversed_polarity", "open_circuit"],
            UnresolvedCodes = ["reversed_polarity"]
        }, null);

        Assert.Contains("Faults they have hit before and fixed since: open_circuit", prompt.LearnerContext);
        Assert.Contains("Faults still unresolved from an earlier attempt: reversed_polarity", prompt.LearnerContext);
        Assert.Contains("a different angle", prompt.Preamble);
    }

    [Fact]
    public void TheDetectorWouldCatchAServerOnlyField()
    {
        var sentinels = new Sentinels();
        var (request, prompt) = Build("circuit-hints", sentinels, includeAudience: true);

        var json = JsonSerializer.Serialize(request, request.GetType(), Wire);
        var text = prompt.Preamble + prompt.LearnerContext + prompt.UserMessage;

        var serverOnly = sentinels.Issued
            .Where(s => text.Contains(s, StringComparison.Ordinal) && !json.Contains(s, StringComparison.Ordinal))
            .Select(sentinels.Describe)
            .ToList();

        // Exactly the audience facts, and nothing else.
        Assert.NotEmpty(serverOnly);
        Assert.All(serverOnly, s => Assert.StartsWith(nameof(AiAudienceHint), s));
    }

    // ------------------------------------------------------------ plumbing

    private static (object Request, TutorPrompt Prompt) Build(string feature, Sentinels sentinels, bool includeAudience)
    {
        var builder = Builder();

        switch (feature)
        {
            case "tutor":
            {
                var r = Fill<AiTutorRequest>(sentinels, includeAudience);
                return (r, builder.ForTutor(r));
            }
            case "conversation":
            {
                var r = Fill<AiConversationRequest>(sentinels, includeAudience);
                return (r, builder.ForConversation(r, maxTurns: 10));
            }
            case "circuit-hints":
            {
                var r = Fill<AiCircuitHintRequest>(sentinels, includeAudience);
                // The direct client passes the request's own audience; so does this.
                return (r, builder.ForCircuitHints(r, r.Audience));
            }
            case "project-help":
            {
                var r = Fill<AiProjectHelpRequest>(sentinels, includeAudience);
                return (r, builder.ForProjectHelp(r));
            }
            default:
            {
                var r = Fill<AiLearningContext>(sentinels, includeAudience);
                return (new AiGameRecommendationRequest { Context = r }, builder.ForGameRecommendation(r, AiGameTypes.All));
            }
        }
    }

    private static T Fill<T>(Sentinels sentinels, bool includeAudience) where T : new()
    {
        var target = new T();
        FillObject(target, sentinels, includeAudience, depth: 0);
        return target;
    }

    private static void FillObject(object target, Sentinels sentinels, bool includeAudience, int depth)
    {
        foreach (var property in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanWrite)
                continue;

            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var owner = target.GetType().Name;

            if (type == typeof(AiAudienceHint))
            {
                if (includeAudience)
                {
                    var audience = new AiAudienceHint
                    {
                        Audience = AiAudiences.UniversityStudent,
                        LearnerAge = sentinels.Int($"{nameof(AiAudienceHint)}.LearnerAge"),
                        TrackTitle = sentinels.String($"{nameof(AiAudienceHint)}.TrackTitle"),
                        ChapterTitle = sentinels.String($"{nameof(AiAudienceHint)}.ChapterTitle")
                    };
                    property.SetValue(target, audience);
                }

                continue;
            }

            var name = $"{owner}.{property.Name}";

            if (type == typeof(string))
                property.SetValue(target, sentinels.String(name));
            else if (type == typeof(int))
                property.SetValue(target, sentinels.Int(name));
            else if (TryListItem(type, out var item) && depth < 3)
            {
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(item))!;

                for (var i = 0; i < 2; i++)
                {
                    if (item == typeof(string))
                        list.Add(sentinels.String($"{name}[{i}]"));
                    else if (item.IsClass && item.GetConstructor(Type.EmptyTypes) is not null)
                    {
                        var child = Activator.CreateInstance(item)!;
                        FillObject(child, sentinels, includeAudience, depth + 1);
                        list.Add(child);
                    }
                }

                property.SetValue(target, list);
            }
            else if (type.IsClass && type.Namespace == typeof(AiTutorRequest).Namespace
                     && type.GetConstructor(Type.EmptyTypes) is not null && depth < 3)
            {
                var child = Activator.CreateInstance(type)!;
                FillObject(child, sentinels, includeAudience, depth + 1);
                property.SetValue(target, child);
            }
        }
    }

    private static bool TryListItem(Type type, out Type item)
    {
        item = typeof(object);

        if (!type.IsGenericType)
            return false;

        var definition = type.GetGenericTypeDefinition();

        if (definition != typeof(IReadOnlyList<>) && definition != typeof(List<>) && definition != typeof(IList<>))
            return false;

        item = type.GetGenericArguments()[0];
        return true;
    }

    /// <summary>Unique values that cannot occur by accident and are not prefixes of one another.</summary>
    private sealed class Sentinels
    {
        private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
        private int _next;

        public List<string> Issued { get; } = [];

        public string String(string name)
        {
            var value = $"zq{_next++:D3}x";
            Remember(value, name);
            return value;
        }

        public int Int(string name)
        {
            var value = 7_000 + _next++;
            Remember(value.ToString(CultureInfo.InvariantCulture), name);
            return value;
        }

        public string Describe(string sentinel) => _names.TryGetValue(sentinel, out var name) ? name : sentinel;

        private void Remember(string value, string name)
        {
            Issued.Add(value);
            _names[value] = name;
        }
    }

    private sealed class EmptyCurriculum : ICurriculumKnowledgeProvider
    {
        public CurriculumKnowledge Get(string audience) => CurriculumKnowledge.Empty;
    }
}
