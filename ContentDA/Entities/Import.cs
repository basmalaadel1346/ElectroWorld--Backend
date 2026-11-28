using System.ComponentModel.DataAnnotations;

namespace ContentDA.Entities;

/// <summary>
/// One upload — a PDF, a ZIP or a folder — on its way to becoming draft content.
/// Nothing reaches the curriculum until an admin approves it, and then only as Drafts.
/// See migration 012 for the whole flow.
/// </summary>
public class ImportJob
{
    public int Id { get; set; }

    /// <summary>See <see cref="ImportJobStatuses"/>.</summary>
    public string Status { get; set; } = ImportJobStatuses.Queued;

    /// <summary>pdf | zip | folder.</summary>
    public string SourceKind { get; set; } = null!;

    public string OriginalName { get; set; } = null!;

    public int? UniversityId { get; set; }

    public int? FacultyId { get; set; }

    public int? StudyYearId { get; set; }

    public int? DepartmentId { get; set; }

    /// <summary>A known target subject — or the kids track — instead of matching by name.</summary>
    public int? TrackId { get; set; }

    /// <summary>The admin's chapter count: first in the splitting order when set.</summary>
    public int? ChapterCount { get; set; }

    public int LessonPages { get; set; } = 4;

    public bool ExtractImages { get; set; } = true;

    public long TotalBytes { get; set; }

    public int FileCount { get; set; }

    /// <summary>When the admin acknowledged having the right to use the content. Required.</summary>
    public DateTime RightsAcknowledgedAt { get; set; }

    public Guid CreatedByUserId { get; set; }

    public Guid? ApprovedByUserId { get; set; }

    public string? Error { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? ProcessingStartedAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    public DateTime? ApprovedAt { get; set; }

    /// <summary>Also propose AI-generated questions from the lesson text (migration 017). Off by default.</summary>
    public bool GenerateQuestions { get; set; }

    /// <summary>The Drive folder this import came from, for a Drive import or sync.</summary>
    public int? DriveSourceId { get; set; }

    /// <summary>For a Drive sync: AddDrafts (changed files become new drafts) | Overwrite (they update their lessons).</summary>
    public string? UpdateMode { get; set; }

    /// <summary>Approve as soon as it is ready (automatic Drive sync, under the folder's standing rights declaration).</summary>
    public bool AutoApprove { get; set; }

    public int? FetchTotalFiles { get; set; }

    public long? FetchTotalBytes { get; set; }

    public int FetchedFiles { get; set; }

    public long FetchedBytes { get; set; }

    /// <summary>Why the quiz step after approval failed, if it did. Cleared when a retry succeeds.</summary>
    public string? QuizCreationError { get; set; }

    public DateTime? QuizCreationFailedAt { get; set; }

    public int QuizRetryCount { get; set; }

    [Timestamp] public byte[] RowVersion { get; set; } = null!;

    public virtual ICollection<ImportFile> Files { get; set; } = new List<ImportFile>();
}

/// <summary>One PDF of an import, with the placement its folder path describes.</summary>
public class ImportFile
{
    public int Id { get; set; }

    public int ImportJobId { get; set; }

    public string RelativePath { get; set; } = null!;

    /// <summary>Relative to the private media root (originals/…). Never served under /uploads.</summary>
    public string? StoredPath { get; set; }

    public long SizeBytes { get; set; }

    public string? Sha256 { get; set; }

    public string? MediaType { get; set; }

    public int? PageCount { get; set; }

    public int? ScannedPageCount { get; set; }

    public string? SubjectTitle { get; set; }

    public string? SourceType { get; set; }

    public string? ReferenceTitle { get; set; }

    public short? AcademicYear { get; set; }

    public string? InstructorName { get; set; }

    public string? InstructorRole { get; set; }

    public int? MatchedTrackId { get; set; }

    public int? MatchedReferenceId { get; set; }

    public string? ChapterSplitMethod { get; set; }

    /// <summary>Pending | Extracted | Skipped | Failed.</summary>
    public string Status { get; set; } = ImportFileStatuses.Pending;

    public string? Error { get; set; }

    /// <summary>The Drive file this came from (migration 017).</summary>
    public string? DriveFileId { get; set; }

    /// <summary>Its md5 checksum, or version for a Google Doc/Slides file — what "changed" is decided on.</summary>
    public string? DriveRevision { get; set; }

    public string? DriveMimeType { get; set; }

    /// <summary>For a sync: New | Changed.</summary>
    public string? ChangeKind { get; set; }

    /// <summary>For a changed file: the earlier import of the same Drive file, whose lessons it updates or sits beside.</summary>
    public int? PreviousImportFileId { get; set; }

    public virtual ImportJob Job { get; set; } = null!;

    public virtual ICollection<ImportPage> Pages { get; set; } = new List<ImportPage>();

    public virtual ICollection<ImportChapter> Chapters { get; set; } = new List<ImportChapter>();

    public virtual ICollection<ImportQuestion> Questions { get; set; } = new List<ImportQuestion>();
}

/// <summary>The text of one page — the right-hand side of the split-screen review.</summary>
public class ImportPage
{
    public long Id { get; set; }

    public int ImportFileId { get; set; }

    public int PageNumber { get; set; }

    public string Text { get; set; } = string.Empty;

    public int CharCount { get; set; }

    /// <summary>No usable text layer — an image of a page.</summary>
    public bool IsScanned { get; set; }

    /// <summary>Text (the PDF's own text layer) | Ocr (read from the page image) | None (scanned, unread).</summary>
    public string TextSource { get; set; } = ImportTextSources.Text;

    /// <summary>The provider that read an OCR page.</summary>
    public string? OcrProvider { get; set; }
}

/// <summary>A proposed chapter: a page range of one file, editable before approval.</summary>
public class ImportChapter
{
    public int Id { get; set; }

    public int ImportFileId { get; set; }

    public string Title { get; set; } = null!;

    public int StartPage { get; set; }

    public int EndPage { get; set; }

    public int SortOrder { get; set; }

    public int? MatchedLevelId { get; set; }

    public int? LevelId { get; set; }

    public virtual ImportFile File { get; set; } = null!;
}

/// <summary>A question found printed in the PDF.</summary>
public class ImportQuestion
{
    public int Id { get; set; }

    public int ImportFileId { get; set; }

    public int PageNumber { get; set; }

    public string? Number { get; set; }

    /// <summary>MultipleChoice | TrueFalse.</summary>
    public string Kind { get; set; } = null!;

    public string Text { get; set; } = null!;

    /// <summary>The options in printed order, as a JSON array of strings.</summary>
    public string OptionsJson { get; set; } = "[]";

    /// <summary>Index of the correct option, or null when the book gave no key and the admin has not set one.</summary>
    public int? CorrectIndex { get; set; }

    /// <summary>Key | Admin | None.</summary>
    public string AnswerSource { get; set; } = ImportAnswerSources.None;

    /// <summary>Draft | Discarded.</summary>
    public string Status { get; set; } = ImportQuestionStatuses.Draft;

    public int? CreatedQuestionId { get; set; }

    /// <summary>Printed (found in the book) | Generated (proposed by the AI from the lesson text).</summary>
    public string Origin { get; set; } = ImportQuestionOrigins.Printed;

    /// <summary>The lesson it was placed in at approval — what a quiz retry works from.</summary>
    public int? TargetLessonId { get; set; }

    public virtual ImportFile File { get; set; } = null!;
}

public static class ImportJobStatuses
{
    /// <summary>A Drive import downloading its files in the background.</summary>
    public const string Fetching = "Fetching";

    public const string Queued = "Queued";
    public const string Processing = "Processing";
    public const string ReadyForReview = "ReadyForReview";
    public const string Approved = "Approved";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
}

public static class ImportFileStatuses
{
    public const string Pending = "Pending";
    public const string Extracted = "Extracted";
    public const string Skipped = "Skipped";
    public const string Failed = "Failed";
}

public static class ImportAnswerSources
{
    public const string Key = "Key";
    public const string Admin = "Admin";

    /// <summary>A generated question's answer, as the model gave it — reviewed like every other.</summary>
    public const string Ai = "Ai";
    public const string None = "None";
}

public static class ImportQuestionStatuses
{
    public const string Draft = "Draft";
    public const string Discarded = "Discarded";
}

public static class ImportTextSources
{
    public const string Text = "Text";
    public const string Ocr = "Ocr";
    public const string None = "None";
}

public static class ImportQuestionOrigins
{
    public const string Printed = "Printed";
    public const string Generated = "Generated";
}

public static class ImportSourceKinds
{
    public const string Pdf = "pdf";
    public const string Zip = "zip";
    public const string Folder = "folder";
    public const string Drive = "drive";
}

public static class ChapterSplitMethods
{
    public const string Manual = "Manual";
    public const string Bookmarks = "Bookmarks";
    public const string Headings = "Headings";
    public const string Size = "Size";
}
