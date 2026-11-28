using System.Net;
using System.Text;
using System.Text.Json;
using AIIntegration;
using AIIntegration.Assessment;
using AIIntegration.Claude;
using AIIntegration.Prompts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shared.Assessment.AI;
using Shared.Common.Ai;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;

namespace Tutoring.Tests;

/// <summary>
/// The direct assessment path, driven through the REAL Anthropic SDK against a fake
/// transport. Two things are pinned here that no unit test of a prompt string can pin:
/// what actually goes on the wire (model, schema, images), and how each reply maps onto
/// the contract the assessment module validates — above all, that a failure throws
/// (retry later) while a refusal becomes Skipped (a decision).
/// </summary>
public class DirectAssessmentProviderTests
{
    // ------------------------------------------------------------------ wire

    [Fact]
    public async Task TheRequestCarriesTheConfiguredModel_TheSchema_AndNoUnsupportedKeyword()
    {
        var (provider, transport, _) = Build(Reply(EssayJson("1", 2)));

        await provider.EvaluateEssaysAsync(EssayRequest(("1", 2, "المقاومة بتقلل التيار")));

        using var body = JsonDocument.Parse(transport.Body!);
        var root = body.RootElement;

        Assert.Equal(DirectAiSettings.DefaultModel, root.GetProperty("model").GetString());
        Assert.Equal("adaptive", root.GetProperty("thinking").GetProperty("type").GetString());

        var schema = root.GetProperty("output_config").GetProperty("format").GetProperty("schema").GetRawText();
        foreach (var keyword in SchemaRules.Unsupported)
            Assert.DoesNotContain($"\"{keyword}\"", schema);

        // The stable preamble is the cached block; the learner block is not.
        var system = root.GetProperty("system");
        Assert.Equal(2, system.GetArrayLength());
        Assert.True(system[0].TryGetProperty("cache_control", out _));
        Assert.False(system[1].TryGetProperty("cache_control", out _));
    }

    [Fact]
    public async Task ImageBytesTravelAsImageBlocks_WithACaption()
    {
        var (provider, transport, _) = Build(Reply("""{"status":"Ok","hint":"بص على الصورة","reason":null}"""));

        await provider.RequestHintAsync(new HintRequest
        {
            RequestId = Guid.NewGuid(),
            AttemptNumber = 1,
            Language = "ar",
            Question = new HintQuestion
            {
                Text = "إيه اللي في الصورة؟",
                Type = "MultipleChoice",
                Image = new AiImage
                {
                    Description = "دائرة فيها بطارية ولمبة",
                    Content = new AiImageContent { MediaType = "image/png", Base64 = "iVBORw0KGgo=" }
                },
                Options = [new AiOption { OptionId = 1, Text = "لمبة" }, new AiOption { OptionId = 2, Text = "مقاومة" }],
                CorrectAnswer = new HintCorrectAnswer { OptionId = 1, Text = "لمبة" }
            }
        });

        using var body = JsonDocument.Parse(transport.Body!);
        var content = body.RootElement.GetProperty("messages")[0].GetProperty("content");
        var types = content.EnumerateArray().Select(b => b.GetProperty("type").GetString()).ToList();

        Assert.Contains("image", types);
        var image = content.EnumerateArray().First(b => b.GetProperty("type").GetString() == "image");
        Assert.Equal("image/png", image.GetProperty("source").GetProperty("media_type").GetString());

        // A caption precedes the picture, so the model knows what it belongs to.
        var imageIndex = types.IndexOf("image");
        Assert.Equal("text", types[imageIndex - 1]);
    }

    // --------------------------------------------------------------- mapping

    [Fact]
    public async Task EssayGradesMapOntoTheContract_AndInventedItemsAreDropped()
    {
        var json = """
            {"results":[
              {"item_id":"1","status":"Ok","points":2,"feedback":"  شاطر  ","confidence":0.876,"reason":null},
              {"item_id":"99","status":"Ok","points":5,"feedback":"invented","confidence":null,"reason":null},
              {"item_id":"1","status":"Ok","points":0,"feedback":"duplicate","confidence":null,"reason":null}
            ]}
            """;
        var (provider, _, _) = Build(Reply(json));

        var response = await provider.EvaluateEssaysAsync(EssayRequest(("1", 2, "x")));

        var only = Assert.Single(response.Results);
        Assert.Equal("1", only.ItemId);
        Assert.Equal(2, only.Points);
        Assert.Equal("شاطر", only.Feedback);
        Assert.Equal(0.88m, only.Confidence);
        Assert.Equal(AiContract.Version, response.ContractVersion);
    }

    [Fact]
    public async Task AnOutOfRangeConfidenceIsClamped_SoItCannotCostTheChildAValidGrade()
    {
        var (provider, _, _) = Build(Reply(
            """{"results":[{"item_id":"1","status":"Ok","points":1,"feedback":"f","confidence":1.7,"reason":null}]}"""));

        var response = await provider.EvaluateEssaysAsync(EssayRequest(("1", 2, "x")));

        Assert.Equal(1.00m, response.Results.Single().Confidence);
    }

    [Fact]
    public async Task AnUnknownStatusThatIsNeverFixedFailsTheCall_NeverTurnedIntoAFinalSkipped()
    {
        var (provider, transport, _) = Build(() => Reply(
            """{"results":[{"item_id":"1","status":"Maybe","points":1,"feedback":"f","confidence":null,"reason":null}]}"""));

        // One fix turn, then a failed call: the essay stays Pending and is retried later
        // (or the route's next path grades it). Skipped would have closed it for good.
        await Assert.ThrowsAsync<AiTutorServiceException>(
            () => provider.EvaluateEssaysAsync(EssayRequest(("1", 2, "x"))));

        Assert.Equal(2, transport.Calls);
    }

    [Fact]
    public async Task AGradeOffTheScaleIsSentBackForAFix_AndTheFixedGradeIsUsed()
    {
        var replies = new Queue<HttpResponseMessage>(
        [
            Reply(EssayJson("1", 5)),   // a 5 on a 2-point scale
            Reply(EssayJson("1", 2))
        ]);
        var (provider, transport, spend) = Build(() => replies.Dequeue());

        var response = await provider.EvaluateEssaysAsync(EssayRequest(("1", 2, "x")));

        Assert.Equal(2, response.Results.Single().Points);
        Assert.Equal(2, transport.Calls);

        // The fix turn carries the problem and the previous reply, so the model knows exactly what to change.
        Assert.Contains("previous_reply", transport.Body);
        Assert.Contains("the scale is 0 to 2", transport.Body);

        // Both calls cost money and both are counted.
        Assert.Equal(2, spend.Samples.Count);
    }

    [Fact]
    public async Task AHintThatGivesTheAnswerAwayIsRewrittenBeforeAnyoneSeesIt()
    {
        var replies = new Queue<HttpResponseMessage>(
        [
            Reply("""{"status":"Ok","hint":"الإجابة هي أوم","reason":null}"""),
            Reply("""{"status":"Ok","hint":"فكّر في وحدة قياس المقاومة","reason":null}""")
        ]);
        var (provider, transport, _) = Build(() => replies.Dequeue(), new LeakWhenMentioning("أوم"));

        var hint = await provider.RequestHintAsync(new HintRequest
        {
            AttemptNumber = 1,
            Question = new HintQuestion
            {
                Text = "ما وحدة المقاومة؟",
                Type = "MultipleChoice",
                Options = [new AiOption { OptionId = 1, Text = "أوم" }, new AiOption { OptionId = 2, Text = "فولت" }, new AiOption { OptionId = 3, Text = "أمبير" }],
                CorrectAnswer = new HintCorrectAnswer { OptionId = 1, Text = "أوم" }
            }
        });

        Assert.Equal("فكّر في وحدة قياس المقاومة", hint.Hint);
        Assert.Equal(2, transport.Calls);
        Assert.Contains("gives the correct answer away", transport.Body);
    }

    private sealed class LeakWhenMentioning : IHintLeakCheck
    {
        private readonly string _answer;

        public LeakWhenMentioning(string answer) => _answer = answer;

        public bool RevealsAnswer(string hint, string? correctOptionText, bool isBinaryChoice, string? otherOptionText) =>
            hint.Contains(_answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABatchRefusalIsRetriedOneEssayAtATime_SoOneBadAnswerCannotSinkTheRest()
    {
        var replies = new Queue<HttpResponseMessage>(
        [
            Refusal(),
            Reply(EssayJson("1", 2)),
            Refusal()
        ]);
        var (provider, transport, _) = Build(() => replies.Dequeue());

        var response = await provider.EvaluateEssaysAsync(EssayRequest(("1", 2, "fine"), ("2", 2, "unsafe")));

        Assert.Equal(3, transport.Calls);
        Assert.Equal(AiResultStatuses.Ok, response.Results.Single(r => r.ItemId == "1").Status);
        Assert.Equal(AiResultStatuses.Skipped, response.Results.Single(r => r.ItemId == "2").Status);
    }

    [Fact]
    public async Task ARefusedHintIsSkipped_NotThrown_SoNoFailoverShopsForAnotherAnswer()
    {
        var (provider, _, _) = Build(Refusal());

        var hint = await provider.RequestHintAsync(SingleHintRequest());

        Assert.Equal(AiResultStatuses.Skipped, hint.Status);
        Assert.Null(hint.Hint);
    }

    [Fact]
    public async Task AServerErrorThrows_SoTheEssayStaysPendingAndTheFailoverCanReact()
    {
        var (provider, _, _) = Build(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("""{"type":"error","error":{"type":"overloaded_error","message":"busy"}}""",
                Encoding.UTF8, "application/json")
        });

        await Assert.ThrowsAsync<AiTutorServiceException>(
            () => provider.EvaluateEssaysAsync(EssayRequest(("1", 2, "x"))));
    }

    [Fact]
    public async Task ATruncatedReplyThrows_RatherThanBeingParsedAsHalfAGrade()
    {
        var (provider, _, _) = Build(Reply(EssayJson("1", 2), stopReason: "max_tokens"));

        await Assert.ThrowsAsync<AiTutorServiceException>(
            () => provider.EvaluateEssaysAsync(EssayRequest(("1", 2, "x"))));
    }

    [Fact]
    public async Task BatchHintsDropIdsThatWereNotAskedAbout()
    {
        var (provider, _, _) = Build(Reply("""
            {"results":[
              {"question_id":101,"status":"Ok","hint":"فكّر في وحدة القياس","reason":null},
              {"question_id":555,"status":"Ok","hint":"invented","reason":null}
            ]}
            """));

        var response = await provider.GenerateHintsAsync(new GenerateHintsRequest
        {
            RequestId = Guid.NewGuid(),
            Items = [new HintRequestItem { QuestionId = 101, QuestionType = "MultipleChoice" }]
        });

        Assert.Equal(101, Assert.Single(response.Results).QuestionId);
    }

    [Fact]
    public async Task EveryReplyIsRecordedAsSpend_RefusalsIncluded()
    {
        var (provider, _, spend) = Build(Refusal());

        await provider.RequestHintAsync(SingleHintRequest());

        var sample = Assert.Single(spend.Samples);
        Assert.Equal(AiProviders.Direct, sample.Provider);
        Assert.Equal(AiTasks.Hint, sample.Feature);
        Assert.True(sample.Refused);
        Assert.Equal(12, sample.InputTokens);
        Assert.Equal(7, sample.OutputTokens);
    }

    [Fact]
    public void WithoutAKeyThePathReportsItselfUnconfigured()
    {
        var previous = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);

        try
        {
            var connection = new ClaudeConnection(
                Options.Create(new AiSettings()), NullAiSpendRecorder.Instance, NullLogger<ClaudeConnection>.Instance);
            var provider = new DirectExternalAiProvider(
                connection, new AssessmentPromptBuilder(), Options.Create(new AiSettings()),
                leaks: null, NullLogger<DirectExternalAiProvider>.Instance);

            Assert.False(provider.SupportsHints);
            Assert.False(provider.SupportsEssayEvaluation);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", previous);
        }
    }

    // ---------------------------------------------------------------- schemas

    [Fact]
    public void EverySchemaBothDirectSeamsSendIsAcceptedByStructuredOutputs()
    {
        // The regression this guards: the tutor's schemas used minimum/maximum and
        // minItems/maxItems, which structured outputs reject — a 400 on every call of a
        // path that only runs when the primary is already down.
        var schemas = new[]
        {
            TutorJsonSchemas.Answer, TutorJsonSchemas.Conversation,
            TutorJsonSchemas.CircuitHints, TutorJsonSchemas.GameRecommendation
        }.Concat(AssessmentJsonSchemas.All);

        foreach (var schema in schemas)
            Assert.Empty(SchemaRules.Violations(schema));
    }

    [Fact]
    public void TheSchemaGuardActuallyCatchesAnUnsupportedKeyword()
    {
        var bad = new Dictionary<string, JsonElement>
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["properties"] = JsonSerializer.SerializeToElement(new { score = new { type = "number", minimum = 0 } }),
            ["required"] = JsonSerializer.SerializeToElement(new[] { "score" })
        };

        var violations = SchemaRules.Violations(bad);

        Assert.Contains(violations, v => v.EndsWith(".minimum", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("additionalProperties", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- helpers

    private static (DirectExternalAiProvider Provider, FakeTransport Transport, RecordingSpend Spend) Build(
        HttpResponseMessage reply) => Build(() => reply);

    private static (DirectExternalAiProvider Provider, FakeTransport Transport, RecordingSpend Spend) Build(
        Func<HttpResponseMessage> respond, IHintLeakCheck? leaks = null)
    {
        var settings = Options.Create(new AiSettings { Direct = new DirectAiSettings { ApiKey = "sk-test" } });
        var transport = new FakeTransport(respond);
        var spend = new RecordingSpend();
        var connection = new ClaudeConnection(settings, spend, NullLogger<ClaudeConnection>.Instance, transport);

        return (new DirectExternalAiProvider(
            connection, new AssessmentPromptBuilder(), settings, leaks, NullLogger<DirectExternalAiProvider>.Instance),
            transport, spend);
    }

    private static EssayEvaluationRequest EssayRequest(params (string Id, int Max, string Answer)[] items) => new()
    {
        RequestId = Guid.NewGuid(),
        Language = "ar",
        Audience = AiAudiences.Child,
        Items = items
            .Select(i => new EssayRequestItem
            {
                ItemId = i.Id,
                MaxPoints = i.Max,
                Question = new AiQuestion { Text = "ليه بنحط مقاومة مع الـ LED؟" },
                StudentAnswer = new EssayStudentAnswer { Text = i.Answer }
            })
            .ToList()
    };

    private static HintRequest SingleHintRequest() => new()
    {
        RequestId = Guid.NewGuid(),
        AttemptNumber = 1,
        Language = "ar",
        Question = new HintQuestion { Text = "وحدة قياس المقاومة؟", Type = "MultipleChoice" }
    };

    private static string EssayJson(string id, int points) =>
        $$"""{"results":[{"item_id":"{{id}}","status":"Ok","points":{{points}},"feedback":"كويس","confidence":0.9,"reason":null}]}""";

    private static HttpResponseMessage Reply(string modelJson, string stopReason = "end_turn") =>
        Message(new object[] { new { type = "text", text = modelJson } }, stopReason);

    private static HttpResponseMessage Refusal() => Message(Array.Empty<object>(), "refusal");

    private static HttpResponseMessage Message(object[] content, string stopReason)
    {
        var body = JsonSerializer.Serialize(new
        {
            id = "msg_test",
            type = "message",
            role = "assistant",
            model = DirectAiSettings.DefaultModel,
            content,
            stop_reason = stopReason,
            stop_sequence = (string?)null,
            usage = new
            {
                input_tokens = 12,
                output_tokens = 7,
                cache_read_input_tokens = 0,
                cache_creation_input_tokens = 0
            }
        });

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }

    private sealed class FakeTransport : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _respond;

        public FakeTransport(Func<HttpResponseMessage> respond) => _respond = respond;

        public string? Body { get; private set; }

        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return _respond();
        }
    }

    private sealed class RecordingSpend : IAiSpendRecorder
    {
        public List<AiSpendSample> Samples { get; } = [];

        public void Record(AiSpendSample sample) => Samples.Add(sample);
    }
}
