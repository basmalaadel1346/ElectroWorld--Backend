namespace Shared.Content;

/// <summary>
/// The AI help the content import uses, implemented by the AI integration so the Content
/// module stays free of any model client:
///
/// * <b>OCR</b> — reads the image of a scanned page;
/// * <b>question generation</b> — proposes questions from a chapter's text, when the
///   admin asked for them.
///
/// Both run through the platform's import route (the free Gemini model first) and the
/// verify-and-fix loop. Neither is ever required: unavailable means "no OCR / no
/// generated questions", and the import carries on as before.
/// </summary>
public interface IImportAiServices
{
    bool CanReadScannedPages { get; }

    bool CanGenerateQuestions { get; }

    /// <summary>The page's text, or null when no provider could read it.</summary>
    Task<ImportOcrResult?> ReadPageAsync(byte[] image, string mediaType, CancellationToken cancellationToken = default);

    /// <summary>Questions grounded in the text, or an empty list when none could be produced.</summary>
    Task<IReadOnlyList<ImportGeneratedQuestion>> GenerateQuestionsAsync(
        ImportQuestionGenerationRequest request, CancellationToken cancellationToken = default);
}

/// <param name="Provider">Who read it (Gemini, Direct …) — shown on the review screen.</param>
public sealed record ImportOcrResult(string Text, string Provider);

/// <param name="Audience">child | university_student — the wording and level the questions are written for.</param>
/// <param name="Language">ar | en — the language of the text, and of the questions.</param>
public sealed record ImportQuestionGenerationRequest(
    string ChapterTitle, string Text, string Language, int Count, string Audience);

/// <param name="Kind">MultipleChoice | TrueFalse.</param>
/// <param name="SourceQuote">The sentence of the text the question is answered by — how the review screen points at the page.</param>
public sealed record ImportGeneratedQuestion(
    string Text, string Kind, IReadOnlyList<string> Options, int CorrectIndex, string SourceQuote);

/// <summary>No AI: no OCR and no generated questions. Used when the AI integration is not registered.</summary>
public sealed class NullImportAiServices : IImportAiServices
{
    public static readonly NullImportAiServices Instance = new();

    public bool CanReadScannedPages => false;

    public bool CanGenerateQuestions => false;

    public Task<ImportOcrResult?> ReadPageAsync(byte[] image, string mediaType, CancellationToken cancellationToken = default) =>
        Task.FromResult<ImportOcrResult?>(null);

    public Task<IReadOnlyList<ImportGeneratedQuestion>> GenerateQuestionsAsync(
        ImportQuestionGenerationRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ImportGeneratedQuestion>>([]);
}
