namespace Shared.Assessment;

/// <summary>
/// How a content import hands the questions it found in a PDF to the Assessment module —
/// without Content referencing AssessmentBL.
///
/// Everything it creates is a DRAFT: the lesson quiz is inactive and so is every
/// question, so nothing reaches a student until an admin reviews and activates it — and
/// activation keeps its own rules (a multiple-choice question needs exactly one correct
/// answer; an image needs a description).
/// </summary>
public interface IImportedQuestionWriter
{
    /// <summary>
    /// Creates an inactive LessonQuiz for the lesson holding the questions, in order. A
    /// question without a known answer is created with no correct option — it simply
    /// cannot be activated until an admin sets one. A lesson quiz names its lesson only
    /// (CK_Quizzes_TypeMatchesReference): the level is the lesson's.
    ///
    /// Idempotent by <paramref name="importKey"/>: when a quiz with that key already
    /// exists, nothing is created and its id and question ids are returned instead, so a
    /// retried import step never duplicates a quiz. Without a key every call creates one.
    /// </summary>
    /// <param name="importKey">
    /// "import:{jobId}:lesson:{lessonId}" — at most 100 characters, unique across quizzes
    /// (UQ_Quizzes_ImportKey). Null for no idempotency.
    /// </param>
    Task<ImportedQuizResult> CreateDraftLessonQuizAsync(
        int lessonId,
        string title,
        IReadOnlyList<ImportedQuestion> questions,
        string? importKey = null,
        CancellationToken cancellationToken = default);
}

/// <param name="Text">The question as printed.</param>
/// <param name="Kind">MultipleChoice | TrueFalse.</param>
/// <param name="Options">The options as printed, in order.</param>
/// <param name="CorrectIndex">Index of the correct option, or null when unknown.</param>
/// <param name="SourcePage">The page it was printed on — every primary item keeps its page.</param>
public sealed record ImportedQuestion(
    string Text,
    string Kind,
    IReadOnlyList<string> Options,
    int? CorrectIndex,
    int SourcePage);

/// <param name="QuizId">The quiz created, or the one the import key already named.</param>
/// <param name="QuestionIds">Its questions in display order — the order they were handed in.</param>
public sealed record ImportedQuizResult(int QuizId, IReadOnlyList<int> QuestionIds);
