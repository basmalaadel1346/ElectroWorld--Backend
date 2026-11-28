/* ============================================================================
   Migration 012 — importing content from PDF, ZIP or a folder
   ----------------------------------------------------------------------------
   Spec phase 2. An admin uploads a book, a set of slides or a whole folder of
   them; the system checks the files, reads the structure from the folder names,
   matches it against what exists, extracts the text, splits it into chapters,
   pulls out the questions already printed in it, and shows the admin a preview to
   fix. Only when the admin approves does anything reach the curriculum — and then
   everything arrives as a DRAFT.

   No AI anywhere in this script's flow. Chapter splitting is, in order: the
   admin's own chapter count, the PDF's bookmarks, "Chapter N" / "الفصل" / "الباب"
   headings, then plain page size. Questions are extracted by fixed rules.

   Tables
   ------
   ImportJobs        one upload, its target (university … subject) and its state
   ImportFiles       one PDF in it, with the placement read from its folder path
   ImportPages       the text of every page — what the split-screen review shows
                     on the right, and what every extracted item points back to
   ImportChapters    the proposed chapters, which the admin may rename, merge,
                     split, move and reorder before approving
   ImportQuestions   questions found in the PDF, with the answer key when there is
                     one; the admin sets the rest "next to the page"

   And four columns on existing tables, so an approved lesson keeps pointing at the
   page it came from (every primary item has a page number):
     Lessons.SourceFileId, SourceStartPage, SourceEndPage
     LessonContents.SourceFileId, SourcePage

   The original files live under the private media root (originals/…), never under
   /uploads: the admin may download the book, a student never sees it.

   Order and safety: each part is one transaction (XACT_ABORT ON); every step is
   guarded, so the script is safe to re-run. LearningContent schema only.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'LearningContent.Universities') IS NULL
    THROW 51201, N'012: run 011 first.', 1;
GO


/* ============================================================================
   Part 1 — ImportJobs, ImportFiles
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.ImportJobs', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.ImportJobs
        (
            Id                      INT IDENTITY(1,1)   NOT NULL,
            -- Queued → Processing → ReadyForReview → Approved; or Failed / Cancelled.
            Status                  NVARCHAR(20)        NOT NULL,
            -- pdf | zip | folder
            SourceKind              NVARCHAR(10)        NOT NULL,
            OriginalName            NVARCHAR(300)       NOT NULL,
            -- Where the content goes. A university import names its university (and
            -- usually faculty and year); a kids-track import names the track instead.
            UniversityId            INT                 NULL,
            FacultyId               INT                 NULL,
            StudyYearId             INT                 NULL,
            DepartmentId            INT                 NULL,
            TrackId                 INT                 NULL,
            -- The admin's own chapter count — first in the splitting order. Null = let
            -- bookmarks, headings or size decide.
            ChapterCount            INT                 NULL,
            -- Pages per lesson when a chapter has no sub-headings to split it on.
            LessonPages             INT                 NOT NULL
                CONSTRAINT DF_ImportJobs_LessonPages DEFAULT (4),
            ExtractImages           BIT                 NOT NULL
                CONSTRAINT DF_ImportJobs_ExtractImages DEFAULT (1),
            TotalBytes              BIGINT              NOT NULL,
            FileCount               INT                 NOT NULL,
            -- "At every upload the admin acknowledges they have the right to use the
            -- content": who, and when. Required — an upload without it is refused.
            RightsAcknowledgedAt    DATETIME2(3)        NOT NULL,
            CreatedByUserId         UNIQUEIDENTIFIER    NOT NULL,
            ApprovedByUserId        UNIQUEIDENTIFIER    NULL,
            Error                   NVARCHAR(1000)      NULL,
            CreatedAt               DATETIME2(3)        NOT NULL
                CONSTRAINT DF_ImportJobs_CreatedAt DEFAULT (SYSUTCDATETIME()),
            UpdatedAt               DATETIME2(3)        NOT NULL
                CONSTRAINT DF_ImportJobs_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            ProcessingStartedAt     DATETIME2(3)        NULL,
            CompletedAt             DATETIME2(3)        NULL,
            ApprovedAt              DATETIME2(3)        NULL,
            RowVersion              ROWVERSION          NOT NULL,

            CONSTRAINT PK_ImportJobs PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT CK_ImportJobs_Status CHECK (Status IN
                (N'Queued', N'Processing', N'ReadyForReview', N'Approved', N'Failed', N'Cancelled')),
            CONSTRAINT CK_ImportJobs_SourceKind CHECK (SourceKind IN (N'pdf', N'zip', N'folder')),
            CONSTRAINT CK_ImportJobs_LessonPages CHECK (LessonPages BETWEEN 1 AND 50),
            CONSTRAINT CK_ImportJobs_ChapterCount CHECK (ChapterCount IS NULL OR ChapterCount BETWEEN 1 AND 200),
            CONSTRAINT FK_ImportJobs_Universities FOREIGN KEY (UniversityId)
                REFERENCES LearningContent.Universities (Id),
            CONSTRAINT FK_ImportJobs_Tracks FOREIGN KEY (TrackId)
                REFERENCES LearningContent.Tracks (Id)
        );

        -- The worker's poll ("the oldest Queued job") and the admin's list.
        CREATE INDEX IX_ImportJobs_Status_CreatedAt ON LearningContent.ImportJobs (Status, CreatedAt);
        CREATE INDEX IX_ImportJobs_UniversityId ON LearningContent.ImportJobs (UniversityId);
    END

    IF OBJECT_ID(N'LearningContent.ImportFiles', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.ImportFiles
        (
            Id                  INT IDENTITY(1,1)   NOT NULL,
            ImportJobId         INT                 NOT NULL,
            -- The file's path inside the upload ("Circuits 1/Books/Hayt 2026 Dr Ahmed/hayt.pdf").
            RelativePath        NVARCHAR(500)       NOT NULL,
            -- Where it is stored, relative to the private media root (originals/…).
            StoredPath          NVARCHAR(500)       NULL,
            SizeBytes           BIGINT              NOT NULL,
            Sha256              CHAR(64)            NULL,
            -- Read from the file's own bytes, never from its name.
            MediaType           NVARCHAR(50)        NULL,
            PageCount           INT                 NULL,
            ScannedPageCount    INT                 NULL,
            -- The placement read from the folder path (Subject / Type / Reference),
            -- editable in the preview.
            SubjectTitle        NVARCHAR(200)       NULL,
            SourceType          NVARCHAR(10)        NULL,
            ReferenceTitle      NVARCHAR(300)       NULL,
            AcademicYear        SMALLINT            NULL,
            InstructorName      NVARCHAR(150)       NULL,
            InstructorRole      NVARCHAR(10)        NULL,
            -- What it matched: an existing subject / reference it will be ADDED TO, or
            -- null when approving will CREATE one.
            MatchedTrackId      INT                 NULL,
            MatchedReferenceId  INT                 NULL,
            -- How its chapters were found: Manual | Bookmarks | Headings | Size.
            ChapterSplitMethod  NVARCHAR(20)        NULL,
            -- Pending → Extracted, or Skipped (not a PDF) / Failed (unreadable).
            Status              NVARCHAR(12)        NOT NULL,
            Error               NVARCHAR(500)       NULL,

            CONSTRAINT PK_ImportFiles PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT FK_ImportFiles_ImportJobs FOREIGN KEY (ImportJobId)
                REFERENCES LearningContent.ImportJobs (Id) ON DELETE CASCADE,
            CONSTRAINT CK_ImportFiles_Status CHECK (Status IN (N'Pending', N'Extracted', N'Skipped', N'Failed')),
            CONSTRAINT CK_ImportFiles_SourceType CHECK (SourceType IS NULL OR SourceType IN (N'book', N'slides', N'section'))
        );

        CREATE INDEX IX_ImportFiles_ImportJobId ON LearningContent.ImportFiles (ImportJobId);
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 2 — ImportPages, ImportChapters, ImportQuestions
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.ImportPages', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.ImportPages
        (
            Id              BIGINT IDENTITY(1,1)    NOT NULL,
            ImportFileId    INT                     NOT NULL,
            PageNumber      INT                     NOT NULL,
            Text            NVARCHAR(MAX)           NOT NULL,
            CharCount       INT                     NOT NULL,
            -- No usable text layer: an image of a page. Needs OCR before it can be used.
            IsScanned       BIT                     NOT NULL,

            CONSTRAINT PK_ImportPages PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT UQ_ImportPages_File_Page UNIQUE (ImportFileId, PageNumber),
            CONSTRAINT FK_ImportPages_ImportFiles FOREIGN KEY (ImportFileId)
                REFERENCES LearningContent.ImportFiles (Id) ON DELETE CASCADE
        );
    END

    IF OBJECT_ID(N'LearningContent.ImportChapters', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.ImportChapters
        (
            Id              INT IDENTITY(1,1)   NOT NULL,
            ImportFileId    INT                 NOT NULL,
            Title           NVARCHAR(200)       NOT NULL,
            StartPage       INT                 NOT NULL,
            EndPage         INT                 NOT NULL,
            SortOrder       INT                 NOT NULL,
            -- An existing chapter of the subject this one will be added to, or null
            -- for a new chapter.
            MatchedLevelId  INT                 NULL,
            -- The chapter (level) approval created or added to.
            LevelId         INT                 NULL,

            CONSTRAINT PK_ImportChapters PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT FK_ImportChapters_ImportFiles FOREIGN KEY (ImportFileId)
                REFERENCES LearningContent.ImportFiles (Id) ON DELETE CASCADE,
            CONSTRAINT CK_ImportChapters_Pages CHECK (StartPage >= 1 AND EndPage >= StartPage)
        );

        CREATE INDEX IX_ImportChapters_ImportFileId ON LearningContent.ImportChapters (ImportFileId, SortOrder);
    END

    IF OBJECT_ID(N'LearningContent.ImportQuestions', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.ImportQuestions
        (
            Id                  INT IDENTITY(1,1)   NOT NULL,
            ImportFileId        INT                 NOT NULL,
            PageNumber          INT                 NOT NULL,
            -- The number printed beside it, as printed ("3", "٣").
            Number              NVARCHAR(10)        NULL,
            -- MultipleChoice | TrueFalse
            Kind                NVARCHAR(20)        NOT NULL,
            Text                NVARCHAR(2000)      NOT NULL,
            -- ["option a", "option b", …] in printed order.
            OptionsJson         NVARCHAR(MAX)       NOT NULL,
            -- Index into the options of the correct answer, or null when the book has
            -- no answer key for it — then the admin sets it before it can be activated.
            CorrectIndex        INT                 NULL,
            -- Key (from the book's answer key) | Admin (set in the preview) | None.
            AnswerSource        NVARCHAR(10)        NOT NULL,
            -- Draft | Discarded (the admin dropped it in the preview).
            Status              NVARCHAR(12)        NOT NULL,
            -- The Assessment question approval created (a draft, inactive).
            CreatedQuestionId   INT                 NULL,

            CONSTRAINT PK_ImportQuestions PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT FK_ImportQuestions_ImportFiles FOREIGN KEY (ImportFileId)
                REFERENCES LearningContent.ImportFiles (Id) ON DELETE CASCADE,
            CONSTRAINT CK_ImportQuestions_Kind CHECK (Kind IN (N'MultipleChoice', N'TrueFalse')),
            CONSTRAINT CK_ImportQuestions_AnswerSource CHECK (AnswerSource IN (N'Key', N'Admin', N'None')),
            CONSTRAINT CK_ImportQuestions_Status CHECK (Status IN (N'Draft', N'Discarded'))
        );

        CREATE INDEX IX_ImportQuestions_ImportFileId ON LearningContent.ImportQuestions (ImportFileId, PageNumber);
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 3 — every imported item keeps its page
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.Lessons', N'SourceFileId') IS NULL
        ALTER TABLE LearningContent.Lessons ADD SourceFileId INT NULL;

    IF COL_LENGTH(N'LearningContent.Lessons', N'SourceStartPage') IS NULL
        ALTER TABLE LearningContent.Lessons ADD SourceStartPage INT NULL;

    IF COL_LENGTH(N'LearningContent.Lessons', N'SourceEndPage') IS NULL
        ALTER TABLE LearningContent.Lessons ADD SourceEndPage INT NULL;

    IF COL_LENGTH(N'LearningContent.LessonContents', N'SourceFileId') IS NULL
        ALTER TABLE LearningContent.LessonContents ADD SourceFileId INT NULL;

    IF COL_LENGTH(N'LearningContent.LessonContents', N'SourcePage') IS NULL
        ALTER TABLE LearningContent.LessonContents ADD SourcePage INT NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    -- No ON DELETE: an import's files are kept as long as content points at them.
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Lessons_ImportFiles')
        ALTER TABLE LearningContent.Lessons
            ADD CONSTRAINT FK_Lessons_ImportFiles FOREIGN KEY (SourceFileId)
                REFERENCES LearningContent.ImportFiles (Id);

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_LessonContents_ImportFiles')
        ALTER TABLE LearningContent.LessonContents
            ADD CONSTRAINT FK_LessonContents_ImportFiles FOREIGN KEY (SourceFileId)
                REFERENCES LearningContent.ImportFiles (Id);

COMMIT TRANSACTION;
GO

PRINT N'012: content import is in place.';
GO
