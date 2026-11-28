using System.Text.Json;
using System.Text.Json.Serialization;
using AIIntegration.Llm;
using AIIntegration.Tutoring;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Content;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;

namespace AIIntegration.Routing;

/// <summary>
/// The content import's AI steps — OCR of scanned pages, and questions generated from a
/// chapter — over the platform's model paths in order (<c>Ai:Import:Providers</c>; the
/// free Gemini model first), each reply through the verify-and-fix loop. The FastAPI
/// service has no such endpoints and is never in this route.
///
/// Admin-triggered work, so no learner key is involved; the route is the platform's.
/// </summary>
internal sealed class ImportAiServices : IImportAiServices
{
    private const string Seam = "import";

    private static readonly Dictionary<string, JsonElement> OcrSchema = Schema("""
        {"type":"object","properties":{
            "text":{"type":"string","description":"The page's text, exactly as printed, in reading order."},
            "language":{"type":"string","enum":["ar","en","mixed","none"]}
        },"required":["text","language"],"additionalProperties":false}
        """);

    private static readonly Dictionary<string, JsonElement> QuestionSchema = Schema("""
        {"type":"object","properties":{"questions":{"type":"array","items":{"type":"object","properties":{
            "text":{"type":"string"},
            "kind":{"type":"string","enum":["MultipleChoice","TrueFalse"]},
            "options":{"type":"array","items":{"type":"string"}},
            "correct_index":{"type":"integer"},
            "source_quote":{"type":"string","description":"The exact sentence of the text that answers the question."}
        },"required":["text","kind","options","correct_index","source_quote"],"additionalProperties":false}}},
        "required":["questions"],"additionalProperties":false}
        """);

    private const string OcrPreamble = """
        You transcribe one scanned page of an educational book or lecture slide.

        Rules (absolute):
        - Copy the text exactly as printed. Do not translate, correct, summarise, explain or add anything.
        - Keep the reading order. Arabic is read right to left; keep each Arabic line as one line in its logical order.
        - Keep line breaks between lines, headings on their own lines, numbered items ("1.", "١.", "Q3") and option
          markers ("a)", "b)", "أ)", "ب)") exactly as printed, each option on its own line.
        - Equations and units as plain text (V = I × R, 5 Ω).
        - Text that is part of an image (a figure's labels) only if it is legible; never describe the image itself.
        - A page with no readable text: an empty text and language "none".
        """;

    private const string QuestionPreamble = """
        You write review questions for one chapter of a course, from the chapter's text only.

        Rules (absolute):
        - Every question must be answerable from the given text alone. Quote, in source_quote, the exact sentence
          of the text that answers it, copied character for character.
        - Multiple choice: 4 options, exactly one correct, all plausible, no "all/none of the above", no option that is
          a trivial variation of another. True/False: options exactly ["True","False"] in English, ["صح","خطأ"] in Arabic.
        - correct_index is the 0-based index of the correct option. Spread the correct answers over the positions.
        - Write in the language of the text. Short, clear, unambiguous wording at the audience's level.
        - No question about page numbers, figures you cannot see, or the book itself.
        - Mix recall and understanding; prefer understanding.
        """;

    private readonly AiPaths _paths;
    private readonly AiCircuitBreakerRegistry _breakers;
    private readonly AiSettings _settings;
    private readonly ILogger<ImportAiServices> _logger;

    public ImportAiServices(AiPaths paths, AiCircuitBreakerRegistry breakers, IOptions<AiSettings> options, ILogger<ImportAiServices> logger)
    {
        _paths = paths;
        _breakers = breakers;
        _settings = options.Value;
        _logger = logger;
    }

    public bool CanReadScannedPages => Route().Any(c => c.Usable);

    public bool CanGenerateQuestions => Route().Any(c => c.Usable);

    public async Task<ImportOcrResult?> ReadPageAsync(byte[] image, string mediaType, CancellationToken cancellationToken = default)
    {
        var route = Route();
        if (!route.Any(c => c.Usable))
            return null;

        var call = new LlmCall(
            "ocr", OcrPreamble, "Transcribe the page in the image.",
            [LlmUserPart.Image(mediaType, Convert.ToBase64String(image)), LlmUserPart.Text("Transcribe this page.")],
            OcrSchema, LlmEffort.Low, 8000);

        try
        {
            return await new AiChainPolicy(Seam, _settings.EnableAutomaticFailover, _logger).RunAsync(
                "ocr", route,
                async (connection, ct) =>
                {
                    var result = await LlmCompletion.CompleteAsync<OcrOutput>(
                        connection, call, output => output.Text.Length > 60_000 ? ["The text is far too long for one page."] : [],
                        _settings.VerifyFix.EffectiveMaxAttempts, _logger, ct);

                    return result.Refused || string.IsNullOrWhiteSpace(result.Value!.Text)
                        ? null
                        : new ImportOcrResult(result.Value.Text.Trim(), connection.Provider);
                },
                cancellationToken);
        }
        catch (AiTutorServiceException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<ImportGeneratedQuestion>> GenerateQuestionsAsync(
        ImportQuestionGenerationRequest request, CancellationToken cancellationToken = default)
    {
        var route = Route();
        if (!route.Any(c => c.Usable))
            return [];

        var audience = AiAudiences.Normalize(request.Audience) == AiAudiences.UniversityStudent
            ? "university engineering students"
            : "children aged 6 to 15";

        var call = new LlmCall(
            "question-generation", QuestionPreamble,
            $"Audience: {audience}. Language: {(request.Language == "ar" ? "Arabic" : "English")}. Questions wanted: {request.Count}.",
            [LlmUserPart.Text($"Chapter: {request.ChapterTitle}\n\n<chapter_text>\n{request.Text}\n</chapter_text>")],
            QuestionSchema, LlmEffort.Medium, 6000);

        try
        {
            return await new AiChainPolicy(Seam, _settings.EnableAutomaticFailover, _logger).RunAsync(
                "question-generation", route,
                async (connection, ct) =>
                {
                    var result = await LlmCompletion.CompleteAsync<QuestionsOutput>(
                        connection, call, output => GeneratedQuestionRules.Problems(output.Questions, request),
                        _settings.VerifyFix.EffectiveMaxAttempts, _logger, ct);

                    if (result.Refused)
                        return (IReadOnlyList<ImportGeneratedQuestion>)[];

                    return result.Value!.Questions
                        .Take(request.Count)
                        .Select(q => new ImportGeneratedQuestion(q.Text.Trim(), q.Kind, q.Options.Select(o => o.Trim()).ToList(), q.CorrectIndex, q.SourceQuote))
                        .ToList();
                },
                cancellationToken);
        }
        catch (AiTutorServiceException)
        {
            return [];
        }
    }

    private List<AiCandidate<ILlmConnection>> Route()
    {
        var route = new List<AiCandidate<ILlmConnection>>();

        foreach (var name in _settings.Import.ProvidersInOrder)
        {
            ILlmConnection? connection = AiProviders.Normalize(name) switch
            {
                AiProviders.Gemini => _paths.Gemini,
                AiProviders.Direct => _paths.Claude,
                _ => null
            };

            if (connection is not null && route.All(c => c.Name != connection.Provider))
                route.Add(new AiCandidate<ILlmConnection>(connection.Provider, connection, connection.IsConfigured,
                    _breakers.For($"{Seam}:{connection.Provider}")));
        }

        return route;
    }

    private static Dictionary<string, JsonElement> Schema(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private sealed class OcrOutput
    {
        [JsonPropertyName("text")]
        public string Text { get; init; } = string.Empty;

        [JsonPropertyName("language")]
        public string? Language { get; init; }
    }

    internal sealed class QuestionsOutput
    {
        [JsonPropertyName("questions")]
        public IReadOnlyList<GeneratedQuestionOutput> Questions { get; init; } = [];
    }

    internal sealed class GeneratedQuestionOutput
    {
        [JsonPropertyName("text")]
        public string Text { get; init; } = string.Empty;

        [JsonPropertyName("kind")]
        public string Kind { get; init; } = string.Empty;

        [JsonPropertyName("options")]
        public IReadOnlyList<string> Options { get; init; } = [];

        [JsonPropertyName("correct_index")]
        public int CorrectIndex { get; init; }

        [JsonPropertyName("source_quote")]
        public string SourceQuote { get; init; } = string.Empty;
    }
}

/// <summary>
/// What a generated question must satisfy before anyone sees it — the verify half of the
/// verify-and-fix loop for question generation. The most important rule is grounding:
/// the quote that answers the question must really be in the chapter's text, so a
/// question the model made up from general knowledge is sent back.
/// </summary>
internal static class GeneratedQuestionRules
{
    public static IReadOnlyList<string> Problems(
        IReadOnlyList<ImportAiServices.GeneratedQuestionOutput> questions, ImportQuestionGenerationRequest request)
    {
        var problems = new List<string>();

        if (questions.Count == 0)
            problems.Add("There are no questions. Write the requested number of questions.");

        var text = Squash(request.Text);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            var label = $"Question {i + 1}";

            if (string.IsNullOrWhiteSpace(q.Text) || q.Text.Length > 1000)
                problems.Add($"{label} has no text, or text over 1000 characters.");
            else if (!seen.Add(Squash(q.Text)))
                problems.Add($"{label} repeats an earlier question. Ask about something else.");

            var options = q.Options.Select(o => o?.Trim() ?? string.Empty).ToList();

            if (q.Kind == "TrueFalse")
            {
                if (options.Count != 2)
                    problems.Add($"{label} is True/False and must have exactly two options.");
            }
            else if (q.Kind == "MultipleChoice")
            {
                if (options.Count is < 3 or > 6)
                    problems.Add($"{label} must have 3 to 6 options (4 preferred).");
            }
            else
            {
                problems.Add($"{label} has kind '{Short(q.Kind)}'; use MultipleChoice or TrueFalse.");
            }

            if (options.Any(string.IsNullOrWhiteSpace))
                problems.Add($"{label} has an empty option.");
            else if (options.Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Count)
                problems.Add($"{label} has two identical options.");

            if (q.CorrectIndex < 0 || q.CorrectIndex >= options.Count)
                problems.Add($"{label} has correct_index {q.CorrectIndex}, outside its {options.Count} options.");

            var quote = Squash(q.SourceQuote);

            if (quote.Length < 8 || !text.Contains(quote, StringComparison.OrdinalIgnoreCase))
                problems.Add($"{label}: source_quote is not copied exactly from the chapter text. Quote the sentence that "
                             + "answers it character for character, or replace the question with one the text answers.");
        }

        if (questions.Count > request.Count)
            problems.Add($"There are {questions.Count} questions; write at most {request.Count}.");

        return problems;
    }

    private static string Squash(string? value) =>
        string.Concat((value ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));

    private static string Short(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "(empty)" : new string(value.Trim().Take(20).Where(char.IsLetterOrDigit).ToArray());
}
