namespace ContentBL.DTOs;

/// <summary>
/// What an upload carries besides its files (the multipart form's other fields).
/// </summary>
/// <param name="AcknowledgeRights">
/// Required, and must be true: "at every upload the admin acknowledges they have the
/// right to use the content". Recorded with the import (who and when).
/// </param>
/// <param name="UniversityId">The target university — required for a university import.</param>
/// <param name="FacultyId">Optional when the folder levels name it.</param>
/// <param name="StudyYearId">Optional when the folder levels name it; required to CREATE subjects.</param>
/// <param name="DepartmentId">When the year has departments.</param>
/// <param name="TrackId">
/// A known target instead of matching by name: a university subject, or the kids track
/// (Platform admin only — "the Child track uses the same import pipeline").
/// </param>
/// <param name="ChapterCount">How many chapters each book has — first in the splitting order. Optional.</param>
/// <param name="LessonPages">Pages per lesson when a chapter has no sub-headings. Default 4.</param>
/// <param name="SubjectTitle">Default subject for files whose path does not name one (a single PDF).</param>
/// <param name="SourceType">Default source type: book | slides | section.</param>
/// <param name="ReferenceTitle">Default reference title.</param>
/// <param name="GenerateQuestions">
/// Also propose AI-generated questions from each chapter's text (in addition to the ones
/// printed in the book). Off by default; generated questions are drafts marked Generated.
/// </param>
public sealed record CreateImportRequest(
    bool AcknowledgeRights,
    int? UniversityId = null,
    int? FacultyId = null,
    int? StudyYearId = null,
    int? DepartmentId = null,
    int? TrackId = null,
    int? ChapterCount = null,
    int? LessonPages = null,
    bool ExtractImages = true,
    string? SubjectTitle = null,
    string? SourceType = null,
    string? ReferenceTitle = null,
    short? AcademicYear = null,
    string? InstructorName = null,
    string? InstructorRole = null,
    bool GenerateQuestions = false);

/// <summary>One uploaded file: its bytes and its path inside the upload ("Subject/Books/2026 Dr X/book.pdf").</summary>
public sealed record UploadedFile(string RelativePath, Stream Content, long Length);

public sealed record ImportJobSummary(
    int Id, string Status, string SourceKind, string OriginalName, int FileCount, long TotalBytes,
    int? UniversityId, int? TrackId, DateTime CreatedAt, DateTime? CompletedAt, DateTime? ApprovedAt, string? Error);

/// <summary>GET /api/admin/imports/{id} — the preview the admin reviews before approving.</summary>
public sealed record ImportJobResponse(
    int Id,
    string Status,
    string SourceKind,
    string OriginalName,
    int? UniversityId,
    int? FacultyId,
    int? StudyYearId,
    int? DepartmentId,
    int? TrackId,
    int? ChapterCount,
    int LessonPages,
    bool ExtractImages,
    long TotalBytes,
    int FileCount,
    DateTime RightsAcknowledgedAt,
    string? Error,
    DateTime CreatedAt,
    DateTime? CompletedAt,
    DateTime? ApprovedAt,
    List<ImportFileResponse> Files)
{
    /// <summary>The admin asked for AI-generated questions too.</summary>
    public bool GenerateQuestions { get; init; }

    /// <summary>The Drive folder this import came from.</summary>
    public int? DriveSourceId { get; init; }

    /// <summary>For a Drive sync: AddDrafts | Overwrite.</summary>
    public string? UpdateMode { get; init; }

    /// <summary>Download progress of a Drive import (status Fetching).</summary>
    public ImportFetchProgress? Progress { get; init; }

    /// <summary>Set when the quiz step after approval failed; POST …/retry-quizzes (or the worker) fixes it.</summary>
    public string? QuizCreationError { get; init; }

    public DateTime? QuizCreationFailedAt { get; init; }

    /// <summary>
    /// Draft questions with no correct answer (first 200) — each with its page, so the
    /// review screen can open the original beside it and set the answer inline (PATCH
    /// …/questions/{id} with correctIndex). The same count approval reports.
    /// </summary>
    public List<ImportQuestionResponse> UnansweredQuestions { get; init; } = [];
}

/// <param name="TotalFiles">Null until the folder has been listed.</param>
public sealed record ImportFetchProgress(int FetchedFiles, int? TotalFiles, long FetchedBytes, long? TotalBytes);

/// <param name="SubjectAction">AddTo (an existing subject matched) | Create.</param>
/// <param name="ReferenceAction">AddTo | Create | None (kids track: no references).</param>
/// <param name="UnassignedPages">Pages in no chapter — usually front matter. Pull them in if they matter.</param>
public sealed record ImportFileResponse(
    int Id,
    string RelativePath,
    string Status,
    string? Error,
    int? PageCount,
    int? ScannedPageCount,
    string? SubjectTitle,
    string? SourceType,
    string? ReferenceTitle,
    short? AcademicYear,
    string? InstructorName,
    string? InstructorRole,
    string SubjectAction,
    int? MatchedSubjectId,
    string ReferenceAction,
    int? MatchedReferenceId,
    string? ChapterSplitMethod,
    int UnassignedPages,
    int QuestionCount,
    int QuestionsWithoutAnswer,
    List<ImportChapterResponse> Chapters);

/// <param name="Action">AddTo (an existing chapter of the subject) | Create.</param>
/// <param name="Lessons">The lessons approval will make from it — computed, read-only.</param>
public sealed record ImportChapterResponse(
    int Id, string Title, int StartPage, int EndPage, int SortOrder,
    string Action, int? MatchedLevelId, int? LevelId, List<ImportLessonPreview> Lessons);

public sealed record ImportLessonPreview(string Title, int StartPage, int EndPage);

public sealed record ImportQuestionResponse(
    int Id, int FileId, int PageNumber, string? Number, string Kind, string Text,
    List<string> Options, int? CorrectIndex, string AnswerSource, string Status, int? CreatedQuestionId)
{
    /// <summary>Printed (found in the book) | Generated (proposed by the AI — review it like any other).</summary>
    public string Origin { get; init; } = "Printed";

    /// <summary>The lesson it was placed in at approval.</summary>
    public int? TargetLessonId { get; init; }
}

/// <summary>
/// One page of the original, for the split-screen review: its text, and every word with
/// its box (points, origin top-left) so the screen can highlight where an item came from.
/// </summary>
/// <param name="TextSource">Text (the PDF's own text) | Ocr (read from the page image — check it) | None (scanned, unread).</param>
/// <param name="OcrProvider">Who read an OCR page.</param>
public sealed record ImportPageResponse(
    int FileId, int PageNumber, int PageCount, string Text, bool IsScanned,
    double Width, double Height, List<ImportPageWord> Words, string TextSource = "Text", string? OcrProvider = null);

public sealed record ImportPageWord(string Text, double X, double Y, double Width, double Height);

/// <summary>Fix where a file goes. Only while the import is ReadyForReview.</summary>
public sealed record UpdateImportFileRequest(
    string? SubjectTitle, string? SourceType, string? ReferenceTitle,
    short? AcademicYear, string? InstructorName, string? InstructorRole);

/// <param name="LevelId">
/// Add this chapter to an existing chapter of the subject (its id), or null to create a
/// new one. Optional: omit to keep what matching chose.
/// </param>
public sealed record UpdateImportChapterRequest(string Title, int StartPage, int EndPage, int? LevelId = null, bool ClearLevel = false);

public sealed record SplitImportChapterRequest(int AtPage, string? NewTitle = null);

public sealed record MergeImportChaptersRequest(List<int> ChapterIds);

public sealed record ReorderImportChaptersRequest(List<int> OrderedIds);

/// <param name="CorrectIndex">Set the answer "next to the page" (0-based into the options).</param>
/// <param name="Discard">Drop the question: it is not created on approval.</param>
public sealed record UpdateImportQuestionRequest(
    string? Text = null, List<string>? Options = null, int? CorrectIndex = null, bool? Discard = null);

/// <summary>What approval created — every item a Draft.</summary>
public sealed record ImportApprovalResponse(
    int ImportId,
    List<int> SubjectsCreated,
    List<int> SubjectsAddedTo,
    List<int> ReferencesCreated,
    List<int> ReferencesAddedTo,
    int ChaptersCreated,
    int ChaptersAddedTo,
    int LessonsCreated,
    int ImagesExtracted,
    int QuestionsCreated,
    List<string> Warnings,
    int QuestionsWithoutAnswer = 0,
    bool QuizCreationFailed = false)
{
    /// <summary>Drive sync in Overwrite mode: existing lessons updated in place (same ids, progress kept).</summary>
    public int LessonsUpdated { get; init; }

    /// <summary>Drive sync in Overwrite mode: published lessons the new version no longer has, now Hidden (never deleted).</summary>
    public int LessonsHidden { get; init; }
}

/// <summary>GET /api/content/lessons/{id}/source — the split-screen for an approved lesson.</summary>
/// <param name="ImportId">With <paramref name="FileId"/>, where to fetch the pages: GET /api/admin/imports/{importId}/files/{fileId}/pages/{n}.</param>
/// <param name="Blocks">The lesson's content blocks with the page each came from.</param>
public sealed record LessonSourceResponse(
    int LessonId, int? ImportId, int? FileId, string? FileName, int? StartPage, int? EndPage, List<LessonSourceBlock> Blocks);

public sealed record LessonSourceBlock(int ContentId, string ContentType, string? Text, string? MediaUrl, int? SourcePage);

/// <summary>POST /api/admin/imports/uploads — open a resumable upload of one PDF or ZIP.</summary>
public sealed record OpenImportUploadRequest(string FileName, long TotalBytes);

/// <param name="ReceivedBytes">Bytes stored so far: the offset the next chunk must start at.</param>
/// <param name="ChunkBytes">The largest chunk accepted.</param>
/// <param name="Status">Open | Complete | Expired.</param>
/// <param name="ImportId">The import it became, once completed.</param>
public sealed record ImportUploadResponse(
    Guid Id, string FileName, long TotalBytes, long ReceivedBytes, long ChunkBytes, string Status, DateTime ExpiresAt, int? ImportId);
