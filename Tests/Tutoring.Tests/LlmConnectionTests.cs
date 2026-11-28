using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIIntegration.Llm;
using AIIntegration.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Common.Ai;
using Shared.Content;
using Shared.Tutoring;

namespace Tutoring.Tests;

/// <summary>
/// The Gemini and OpenAI connections (the free platform path, and learners' own keys),
/// tested on the wire with no network: what they send, and how each provider's outcomes
/// map onto the three the routing understands — an answer, a decline, a failure.
/// </summary>
public class LlmConnectionTests
{
    private static readonly Dictionary<string, JsonElement> Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
        """{"type":"object","properties":{"answer":{"type":"string"},"note":{"type":["string","null"]}},"required":["answer","note"],"additionalProperties":false}""")!;

    private static LlmCall Call() => new("tutor", "PREAMBLE", "CONTEXT",
        [LlmUserPart.Text("hello"), LlmUserPart.Image("image/png", "iVBORw0KGgo=")], Schema, LlmEffort.Low, 500);

    // ------------------------------------------------------------------ Gemini

    [Fact]
    public async Task GeminiGetsTheKeyInAHeader_TheSystemPromptSeparately_AndASchemaInItsOwnDialect()
    {
        var transport = new Transport(() => Json("""{"candidates":[{"content":{"parts":[{"text":"{\"answer\":\"hi\",\"note\":null}"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":120,"cachedContentTokenCount":20,"candidatesTokenCount":15,"thoughtsTokenCount":5}}"""));
        var spend = new Spend();
        var gemini = Gemini(transport, spend);

        var reply = await gemini.SendAsync(Call(), CancellationToken.None);

        Assert.Equal("{\"answer\":\"hi\",\"note\":null}", reply.Text);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-test:generateContent", transport.Url);
        Assert.Equal("g-key", transport.Headers["x-goog-api-key"]);

        var body = JsonNode.Parse(transport.Body!)!;
        Assert.Equal("PREAMBLE", body["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>());
        Assert.Equal("image/png", body["contents"]![0]!["parts"]![1]!["inlineData"]!["mimeType"]!.GetValue<string>());

        var schema = body["generationConfig"]!["responseSchema"]!;
        Assert.Equal("OBJECT", schema["type"]!.GetValue<string>());
        Assert.Equal("STRING", schema["properties"]!["note"]!["type"]!.GetValue<string>());
        Assert.True(schema["properties"]!["note"]!["nullable"]!.GetValue<bool>());
        Assert.Null(schema["additionalProperties"]);

        // Spend: input excludes the cached part; thinking counts as output.
        var sample = Assert.Single(spend.Samples);
        Assert.Equal((AiSpendProviders.Gemini, 100L, 20L, 20L), (sample.Provider, sample.InputTokens, sample.OutputTokens, sample.CacheReadTokens));
    }

    [Theory]
    [InlineData("""{"promptFeedback":{"blockReason":"SAFETY"}}""")]
    [InlineData("""{"candidates":[{"content":{"parts":[]},"finishReason":"SAFETY"}]}""")]
    public async Task AGeminiSafetyBlockIsADecline_NeverAFailure(string body)
    {
        var reply = await Gemini(new Transport(() => Json(body)), new Spend()).SendAsync(Call(), CancellationToken.None);

        Assert.True(reply.Refused);
    }

    [Fact]
    public async Task ATruncatedGeminiReplyIsAFailure_SoTheRouteMovesOn()
    {
        var gemini = Gemini(new Transport(() => Json("""{"candidates":[{"content":{"parts":[{"text":"{\"ans"}]},"finishReason":"MAX_TOKENS"}]}""")), new Spend());

        await Assert.ThrowsAsync<AiTutorServiceException>(() => gemini.SendAsync(Call(), CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task GeminiHttpErrorsAreFailures(HttpStatusCode status)
    {
        var gemini = Gemini(new Transport(() => new HttpResponseMessage(status)), new Spend());

        await Assert.ThrowsAsync<AiTutorServiceException>(() => gemini.SendAsync(Call(), CancellationToken.None));
    }

    [Fact]
    public void WithoutAKeyGeminiIsUnconfigured()
    {
        var gemini = new GeminiConnection(new HttpClient(), null, "m", new Uri("https://x.test"), TimeSpan.FromSeconds(5), 1000,
            AiSpendProviders.Gemini, new Spend(), NullLogger.Instance);

        Assert.False(gemini.IsConfigured);
    }

    // ------------------------------------------------------------------ OpenAI (learners' keys)

    [Fact]
    public async Task OpenAiGetsABearerKey_AndAJsonSchemaResponseFormat()
    {
        var transport = new Transport(() => Json("""{"choices":[{"message":{"content":"{\"answer\":\"hi\",\"note\":null}","refusal":null},"finish_reason":"stop"}],"usage":{"prompt_tokens":50,"completion_tokens":7,"prompt_tokens_details":{"cached_tokens":10}}}"""));
        var spend = new Spend();
        var openAi = new OpenAiConnection(new HttpClient(transport), "sk-user", "gpt-test", new Uri("https://api.openai.test"),
            TimeSpan.FromSeconds(5), 1000, spend, NullLogger.Instance);

        var reply = await openAi.SendAsync(Call(), CancellationToken.None);

        Assert.Equal("{\"answer\":\"hi\",\"note\":null}", reply.Text);
        Assert.Equal("https://api.openai.test/v1/chat/completions", transport.Url);
        Assert.Equal("Bearer sk-user", transport.Headers["Authorization"]);

        var body = JsonNode.Parse(transport.Body!)!;
        Assert.Equal("json_schema", body["response_format"]!["type"]!.GetValue<string>());
        Assert.StartsWith("data:image/png;base64,", body["messages"]![1]!["content"]![1]!["image_url"]!["url"]!.GetValue<string>());

        // A learner's key: the learner pays, so the spend row is UserKey.
        Assert.Equal(AiSpendProviders.UserKey, Assert.Single(spend.Samples).Provider);
    }

    [Fact]
    public async Task AnOpenAiRefusalIsADecline()
    {
        var openAi = new OpenAiConnection(
            new HttpClient(new Transport(() => Json("""{"choices":[{"message":{"content":null,"refusal":"no"},"finish_reason":"stop"}]}"""))),
            "sk-user", "gpt-test", new Uri("https://api.openai.test"), TimeSpan.FromSeconds(5), 1000, new Spend(), NullLogger.Instance);

        Assert.True((await openAi.SendAsync(Call(), CancellationToken.None)).Refused);
    }

    [Fact]
    public void AnOpenAiKeyWithoutAModelIsUnusable()
    {
        var openAi = new OpenAiConnection(new HttpClient(), "sk-user", "", new Uri("https://api.openai.test"),
            TimeSpan.FromSeconds(5), 1000, new Spend(), NullLogger.Instance);

        Assert.False(openAi.IsConfigured);
    }

    // ------------------------------------------------------------------ the fix loop's parsing

    [Fact]
    public void AFencedReplyIsUnwrapped()
    {
        Assert.Equal("{\"a\":1}", LlmCompletion.StripFences("```json\n{\"a\":1}\n```"));
        Assert.Equal("{\"a\":1}", LlmCompletion.StripFences("  {\"a\":1} "));
    }

    [Fact]
    public void UnparseableJsonIsAProblemTheModelCanFix_NotAnException()
    {
        var (value, problems) = LlmCompletion.ParseAndVerify<Answer>("not json", verify: null);

        Assert.Null(value);
        Assert.Contains("not valid JSON", Assert.Single(problems));
    }

    // ------------------------------------------------------------------ generated questions

    [Fact]
    public void AGeneratedQuestionMustQuoteTheChapterItCameFrom()
    {
        var request = new ImportQuestionGenerationRequest("Ohm", "Ohm's law states that V equals I times R in a resistor.", "en", 2, "university_student");

        var grounded = new ImportAiServices.GeneratedQuestionOutput
        {
            Text = "What does Ohm's law state?", Kind = "MultipleChoice",
            Options = ["V = IR", "P = VI", "Q = CV", "F = ma"], CorrectIndex = 0,
            SourceQuote = "Ohm's law states that V equals I times R"
        };
        var invented = new ImportAiServices.GeneratedQuestionOutput
        {
            Text = "Who discovered electrons?", Kind = "MultipleChoice",
            Options = ["Thomson", "Ohm", "Volta", "Faraday"], CorrectIndex = 0,
            SourceQuote = "J. J. Thomson discovered the electron in 1897"
        };

        Assert.Empty(GeneratedQuestionRules.Problems([grounded], request));
        Assert.Contains(GeneratedQuestionRules.Problems([grounded, invented], request), p => p.Contains("source_quote"));
    }

    [Fact]
    public void GeneratedQuestionShapeIsChecked()
    {
        var request = new ImportQuestionGenerationRequest("c", "A capacitor stores energy in an electric field between its plates.", "en", 5, "child");

        var problems = GeneratedQuestionRules.Problems(
        [
            new() { Text = "Q", Kind = "TrueFalse", Options = ["True"], CorrectIndex = 3, SourceQuote = "A capacitor stores energy" },
            new() { Text = "Q2", Kind = "MultipleChoice", Options = ["a", "a", "b"], CorrectIndex = 0, SourceQuote = "A capacitor stores energy" }
        ], request);

        Assert.Contains(problems, p => p.Contains("exactly two options"));
        Assert.Contains(problems, p => p.Contains("outside its"));
        Assert.Contains(problems, p => p.Contains("identical options"));
    }

    // ------------------------------------------------------------------ helpers

    private static GeminiConnection Gemini(Transport transport, Spend spend) =>
        new(new HttpClient(transport), "g-key", "gemini-test", new Uri("https://generativelanguage.googleapis.com"),
            TimeSpan.FromSeconds(5), 1000, AiSpendProviders.Gemini, spend, NullLogger.Instance);

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Answer
    {
        public string? answer { get; init; }
    }

    private sealed class Transport : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _respond;

        public Transport(Func<HttpResponseMessage> respond) => _respond = respond;

        public string? Url { get; private set; }

        public string? Body { get; private set; }

        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri!.ToString();
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            foreach (var header in request.Headers)
                Headers[header.Key] = string.Join(",", header.Value);

            return _respond();
        }
    }

    private sealed class Spend : IAiSpendRecorder
    {
        public List<AiSpendSample> Samples { get; } = [];

        public void Record(AiSpendSample sample) => Samples.Add(sample);
    }
}
