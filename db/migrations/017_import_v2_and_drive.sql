/* ============================================================================
   Migration 017 — content import, second round: OCR, generated questions,
   quiz retry, resumable uploads, and Google Drive folders
   ----------------------------------------------------------------------------
   What changes, and why:

   1. ImportPages.TextSource / OcrProvider. A scanned page used to stay empty and
      flagged. It is now read by an OCR provider chain (the free Gemini model
      first) and marked 'Ocr', so the review screen can say "read by OCR — check
      it". 'None' is a scanned page no provider could read.

   2. ImportQuestions.Origin / TargetLessonId.
      * Origin: 'Printed' (found in the book, as before) or 'Generated' (proposed
        by the AI from the lesson text when the admin asked for it). Generated
        questions are drafts like every other one — inactive until reviewed.
      * TargetLessonId: the lesson a question was placed in at approval. It is
        what lets a failed quiz step be retried later: the content is committed,
        and these rows say which questions still have to become a quiz.

   3. ImportJobs: quiz retry bookkeeping (QuizCreationError / FailedAt /
      RetryCount), generated questions (GenerateQuestions), the Drive fields
      (DriveSourceId, UpdateMode, AutoApprove) and fetch progress (Fetch*). New
      status 'Fetching' (a Drive import downloading in the background) and new
      source kind 'drive'.

   4. ImportFiles: the Drive identity of a file (DriveFileId, DriveRevision,
      DriveMimeType) and, for a sync, what changed (ChangeKind 'New'|'Changed')
      and which earlier file it replaces (PreviousImportFileId).

   5. ImportUploads — resumable uploads in chunks. A multi-gigabyte course folder
      no longer has to arrive in one request body that ASP.NET buffers whole: the
      client opens an upload, sends it in chunks (each written straight to the
      private media root, resumable after a dropped connection), and then
      registers it as an import. Every existing check still runs at registration.

   6. DriveSources / DriveSourceFiles — Google Drive folders connected to a
      university (or, for the Platform admin, the kids track). The folder is
      shared read-only with the platform's service account; there is no user
      token to store. Per folder: UpdateMode (AddDrafts | Overwrite), SyncMode
      (Manual | Automatic), DailyNotification, and the standing rights
      declaration that automatic sync requires. DriveSourceFiles remembers every
      file's revision, so "check for changes" fetches only new or modified files.
      A folder can be connected to one university at a time (filtered unique
      index on FolderId for active connections).

   Order and safety: each part is one transaction (XACT_ABORT ON); every step is
   guarded, so the script is safe to re-run. LearningContent schema only.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'LearningContent.ImportJobs') IS NULL
    THROW 51701, N'017: run 012 first.', 1;
GO

/* ============================================================================
   Part 1 — Drive sources (ImportJobs references them, so they come first)
   ========================================================================== */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.DriveSources', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.DriveSources
        (
            Id                     INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DriveSources PRIMARY KEY,
            UniversityId           INT              NULL,
            FacultyId              INT              NULL,
            StudyYearId            INT              NULL,
            DepartmentId           INT              NULL,
            TrackId                INT              NULL,
            FolderId               NVARCHAR(128)    NOT NULL,
            FolderName             NVARCHAR(300)    NOT NULL,
            OwnerEmail             NVARCHAR(256)    NOT NULL,
            ConnectedByUserId      UNIQUEIDENTIFIER NOT NULL,
            UpdateMode             NVARCHAR(12)     NOT NULL CONSTRAINT DF_DriveSources_UpdateMode DEFAULT (N'AddDrafts'),
            SyncMode               NVARCHAR(12)     NOT NULL CONSTRAINT DF_DriveSources_SyncMode DEFAULT (N'Manual'),
            DailyNotification      BIT              NOT NULL CONSTRAINT DF_DriveSources_DailyNotification DEFAULT (0),
            StandingRightsAt       DATETIME2(3)     NULL,
            StandingRightsByUserId UNIQUEIDENTIFIER NULL,
            Status                 NVARCHAR(12)     NOT NULL CONSTRAINT DF_DriveSources_Status DEFAULT (N'Active'),
            LastCheckedAt          DATETIME2(3)     NULL,
            LastSyncedAt           DATETIME2(3)     NULL,
            LastNotifiedAt         DATETIME2(3)     NULL,
            PendingChanges         INT              NOT NULL CONSTRAINT DF_DriveSources_PendingChanges DEFAULT (0),
            LastError              NVARCHAR(400)    NULL,
            CreatedAt              DATETIME2(3)     NOT NULL CONSTRAINT DF_DriveSources_CreatedAt DEFAULT (SYSUTCDATETIME()),
            UpdatedAt              DATETIME2(3)     NOT NULL CONSTRAINT DF_DriveSources_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            RowVersion             ROWVERSION       NOT NULL,
            CONSTRAINT CK_DriveSources_UpdateMode CHECK (UpdateMode IN (N'AddDrafts', N'Overwrite')),
            CONSTRAINT CK_DriveSources_SyncMode CHECK (SyncMode IN (N'Manual', N'Automatic')),
            CONSTRAINT CK_DriveSources_Status CHECK (Status IN (N'Active', N'Disconnected', N'Error')),
            -- Automatic sync imports with nobody at the screen: it needs the standing
            -- rights declaration made when it was switched on.
            CONSTRAINT CK_DriveSources_AutomaticNeedsRights CHECK (SyncMode = N'Manual' OR StandingRightsAt IS NOT NULL),
            CONSTRAINT CK_DriveSources_Target CHECK (UniversityId IS NOT NULL OR TrackId IS NOT NULL),
            CONSTRAINT CK_DriveSources_PendingChanges CHECK (PendingChanges >= 0)
        );

        CREATE INDEX IX_DriveSources_UniversityId ON LearningContent.DriveSources (UniversityId);
        CREATE INDEX IX_DriveSources_Status_SyncMode ON LearningContent.DriveSources (Status, SyncMode);

        -- One live connection per folder: a folder shared with the service account by
        -- one university cannot be connected by another.
        CREATE UNIQUE INDEX UQ_DriveSources_FolderId_Active
            ON LearningContent.DriveSources (FolderId) WHERE Status <> N'Disconnected';
    END

    IF OBJECT_ID(N'LearningContent.DriveSourceFiles', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.DriveSourceFiles
        (
            Id               INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DriveSourceFiles PRIMARY KEY,
            DriveSourceId    INT            NOT NULL,
            DriveFileId      NVARCHAR(128)  NOT NULL,
            RelativePath     NVARCHAR(500)  NOT NULL,
            MimeType         NVARCHAR(120)  NOT NULL,
            Revision         NVARCHAR(128)  NOT NULL,
            SizeBytes        BIGINT         NULL,
            LastImportJobId  INT            NULL,
            LastImportFileId INT            NULL,
            ImportedAt       DATETIME2(3)   NULL,
            SeenAt           DATETIME2(3)   NOT NULL CONSTRAINT DF_DriveSourceFiles_SeenAt DEFAULT (SYSUTCDATETIME()),
            RemovedAt        DATETIME2(3)   NULL,
            CONSTRAINT FK_DriveSourceFiles_DriveSources FOREIGN KEY (DriveSourceId)
                REFERENCES LearningContent.DriveSources (Id) ON DELETE CASCADE
        );

        CREATE UNIQUE INDEX UQ_DriveSourceFiles_Source_File
            ON LearningContent.DriveSourceFiles (DriveSourceId, DriveFileId);
    END

COMMIT TRANSACTION;
GO

/* ============================================================================
   Part 2 — ImportJobs
   ========================================================================== */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.ImportJobs', N'GenerateQuestions') IS NULL
        ALTER TABLE LearningContent.ImportJobs
            ADD GenerateQuestions BIT NOT NULL CONSTRAINT DF_ImportJobs_GenerateQuestions DEFAULT (0);

    IF COL_LENGTH(N'LearningContent.ImportJobs', N'DriveSourceId') IS NULL
        ALTER TABLE LearningContent.ImportJobs ADD DriveSourceId INT NULL;

    IF COL_LENGTH(N'LearningContent.ImportJobs', N'UpdateMode') IS NULL
        ALTER TABLE LearningContent.ImportJobs ADD UpdateMode NVARCHAR(12) NULL;

    IF COL_LENGTH(N'LearningContent.ImportJobs', N'AutoApprove') IS NULL
        ALTER TABLE LearningContent.ImportJobs
            ADD AutoApprove BIT NOT NULL CONSTRAINT DF_ImportJobs_AutoApprove DEFAULT (0);

    IF COL_LENGTH(N'LearningContent.ImportJobs', N'FetchTotalFiles') IS NULL
        ALTER TABLE LearningContent.ImportJobs
            ADD FetchTotalFiles INT NULL,
                FetchTotalBytes BIGINT NULL,
                FetchedFiles INT NOT NULL CONSTRAINT DF_ImportJobs_FetchedFiles DEFAULT (0),
                FetchedBytes BIGINT NOT NULL CONSTRAINT DF_ImportJobs_FetchedBytes DEFAULT (0);

    IF COL_LENGTH(N'LearningContent.ImportJobs', N'QuizCreationError') IS NULL
        ALTER TABLE LearningContent.ImportJobs
            ADD QuizCreationError NVARCHAR(400) NULL,
                QuizCreationFailedAt DATETIME2(3) NULL,
                QuizRetryCount INT NOT NULL CONSTRAINT DF_ImportJobs_QuizRetryCount DEFAULT (0);

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ImportJobs_Status' AND definition NOT LIKE N'%Fetching%')
        ALTER TABLE LearningContent.ImportJobs DROP CONSTRAINT CK_ImportJobs_Status;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ImportJobs_Status')
        ALTER TABLE LearningContent.ImportJobs ADD CONSTRAINT CK_ImportJobs_Status CHECK (Status IN
            (N'Fetching', N'Queued', N'Processing', N'ReadyForReview', N'Approved', N'Failed', N'Cancelled'));

    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ImportJobs_SourceKind' AND definition NOT LIKE N'%drive%')
        ALTER TABLE LearningContent.ImportJobs DROP CONSTRAINT CK_ImportJobs_SourceKind;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ImportJobs_SourceKind')
        ALTER TABLE LearningContent.ImportJobs
            ADD CONSTRAINT CK_ImportJobs_SourceKind CHECK (SourceKind IN (N'pdf', N'zip', N'folder', N'drive'));

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ImportJobs_UpdateMode')
        ALTER TABLE LearningContent.ImportJobs
            ADD CONSTRAINT CK_ImportJobs_UpdateMode CHECK (UpdateMode IS NULL OR UpdateMode IN (N'AddDrafts', N'Overwrite'));

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_ImportJobs_DriveSources')
        ALTER TABLE LearningContent.ImportJobs
            ADD CONSTRAINT FK_ImportJobs_DriveSources FOREIGN KEY (DriveSourceId)
                REFERENCES LearningContent.DriveSources (Id);

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ImportJobs_DriveSourceId')
        CREATE INDEX IX_ImportJobs_DriveSourceId ON LearningContent.ImportJobs (DriveSourceId);

COMMIT TRANSACTION;
GO

/* ============================================================================
   Part 3 — ImportFiles, ImportPages, ImportQuestions
   ========================================================================== */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.ImportFiles', N'DriveFileId') IS NULL
        ALTER TABLE LearningContent.ImportFiles
            ADD DriveFileId NVARCHAR(128) NULL,
                DriveRevision NVARCHAR(128) NULL,
                DriveMimeType NVARCHAR(120) NULL,
                ChangeKind NVARCHAR(10) NULL,
                PreviousImportFileId INT NULL;

    IF COL_LENGTH(N'LearningContent.ImportPages', N'TextSource') IS NULL
        ALTER TABLE LearningContent.ImportPages
            ADD TextSource NVARCHAR(10) NOT NULL CONSTRAINT DF_ImportPages_TextSource DEFAULT (N'Text'),
                OcrProvider NVARCHAR(20) NULL;

    IF COL_LENGTH(N'LearningContent.ImportQuestions', N'Origin') IS NULL
        ALTER TABLE LearningContent.ImportQuestions
            ADD Origin NVARCHAR(12) NOT NULL CONSTRAINT DF_ImportQuestions_Origin DEFAULT (N'Printed'),
                TargetLessonId INT NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ImportFiles_ChangeKind')
        ALTER TABLE LearningContent.ImportFiles
            ADD CONSTRAINT CK_ImportFiles_ChangeKind CHECK (ChangeKind IS NULL OR ChangeKind IN (N'New', N'Changed'));

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ImportPages_TextSource')
        ALTER TABLE LearningContent.ImportPages
            ADD CONSTRAINT CK_ImportPages_TextSource CHECK (TextSource IN (N'Text', N'Ocr', N'None'));

    -- Generated questions carry the model's answer: AnswerSource 'Ai', to be reviewed.
    IF EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_ImportQuestions_AnswerSource' AND definition NOT LIKE N'%Ai%')
        ALTER TABLE LearningContent.ImportQuestions DROP CONSTRAINT CK_ImportQuestions_AnswerSource;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ImportQuestions_AnswerSource')
        ALTER TABLE LearningContent.ImportQuestions
            ADD CONSTRAINT CK_ImportQuestions_AnswerSource CHECK (AnswerSource IN (N'Key', N'Admin', N'Ai', N'None'));

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ImportQuestions_Origin')
        ALTER TABLE LearningContent.ImportQuestions
            ADD CONSTRAINT CK_ImportQuestions_Origin CHECK (Origin IN (N'Printed', N'Generated'));

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ImportQuestions_TargetLessonId')
        CREATE INDEX IX_ImportQuestions_TargetLessonId
            ON LearningContent.ImportQuestions (TargetLessonId) WHERE TargetLessonId IS NOT NULL;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ImportFiles_DriveFileId')
        CREATE INDEX IX_ImportFiles_DriveFileId
            ON LearningContent.ImportFiles (DriveFileId) WHERE DriveFileId IS NOT NULL;

COMMIT TRANSACTION;
GO

/* ============================================================================
   Part 4 — resumable uploads
   ========================================================================== */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.ImportUploads', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.ImportUploads
        (
            Id              UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ImportUploads PRIMARY KEY,
            CreatedByUserId UNIQUEIDENTIFIER NOT NULL,
            FileName        NVARCHAR(300)    NOT NULL,
            TotalBytes      BIGINT           NOT NULL,
            ReceivedBytes   BIGINT           NOT NULL CONSTRAINT DF_ImportUploads_ReceivedBytes DEFAULT (0),
            Status          NVARCHAR(12)     NOT NULL CONSTRAINT DF_ImportUploads_Status DEFAULT (N'Open'),
            StoredPath      NVARCHAR(500)    NOT NULL,
            ImportJobId     INT              NULL,
            CreatedAt       DATETIME2(3)     NOT NULL CONSTRAINT DF_ImportUploads_CreatedAt DEFAULT (SYSUTCDATETIME()),
            UpdatedAt       DATETIME2(3)     NOT NULL CONSTRAINT DF_ImportUploads_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            ExpiresAt       DATETIME2(3)     NOT NULL,
            CONSTRAINT CK_ImportUploads_Status CHECK (Status IN (N'Open', N'Complete', N'Expired')),
            CONSTRAINT CK_ImportUploads_Bytes CHECK (TotalBytes > 0 AND ReceivedBytes >= 0 AND ReceivedBytes <= TotalBytes)
        );

        CREATE INDEX IX_ImportUploads_Owner_Status ON LearningContent.ImportUploads (CreatedByUserId, Status);
        CREATE INDEX IX_ImportUploads_Status_ExpiresAt ON LearningContent.ImportUploads (Status, ExpiresAt);
    END

COMMIT TRANSACTION;
GO
