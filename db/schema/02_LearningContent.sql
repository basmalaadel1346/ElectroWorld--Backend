/* ============================================================================
   02 — the LearningContent schema
   ----------------------------------------------------------------------------
   Creates the LearningContent schema from nothing: 23 tables with their keys,
   defaults, checks and foreign keys, their indexes, and the reference rows the
   application needs.

   Run 00_CreateDatabase.sql first, then 01 … 05 in order. Tables:
   ContentTypes, DriveSources, DriveSourceFiles, ImportUploads, Universities,
   Faculties, References, StudyYears, Departments, LearnerAcademicProfiles,
   Tracks, ImportJobs, ImportFiles, ImportChapters, ImportPages,
   ImportQuestions, LearnerEnrollments, Levels, ChapterCompletions, Lessons,
   LearningProgress, LessonContents, SubjectReferences.

   Plain CREATE statements only: every key, default, check and foreign key
   is declared inside its CREATE TABLE, tables are created in foreign-key
   order, and nothing is ALTERed.

   Generated from db/test/000_baseline_users_learningcontent.sql +
   db/migrations 000 … 018_known_limits.sql.
   Do not edit by hand: change the schema with a new migration, then
   regenerate (db/schema/README.md). An integration test compares a database
   built from these scripts with one built by the migrations.
   ============================================================================ */

USE [VoltDB];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
GO

-- Built for an EMPTY database. An existing VoltDB is upgraded with db/migrations instead.
IF EXISTS (SELECT 1 FROM sys.tables WHERE SCHEMA_NAME(schema_id) IN (N'LearningContent'))
BEGIN
    RAISERROR(N'VoltDB already has tables in LearningContent. These scripts build an empty database from scratch; upgrade an existing one with db/migrations. Nothing was changed.', 16, 1);
    SET NOEXEC ON;
END
GO

/* ==========================================================================
   LearningContent
   ========================================================================== */

IF SCHEMA_ID(N'LearningContent') IS NULL EXEC(N'CREATE SCHEMA [LearningContent]');
GO

CREATE TABLE [LearningContent].[ContentTypes] (
    [Id]   int IDENTITY(1,1) NOT NULL,
    [Name] nvarchar(50) NOT NULL,
    CONSTRAINT [PK_ContentTypes] PRIMARY KEY CLUSTERED ([Id])
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_ContentTypes_Name] ON [LearningContent].[ContentTypes] ([Name]);
GO

CREATE TABLE [LearningContent].[DriveSources] (
    [Id]                     int IDENTITY(1,1) NOT NULL,
    [UniversityId]           int NULL,
    [FacultyId]              int NULL,
    [StudyYearId]            int NULL,
    [DepartmentId]           int NULL,
    [TrackId]                int NULL,
    [FolderId]               nvarchar(128) NOT NULL,
    [FolderName]             nvarchar(300) NOT NULL,
    [OwnerEmail]             nvarchar(256) NOT NULL,
    [ConnectedByUserId]      uniqueidentifier NOT NULL,
    [UpdateMode]             nvarchar(12) NOT NULL CONSTRAINT [DF_DriveSources_UpdateMode] DEFAULT (N'AddDrafts'),
    [SyncMode]               nvarchar(12) NOT NULL CONSTRAINT [DF_DriveSources_SyncMode] DEFAULT (N'Manual'),
    [DailyNotification]      bit NOT NULL CONSTRAINT [DF_DriveSources_DailyNotification] DEFAULT ((0)),
    [StandingRightsAt]       datetime2(3) NULL,
    [StandingRightsByUserId] uniqueidentifier NULL,
    [Status]                 nvarchar(12) NOT NULL CONSTRAINT [DF_DriveSources_Status] DEFAULT (N'Active'),
    [LastCheckedAt]          datetime2(3) NULL,
    [LastSyncedAt]           datetime2(3) NULL,
    [LastNotifiedAt]         datetime2(3) NULL,
    [PendingChanges]         int NOT NULL CONSTRAINT [DF_DriveSources_PendingChanges] DEFAULT ((0)),
    [LastError]              nvarchar(400) NULL,
    [CreatedAt]              datetime2(3) NOT NULL CONSTRAINT [DF_DriveSources_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]              datetime2(3) NOT NULL CONSTRAINT [DF_DriveSources_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]             rowversion NOT NULL,
    CONSTRAINT [PK_DriveSources] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_DriveSources_AutomaticNeedsRights] CHECK ([SyncMode]=N'Manual' OR [StandingRightsAt] IS NOT NULL),
    CONSTRAINT [CK_DriveSources_PendingChanges] CHECK ([PendingChanges]>=(0)),
    CONSTRAINT [CK_DriveSources_Status] CHECK ([Status]=N'Error' OR [Status]=N'Disconnected' OR [Status]=N'Active'),
    CONSTRAINT [CK_DriveSources_SyncMode] CHECK ([SyncMode]=N'Automatic' OR [SyncMode]=N'Manual'),
    CONSTRAINT [CK_DriveSources_Target] CHECK ([UniversityId] IS NOT NULL OR [TrackId] IS NOT NULL),
    CONSTRAINT [CK_DriveSources_UpdateMode] CHECK ([UpdateMode]=N'Overwrite' OR [UpdateMode]=N'AddDrafts')
);
GO

CREATE NONCLUSTERED INDEX [IX_DriveSources_Status_SyncMode] ON [LearningContent].[DriveSources] ([Status], [SyncMode]);
CREATE NONCLUSTERED INDEX [IX_DriveSources_UniversityId] ON [LearningContent].[DriveSources] ([UniversityId]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_DriveSources_FolderId_Active] ON [LearningContent].[DriveSources] ([FolderId]) WHERE ([Status]<>N'Disconnected');
GO

CREATE TABLE [LearningContent].[DriveSourceFiles] (
    [Id]               int IDENTITY(1,1) NOT NULL,
    [DriveSourceId]    int NOT NULL,
    [DriveFileId]      nvarchar(128) NOT NULL,
    [RelativePath]     nvarchar(500) NOT NULL,
    [MimeType]         nvarchar(120) NOT NULL,
    [Revision]         nvarchar(128) NOT NULL,
    [SizeBytes]        bigint NULL,
    [LastImportJobId]  int NULL,
    [LastImportFileId] int NULL,
    [ImportedAt]       datetime2(3) NULL,
    [SeenAt]           datetime2(3) NOT NULL CONSTRAINT [DF_DriveSourceFiles_SeenAt] DEFAULT (sysutcdatetime()),
    [RemovedAt]        datetime2(3) NULL,
    CONSTRAINT [PK_DriveSourceFiles] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_DriveSourceFiles_DriveSources] FOREIGN KEY ([DriveSourceId]) REFERENCES [LearningContent].[DriveSources] ([Id]) ON DELETE CASCADE
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_DriveSourceFiles_Source_File] ON [LearningContent].[DriveSourceFiles] ([DriveSourceId], [DriveFileId]);
GO

CREATE TABLE [LearningContent].[ImportUploads] (
    [Id]              uniqueidentifier NOT NULL,
    [CreatedByUserId] uniqueidentifier NOT NULL,
    [FileName]        nvarchar(300) NOT NULL,
    [TotalBytes]      bigint NOT NULL,
    [ReceivedBytes]   bigint NOT NULL CONSTRAINT [DF_ImportUploads_ReceivedBytes] DEFAULT ((0)),
    [Status]          nvarchar(12) NOT NULL CONSTRAINT [DF_ImportUploads_Status] DEFAULT (N'Open'),
    [StoredPath]      nvarchar(500) NOT NULL,
    [ImportJobId]     int NULL,
    [CreatedAt]       datetime2(3) NOT NULL CONSTRAINT [DF_ImportUploads_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]       datetime2(3) NOT NULL CONSTRAINT [DF_ImportUploads_UpdatedAt] DEFAULT (sysutcdatetime()),
    [ExpiresAt]       datetime2(3) NOT NULL,
    CONSTRAINT [PK_ImportUploads] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_ImportUploads_Bytes] CHECK ([TotalBytes]>(0) AND [ReceivedBytes]>=(0) AND [ReceivedBytes]<=[TotalBytes]),
    CONSTRAINT [CK_ImportUploads_Status] CHECK ([Status]=N'Expired' OR [Status]=N'Complete' OR [Status]=N'Open')
);
GO

CREATE NONCLUSTERED INDEX [IX_ImportUploads_Owner_Status] ON [LearningContent].[ImportUploads] ([CreatedByUserId], [Status]);
CREATE NONCLUSTERED INDEX [IX_ImportUploads_Status_ExpiresAt] ON [LearningContent].[ImportUploads] ([Status], [ExpiresAt]);
GO

CREATE TABLE [LearningContent].[Universities] (
    [Id]         int IDENTITY(1,1) NOT NULL,
    [Code]       nvarchar(40) NOT NULL,
    [Name]       nvarchar(200) NOT NULL,
    [NameEn]     nvarchar(200) NULL,
    [Status]     nvarchar(12) NOT NULL CONSTRAINT [DF_Universities_Status] DEFAULT (N'Active'),
    [SortOrder]  int NOT NULL CONSTRAINT [DF_Universities_SortOrder] DEFAULT ((0)),
    [CreatedAt]  datetime2(3) NOT NULL CONSTRAINT [DF_Universities_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]  datetime2(3) NOT NULL CONSTRAINT [DF_Universities_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_Universities] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Universities_Code] UNIQUE NONCLUSTERED ([Code]),
    CONSTRAINT [CK_Universities_Status] CHECK ([Status]=N'Archived' OR [Status]=N'Suspended' OR [Status]=N'Active')
);
GO

CREATE TABLE [LearningContent].[Faculties] (
    [Id]           int IDENTITY(1,1) NOT NULL,
    [UniversityId] int NOT NULL,
    [Name]         nvarchar(200) NOT NULL,
    [NameEn]       nvarchar(200) NULL,
    [Status]       nvarchar(12) NOT NULL CONSTRAINT [DF_Faculties_Status] DEFAULT (N'Active'),
    [SortOrder]    int NOT NULL CONSTRAINT [DF_Faculties_SortOrder] DEFAULT ((0)),
    [CreatedAt]    datetime2(3) NOT NULL CONSTRAINT [DF_Faculties_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_Faculties] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Faculties_UniversityId_Name] UNIQUE NONCLUSTERED ([UniversityId], [Name]),
    CONSTRAINT [FK_Faculties_Universities] FOREIGN KEY ([UniversityId]) REFERENCES [LearningContent].[Universities] ([Id]),
    CONSTRAINT [CK_Faculties_Status] CHECK ([Status]=N'Archived' OR [Status]=N'Active')
);
GO

CREATE TABLE [LearningContent].[References] (
    [Id]                int IDENTITY(1,1) NOT NULL,
    [SourceType]        nvarchar(10) NOT NULL,
    [Title]             nvarchar(300) NOT NULL,
    [AcademicYear]      smallint NULL,
    [InstructorName]    nvarchar(150) NULL,
    [InstructorRole]    nvarchar(10) NULL,
    [Status]            nvarchar(12) NOT NULL CONSTRAINT [DF_References_Status] DEFAULT (N'Draft'),
    [OwnerUniversityId] int NULL,
    [CreatedByUserId]   uniqueidentifier NULL,
    [CreatedAt]         datetime2(3) NOT NULL CONSTRAINT [DF_References_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]         datetime2(3) NOT NULL CONSTRAINT [DF_References_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]        rowversion NOT NULL,
    CONSTRAINT [PK_References] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_References_Universities] FOREIGN KEY ([OwnerUniversityId]) REFERENCES [LearningContent].[Universities] ([Id]),
    CONSTRAINT [CK_References_AcademicYear] CHECK ([AcademicYear] IS NULL OR [AcademicYear]>=(2000) AND [AcademicYear]<=(2100)),
    CONSTRAINT [CK_References_InstructorRole] CHECK ([InstructorRole] IS NULL OR ([InstructorRole]=N'TA' OR [InstructorRole]=N'Doctor')),
    CONSTRAINT [CK_References_SourceType] CHECK ([SourceType]=N'section' OR [SourceType]=N'slides' OR [SourceType]=N'book'),
    CONSTRAINT [CK_References_Status] CHECK ([Status]=N'Archived' OR [Status]=N'Published' OR [Status]=N'Draft')
);
GO

CREATE TABLE [LearningContent].[StudyYears] (
    [Id]             int IDENTITY(1,1) NOT NULL,
    [FacultyId]      int NOT NULL,
    [Kind]           nvarchar(12) NOT NULL,
    [Name]           nvarchar(100) NULL,
    [HasDepartments] bit NOT NULL CONSTRAINT [DF_StudyYears_HasDepartments] DEFAULT ((0)),
    [Status]         nvarchar(12) NOT NULL CONSTRAINT [DF_StudyYears_Status] DEFAULT (N'Active'),
    [SortOrder]      int NOT NULL CONSTRAINT [DF_StudyYears_SortOrder] DEFAULT ((0)),
    [CreatedAt]      datetime2(3) NOT NULL CONSTRAINT [DF_StudyYears_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_StudyYears] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_StudyYears_FacultyId_Kind] UNIQUE NONCLUSTERED ([FacultyId], [Kind]),
    CONSTRAINT [FK_StudyYears_Faculties] FOREIGN KEY ([FacultyId]) REFERENCES [LearningContent].[Faculties] ([Id]),
    CONSTRAINT [CK_StudyYears_Kind] CHECK ([Kind]=N'Seventh' OR [Kind]=N'Sixth' OR [Kind]=N'Fifth' OR [Kind]=N'Fourth' OR [Kind]=N'Third' OR [Kind]=N'Second' OR [Kind]=N'First' OR [Kind]=N'Preparatory'),
    CONSTRAINT [CK_StudyYears_Status] CHECK ([Status]=N'Archived' OR [Status]=N'Active')
);
GO

CREATE TABLE [LearningContent].[Departments] (
    [Id]          int IDENTITY(1,1) NOT NULL,
    [StudyYearId] int NOT NULL,
    [Name]        nvarchar(200) NOT NULL,
    [NameEn]      nvarchar(200) NULL,
    [Status]      nvarchar(12) NOT NULL CONSTRAINT [DF_Departments_Status] DEFAULT (N'Active'),
    [SortOrder]   int NOT NULL CONSTRAINT [DF_Departments_SortOrder] DEFAULT ((0)),
    [CreatedAt]   datetime2(3) NOT NULL CONSTRAINT [DF_Departments_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_Departments] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Departments_StudyYearId_Name] UNIQUE NONCLUSTERED ([StudyYearId], [Name]),
    CONSTRAINT [FK_Departments_StudyYears] FOREIGN KEY ([StudyYearId]) REFERENCES [LearningContent].[StudyYears] ([Id]),
    CONSTRAINT [CK_Departments_Status] CHECK ([Status]=N'Archived' OR [Status]=N'Active')
);
GO

CREATE TABLE [LearningContent].[LearnerAcademicProfiles] (
    [UserId]       uniqueidentifier NOT NULL,
    [UniversityId] int NOT NULL,
    [FacultyId]    int NOT NULL,
    [StudyYearId]  int NOT NULL,
    [DepartmentId] int NULL,
    [UpdatedAt]    datetime2(3) NOT NULL CONSTRAINT [DF_LearnerAcademicProfiles_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]   rowversion NOT NULL,
    CONSTRAINT [PK_LearnerAcademicProfiles] PRIMARY KEY CLUSTERED ([UserId]),
    CONSTRAINT [FK_LearnerAcademicProfiles_Departments] FOREIGN KEY ([DepartmentId]) REFERENCES [LearningContent].[Departments] ([Id]),
    CONSTRAINT [FK_LearnerAcademicProfiles_Faculties] FOREIGN KEY ([FacultyId]) REFERENCES [LearningContent].[Faculties] ([Id]),
    CONSTRAINT [FK_LearnerAcademicProfiles_StudyYears] FOREIGN KEY ([StudyYearId]) REFERENCES [LearningContent].[StudyYears] ([Id]),
    CONSTRAINT [FK_LearnerAcademicProfiles_Universities] FOREIGN KEY ([UniversityId]) REFERENCES [LearningContent].[Universities] ([Id])
);
GO

CREATE TABLE [LearningContent].[Tracks] (
    [Id]                     int IDENTITY(1,1) NOT NULL,
    [Code]                   nvarchar(40) NOT NULL,
    [LearnerType]            nvarchar(20) NOT NULL,
    [Title]                  nvarchar(200) NOT NULL,
    [Description]            nvarchar(1000) NULL,
    [SortOrder]              int NOT NULL CONSTRAINT [DF_Tracks_SortOrder] DEFAULT ((0)),
    [IsActive]               bit NOT NULL CONSTRAINT [DF_Tracks_IsActive] DEFAULT ((1)),
    [CreatedAt]              datetime2(3) NOT NULL CONSTRAINT [DF_Tracks_CreatedAt] DEFAULT (sysutcdatetime()),
    [UsesChapters]           bit NOT NULL CONSTRAINT [DF_Tracks_UsesChapters] DEFAULT ((0)),
    [AllowsSelfDeclaredSkip] bit NOT NULL CONSTRAINT [DF_Tracks_AllowsSelfDeclaredSkip] DEFAULT ((0)),
    [UniversityId]           int NULL,
    [StudyYearId]            int NULL,
    [DepartmentId]           int NULL,
    [Status]                 nvarchar(12) NOT NULL CONSTRAINT [DF_Tracks_Status] DEFAULT (N'Published'),
    CONSTRAINT [PK_Tracks] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Tracks_Code] UNIQUE NONCLUSTERED ([Code]),
    CONSTRAINT [FK_Tracks_Departments] FOREIGN KEY ([DepartmentId]) REFERENCES [LearningContent].[Departments] ([Id]),
    CONSTRAINT [FK_Tracks_StudyYears] FOREIGN KEY ([StudyYearId]) REFERENCES [LearningContent].[StudyYears] ([Id]),
    CONSTRAINT [FK_Tracks_Universities] FOREIGN KEY ([UniversityId]) REFERENCES [LearningContent].[Universities] ([Id]),
    CONSTRAINT [CK_Tracks_LearnerType] CHECK ([LearnerType]='UniversityStudent' OR [LearnerType]='Child'),
    CONSTRAINT [CK_Tracks_Placement] CHECK ([UniversityId] IS NULL AND [StudyYearId] IS NULL AND [DepartmentId] IS NULL OR [UniversityId] IS NOT NULL AND [StudyYearId] IS NOT NULL),
    CONSTRAINT [CK_Tracks_Status] CHECK ([Status]=N'Archived' OR [Status]=N'Published' OR [Status]=N'Draft')
);
GO

CREATE NONCLUSTERED INDEX [IX_Tracks_LearnerType_SortOrder] ON [LearningContent].[Tracks] ([LearnerType], [SortOrder]);
CREATE NONCLUSTERED INDEX [IX_Tracks_UniversityId] ON [LearningContent].[Tracks] ([UniversityId]) WHERE ([UniversityId] IS NOT NULL);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Tracks_Subject] ON [LearningContent].[Tracks] ([StudyYearId], [DepartmentId], [Title]) WHERE ([StudyYearId] IS NOT NULL);
GO

CREATE TABLE [LearningContent].[ImportJobs] (
    [Id]                   int IDENTITY(1,1) NOT NULL,
    [Status]               nvarchar(20) NOT NULL,
    [SourceKind]           nvarchar(10) NOT NULL,
    [OriginalName]         nvarchar(300) NOT NULL,
    [UniversityId]         int NULL,
    [FacultyId]            int NULL,
    [StudyYearId]          int NULL,
    [DepartmentId]         int NULL,
    [TrackId]              int NULL,
    [ChapterCount]         int NULL,
    [LessonPages]          int NOT NULL CONSTRAINT [DF_ImportJobs_LessonPages] DEFAULT ((4)),
    [ExtractImages]        bit NOT NULL CONSTRAINT [DF_ImportJobs_ExtractImages] DEFAULT ((1)),
    [TotalBytes]           bigint NOT NULL,
    [FileCount]            int NOT NULL,
    [RightsAcknowledgedAt] datetime2(3) NOT NULL,
    [CreatedByUserId]      uniqueidentifier NOT NULL,
    [ApprovedByUserId]     uniqueidentifier NULL,
    [Error]                nvarchar(1000) NULL,
    [CreatedAt]            datetime2(3) NOT NULL CONSTRAINT [DF_ImportJobs_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]            datetime2(3) NOT NULL CONSTRAINT [DF_ImportJobs_UpdatedAt] DEFAULT (sysutcdatetime()),
    [ProcessingStartedAt]  datetime2(3) NULL,
    [CompletedAt]          datetime2(3) NULL,
    [ApprovedAt]           datetime2(3) NULL,
    [RowVersion]           rowversion NOT NULL,
    [GenerateQuestions]    bit NOT NULL CONSTRAINT [DF_ImportJobs_GenerateQuestions] DEFAULT ((0)),
    [DriveSourceId]        int NULL,
    [UpdateMode]           nvarchar(12) NULL,
    [AutoApprove]          bit NOT NULL CONSTRAINT [DF_ImportJobs_AutoApprove] DEFAULT ((0)),
    [FetchTotalFiles]      int NULL,
    [FetchTotalBytes]      bigint NULL,
    [FetchedFiles]         int NOT NULL CONSTRAINT [DF_ImportJobs_FetchedFiles] DEFAULT ((0)),
    [FetchedBytes]         bigint NOT NULL CONSTRAINT [DF_ImportJobs_FetchedBytes] DEFAULT ((0)),
    [QuizCreationError]    nvarchar(400) NULL,
    [QuizCreationFailedAt] datetime2(3) NULL,
    [QuizRetryCount]       int NOT NULL CONSTRAINT [DF_ImportJobs_QuizRetryCount] DEFAULT ((0)),
    CONSTRAINT [PK_ImportJobs] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_ImportJobs_DriveSources] FOREIGN KEY ([DriveSourceId]) REFERENCES [LearningContent].[DriveSources] ([Id]),
    CONSTRAINT [FK_ImportJobs_Tracks] FOREIGN KEY ([TrackId]) REFERENCES [LearningContent].[Tracks] ([Id]),
    CONSTRAINT [FK_ImportJobs_Universities] FOREIGN KEY ([UniversityId]) REFERENCES [LearningContent].[Universities] ([Id]),
    CONSTRAINT [CK_ImportJobs_ChapterCount] CHECK ([ChapterCount] IS NULL OR [ChapterCount]>=(1) AND [ChapterCount]<=(200)),
    CONSTRAINT [CK_ImportJobs_LessonPages] CHECK ([LessonPages]>=(1) AND [LessonPages]<=(50)),
    CONSTRAINT [CK_ImportJobs_SourceKind] CHECK ([SourceKind]=N'drive' OR [SourceKind]=N'folder' OR [SourceKind]=N'zip' OR [SourceKind]=N'pdf'),
    CONSTRAINT [CK_ImportJobs_Status] CHECK ([Status]=N'Cancelled' OR [Status]=N'Failed' OR [Status]=N'Approved' OR [Status]=N'ReadyForReview' OR [Status]=N'Processing' OR [Status]=N'Queued' OR [Status]=N'Fetching'),
    CONSTRAINT [CK_ImportJobs_UpdateMode] CHECK ([UpdateMode] IS NULL OR ([UpdateMode]=N'Overwrite' OR [UpdateMode]=N'AddDrafts'))
);
GO

CREATE NONCLUSTERED INDEX [IX_ImportJobs_DriveSourceId] ON [LearningContent].[ImportJobs] ([DriveSourceId]);
CREATE NONCLUSTERED INDEX [IX_ImportJobs_Status_CreatedAt] ON [LearningContent].[ImportJobs] ([Status], [CreatedAt]);
CREATE NONCLUSTERED INDEX [IX_ImportJobs_UniversityId] ON [LearningContent].[ImportJobs] ([UniversityId]);
GO

CREATE TABLE [LearningContent].[ImportFiles] (
    [Id]                   int IDENTITY(1,1) NOT NULL,
    [ImportJobId]          int NOT NULL,
    [RelativePath]         nvarchar(500) NOT NULL,
    [StoredPath]           nvarchar(500) NULL,
    [SizeBytes]            bigint NOT NULL,
    [Sha256]               char(64) NULL,
    [MediaType]            nvarchar(50) NULL,
    [PageCount]            int NULL,
    [ScannedPageCount]     int NULL,
    [SubjectTitle]         nvarchar(200) NULL,
    [SourceType]           nvarchar(10) NULL,
    [ReferenceTitle]       nvarchar(300) NULL,
    [AcademicYear]         smallint NULL,
    [InstructorName]       nvarchar(150) NULL,
    [InstructorRole]       nvarchar(10) NULL,
    [MatchedTrackId]       int NULL,
    [MatchedReferenceId]   int NULL,
    [ChapterSplitMethod]   nvarchar(20) NULL,
    [Status]               nvarchar(12) NOT NULL,
    [Error]                nvarchar(500) NULL,
    [DriveFileId]          nvarchar(128) NULL,
    [DriveRevision]        nvarchar(128) NULL,
    [DriveMimeType]        nvarchar(120) NULL,
    [ChangeKind]           nvarchar(10) NULL,
    [PreviousImportFileId] int NULL,
    CONSTRAINT [PK_ImportFiles] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_ImportFiles_ImportJobs] FOREIGN KEY ([ImportJobId]) REFERENCES [LearningContent].[ImportJobs] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_ImportFiles_ChangeKind] CHECK ([ChangeKind] IS NULL OR ([ChangeKind]=N'Changed' OR [ChangeKind]=N'New')),
    CONSTRAINT [CK_ImportFiles_SourceType] CHECK ([SourceType] IS NULL OR ([SourceType]=N'section' OR [SourceType]=N'slides' OR [SourceType]=N'book')),
    CONSTRAINT [CK_ImportFiles_Status] CHECK ([Status]=N'Failed' OR [Status]=N'Skipped' OR [Status]=N'Extracted' OR [Status]=N'Pending')
);
GO

CREATE NONCLUSTERED INDEX [IX_ImportFiles_DriveFileId] ON [LearningContent].[ImportFiles] ([DriveFileId]) WHERE ([DriveFileId] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_ImportFiles_ImportJobId] ON [LearningContent].[ImportFiles] ([ImportJobId]);
GO

CREATE TABLE [LearningContent].[ImportChapters] (
    [Id]             int IDENTITY(1,1) NOT NULL,
    [ImportFileId]   int NOT NULL,
    [Title]          nvarchar(200) NOT NULL,
    [StartPage]      int NOT NULL,
    [EndPage]        int NOT NULL,
    [SortOrder]      int NOT NULL,
    [MatchedLevelId] int NULL,
    [LevelId]        int NULL,
    CONSTRAINT [PK_ImportChapters] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_ImportChapters_ImportFiles] FOREIGN KEY ([ImportFileId]) REFERENCES [LearningContent].[ImportFiles] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_ImportChapters_Pages] CHECK ([StartPage]>=(1) AND [EndPage]>=[StartPage])
);
GO

CREATE NONCLUSTERED INDEX [IX_ImportChapters_ImportFileId] ON [LearningContent].[ImportChapters] ([ImportFileId], [SortOrder]);
GO

CREATE TABLE [LearningContent].[ImportPages] (
    [Id]           bigint IDENTITY(1,1) NOT NULL,
    [ImportFileId] int NOT NULL,
    [PageNumber]   int NOT NULL,
    [Text]         nvarchar(max) NOT NULL,
    [CharCount]    int NOT NULL,
    [IsScanned]    bit NOT NULL,
    [TextSource]   nvarchar(10) NOT NULL CONSTRAINT [DF_ImportPages_TextSource] DEFAULT (N'Text'),
    [OcrProvider]  nvarchar(20) NULL,
    CONSTRAINT [PK_ImportPages] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_ImportPages_File_Page] UNIQUE NONCLUSTERED ([ImportFileId], [PageNumber]),
    CONSTRAINT [FK_ImportPages_ImportFiles] FOREIGN KEY ([ImportFileId]) REFERENCES [LearningContent].[ImportFiles] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_ImportPages_TextSource] CHECK ([TextSource]=N'None' OR [TextSource]=N'Ocr' OR [TextSource]=N'Text')
);
GO

CREATE TABLE [LearningContent].[ImportQuestions] (
    [Id]                int IDENTITY(1,1) NOT NULL,
    [ImportFileId]      int NOT NULL,
    [PageNumber]        int NOT NULL,
    [Number]            nvarchar(10) NULL,
    [Kind]              nvarchar(20) NOT NULL,
    [Text]              nvarchar(2000) NOT NULL,
    [OptionsJson]       nvarchar(max) NOT NULL,
    [CorrectIndex]      int NULL,
    [AnswerSource]      nvarchar(10) NOT NULL,
    [Status]            nvarchar(12) NOT NULL,
    [CreatedQuestionId] int NULL,
    [Origin]            nvarchar(12) NOT NULL CONSTRAINT [DF_ImportQuestions_Origin] DEFAULT (N'Printed'),
    [TargetLessonId]    int NULL,
    CONSTRAINT [PK_ImportQuestions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_ImportQuestions_ImportFiles] FOREIGN KEY ([ImportFileId]) REFERENCES [LearningContent].[ImportFiles] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_ImportQuestions_AnswerSource] CHECK ([AnswerSource]=N'None' OR [AnswerSource]=N'Ai' OR [AnswerSource]=N'Admin' OR [AnswerSource]=N'Key'),
    CONSTRAINT [CK_ImportQuestions_Kind] CHECK ([Kind]=N'TrueFalse' OR [Kind]=N'MultipleChoice'),
    CONSTRAINT [CK_ImportQuestions_Origin] CHECK ([Origin]=N'Generated' OR [Origin]=N'Printed'),
    CONSTRAINT [CK_ImportQuestions_Status] CHECK ([Status]=N'Discarded' OR [Status]=N'Draft')
);
GO

CREATE NONCLUSTERED INDEX [IX_ImportQuestions_ImportFileId] ON [LearningContent].[ImportQuestions] ([ImportFileId], [PageNumber]);
CREATE NONCLUSTERED INDEX [IX_ImportQuestions_TargetLessonId] ON [LearningContent].[ImportQuestions] ([TargetLessonId]) WHERE ([TargetLessonId] IS NOT NULL);
GO

CREATE TABLE [LearningContent].[LearnerEnrollments] (
    [Id]          int IDENTITY(1,1) NOT NULL,
    [UserId]      uniqueidentifier NOT NULL,
    [LearnerType] nvarchar(20) NOT NULL,
    [TrackId]     int NOT NULL,
    [IsCurrent]   bit NOT NULL CONSTRAINT [DF_LearnerEnrollments_IsCurrent] DEFAULT ((1)),
    [EnrolledAt]  datetime2(3) NOT NULL CONSTRAINT [DF_LearnerEnrollments_EnrolledAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]   datetime2(3) NOT NULL CONSTRAINT [DF_LearnerEnrollments_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]  rowversion NOT NULL,
    [ReferenceId] int NULL,
    CONSTRAINT [PK_LearnerEnrollments] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_LearnerEnrollments_UserId_TrackId] UNIQUE NONCLUSTERED ([UserId], [TrackId]),
    CONSTRAINT [FK_LearnerEnrollments_References] FOREIGN KEY ([ReferenceId]) REFERENCES [LearningContent].[References] ([Id]),
    CONSTRAINT [FK_LearnerEnrollments_Tracks] FOREIGN KEY ([TrackId]) REFERENCES [LearningContent].[Tracks] ([Id]),
    CONSTRAINT [CK_LearnerEnrollments_LearnerType] CHECK ([LearnerType]='UniversityStudent' OR [LearnerType]='Child')
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_LearnerEnrollments_OneCurrentPerUser] ON [LearningContent].[LearnerEnrollments] ([UserId]) WHERE ([IsCurrent]=(1));
GO

CREATE TABLE [LearningContent].[Levels] (
    [Id]          int IDENTITY(1,1) NOT NULL,
    [Title]       nvarchar(200) NOT NULL,
    [Description] nvarchar(1000) NULL,
    [Order]       int NOT NULL,
    [TrackId]     int NULL,
    [IsArchived]  bit NOT NULL CONSTRAINT [DF_Levels_IsArchived] DEFAULT ((0)),
    [ArchivedAt]  datetime2(3) NULL,
    CONSTRAINT [PK_Levels] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_Levels_Tracks] FOREIGN KEY ([TrackId]) REFERENCES [LearningContent].[Tracks] ([Id])
);
GO

CREATE NONCLUSTERED INDEX [IX_Levels_TrackId] ON [LearningContent].[Levels] ([TrackId]);
GO

CREATE TABLE [LearningContent].[ChapterCompletions] (
    [Id]             int IDENTITY(1,1) NOT NULL,
    [UserId]         uniqueidentifier NOT NULL,
    [LevelId]        int NOT NULL,
    [CompletedVia]   nvarchar(20) NOT NULL,
    [IsSelfDeclared] bit NOT NULL CONSTRAINT [DF_ChapterCompletions_IsSelfDeclared] DEFAULT ((0)),
    [CompletedAt]    datetime2(7) NOT NULL CONSTRAINT [DF_ChapterCompletions_CompletedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]     rowversion NOT NULL,
    [ReferenceId]    int NULL,
    CONSTRAINT [PK_ChapterCompletions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_ChapterCompletions_Levels] FOREIGN KEY ([LevelId]) REFERENCES [LearningContent].[Levels] ([Id]),
    CONSTRAINT [FK_ChapterCompletions_References] FOREIGN KEY ([ReferenceId]) REFERENCES [LearningContent].[References] ([Id]),
    CONSTRAINT [CK_ChapterCompletions_CompletedVia] CHECK ([CompletedVia]=N'self' OR [CompletedVia]=N'placement' OR [CompletedVia]=N'quiz' OR [CompletedVia]=N'reference' OR [CompletedVia]=N'slides' OR [CompletedVia]=N'lecture' OR [CompletedVia]=N'section' OR [CompletedVia]=N'book'),
    CONSTRAINT [CK_ChapterCompletions_ReferenceMatchesVia] CHECK ([CompletedVia]=N'reference' AND [ReferenceId] IS NOT NULL OR [CompletedVia]<>N'reference' AND [ReferenceId] IS NULL),
    CONSTRAINT [CK_ChapterCompletions_SelfDeclaredMatchesSource] CHECK ([CompletedVia]=N'self' AND [IsSelfDeclared]=(1) OR [CompletedVia]<>N'self' AND [IsSelfDeclared]=(0))
);
GO

CREATE NONCLUSTERED INDEX [IX_ChapterCompletions_UserId] ON [LearningContent].[ChapterCompletions] ([UserId]) INCLUDE ([LevelId], [CompletedVia], [IsSelfDeclared]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_ChapterCompletions_UserId_LevelId] ON [LearningContent].[ChapterCompletions] ([UserId], [LevelId]);
GO

CREATE TABLE [LearningContent].[Lessons] (
    [Id]              int IDENTITY(1,1) NOT NULL,
    [LevelId]         int NOT NULL,
    [Title]           nvarchar(200) NOT NULL,
    [Description]     nvarchar(1000) NULL,
    [SortOrder]       int NOT NULL,
    [IsPublished]     bit NOT NULL,
    [LessonType]      nvarchar(30) NOT NULL CONSTRAINT [DF_Lessons_LessonType] DEFAULT (N'lesson'),
    [CreatedAt]       datetime2(7) NOT NULL CONSTRAINT [DF_Lessons_CreatedAt] DEFAULT (getutcdate()),
    [ChapterSource]   nvarchar(20) NULL,
    [ReferenceId]     int NULL,
    [Status]          nvarchar(10) NOT NULL CONSTRAINT [DF_Lessons_Status] DEFAULT (N'Draft'),
    [PublishedAt]     datetime2(3) NULL,
    [SourceFileId]    int NULL,
    [SourceStartPage] int NULL,
    [SourceEndPage]   int NULL,
    CONSTRAINT [PK_Lessons] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_Lessons_ImportFiles] FOREIGN KEY ([SourceFileId]) REFERENCES [LearningContent].[ImportFiles] ([Id]),
    CONSTRAINT [FK_Lessons_Levels] FOREIGN KEY ([LevelId]) REFERENCES [LearningContent].[Levels] ([Id]),
    CONSTRAINT [FK_Lessons_References] FOREIGN KEY ([ReferenceId]) REFERENCES [LearningContent].[References] ([Id]),
    CONSTRAINT [CK_Lessons_ChapterSource] CHECK ([ChapterSource] IS NULL OR ([ChapterSource]=N'slides' OR [ChapterSource]=N'lecture' OR [ChapterSource]=N'section' OR [ChapterSource]=N'book')),
    CONSTRAINT [CK_Lessons_Status] CHECK ([Status]=N'Hidden' OR [Status]=N'Published' OR [Status]=N'Draft'),
    CONSTRAINT [CK_Lessons_StatusMatchesIsPublished] CHECK ([Status]=N'Published' AND [IsPublished]=(1) OR [Status]<>N'Published' AND [IsPublished]=(0))
);
GO

CREATE NONCLUSTERED INDEX [IX_Lessons_LevelId_ChapterSource_SortOrder] ON [LearningContent].[Lessons] ([LevelId], [ChapterSource], [SortOrder]);
CREATE NONCLUSTERED INDEX [IX_Lessons_LevelId_ReferenceId_SortOrder] ON [LearningContent].[Lessons] ([LevelId], [ReferenceId], [SortOrder]);
GO

CREATE TABLE [LearningContent].[LearningProgress] (
    [Id]        int IDENTITY(1,1) NOT NULL,
    [UserId]    uniqueidentifier NOT NULL,
    [LessonId]  int NOT NULL,
    [UpdatedAt] datetime2(7) NOT NULL CONSTRAINT [DF_LearningProgress_UpdatedAt] DEFAULT (getutcdate()),
    CONSTRAINT [PK_LearningProgress] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_LearningProgress_Lesson] FOREIGN KEY ([LessonId]) REFERENCES [LearningContent].[Lessons] ([Id])
);
GO

CREATE NONCLUSTERED INDEX [IX_LearningProgress_LessonId] ON [LearningContent].[LearningProgress] ([LessonId]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_LearningProgress_UserId_LessonId] ON [LearningContent].[LearningProgress] ([UserId], [LessonId]);
GO

CREATE TABLE [LearningContent].[LessonContents] (
    [Id]            int IDENTITY(1,1) NOT NULL,
    [LessonId]      int NOT NULL,
    [ContentTypeId] int NOT NULL,
    [Content]       nvarchar(max) NULL,
    [MediaUrl]      nvarchar(500) NULL,
    [SortOrder]     int NOT NULL,
    [SourceFileId]  int NULL,
    [SourcePage]    int NULL,
    CONSTRAINT [PK_ContentItems] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_LessonContents_ContentTypes] FOREIGN KEY ([ContentTypeId]) REFERENCES [LearningContent].[ContentTypes] ([Id]),
    CONSTRAINT [FK_LessonContents_ImportFiles] FOREIGN KEY ([SourceFileId]) REFERENCES [LearningContent].[ImportFiles] ([Id]),
    CONSTRAINT [FK_LessonContents_Lessons] FOREIGN KEY ([LessonId]) REFERENCES [LearningContent].[Lessons] ([Id])
);
GO

CREATE NONCLUSTERED INDEX [IX_LessonContents_ContentTypeId] ON [LearningContent].[LessonContents] ([ContentTypeId]);
CREATE NONCLUSTERED INDEX [IX_LessonContents_LessonId] ON [LearningContent].[LessonContents] ([LessonId]);
CREATE NONCLUSTERED INDEX [IX_LessonContents_MediaUrl] ON [LearningContent].[LessonContents] ([MediaUrl]) INCLUDE ([LessonId]) WHERE ([MediaUrl] IS NOT NULL);
GO

CREATE TABLE [LearningContent].[SubjectReferences] (
    [TrackId]     int NOT NULL,
    [ReferenceId] int NOT NULL,
    [SortOrder]   int NOT NULL CONSTRAINT [DF_SubjectReferences_SortOrder] DEFAULT ((0)),
    [LinkedAt]    datetime2(3) NOT NULL CONSTRAINT [DF_SubjectReferences_LinkedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_SubjectReferences] PRIMARY KEY CLUSTERED ([TrackId], [ReferenceId]),
    CONSTRAINT [FK_SubjectReferences_References] FOREIGN KEY ([ReferenceId]) REFERENCES [LearningContent].[References] ([Id]),
    CONSTRAINT [FK_SubjectReferences_Tracks] FOREIGN KEY ([TrackId]) REFERENCES [LearningContent].[Tracks] ([Id])
);
GO

CREATE NONCLUSTERED INDEX [IX_SubjectReferences_ReferenceId] ON [LearningContent].[SubjectReferences] ([ReferenceId]);
GO

-- Reference rows for LearningContent.
SET IDENTITY_INSERT [LearningContent].[Tracks] ON;
INSERT INTO [LearningContent].[Tracks] ([Id], [Code], [LearnerType], [Title], [Description], [SortOrder], [IsActive], [UsesChapters], [AllowsSelfDeclaredSkip], [UniversityId], [StudyYearId], [DepartmentId], [Status])
VALUES
    (1, N'kids', N'Child', N'عالم الكهرباء', N'رحلة ملعّبة في عالم الكهرباء، مستوى ورا مستوى.', 1, 1, 0, 0, NULL, NULL, NULL, N'Published'),
    (2, N'electronics-1', N'UniversityStudent', N'إلكترونيات 1', NULL, 1, 1, 1, 1, NULL, NULL, NULL, N'Published'),
    (3, N'electronics-2', N'UniversityStudent', N'إلكترونيات 2', NULL, 2, 1, 1, 1, NULL, NULL, NULL, N'Published'),
    (4, N'circuits-1', N'UniversityStudent', N'دوائر كهربية 1', NULL, 3, 1, 1, 1, NULL, NULL, NULL, N'Published'),
    (5, N'circuits-2', N'UniversityStudent', N'دوائر كهربية 2', NULL, 4, 1, 1, 1, NULL, NULL, NULL, N'Published'),
    (6, N'control-1', N'UniversityStudent', N'تحكم 1', NULL, 5, 1, 1, 1, NULL, NULL, NULL, N'Published'),
    (7, N'control-2', N'UniversityStudent', N'تحكم 2', NULL, 6, 1, 1, 1, NULL, NULL, NULL, N'Published'),
    (8, N'logic-1', N'UniversityStudent', N'دوائر منطقية 1', NULL, 7, 1, 1, 1, NULL, NULL, NULL, N'Published'),
    (9, N'logic-2', N'UniversityStudent', N'دوائر منطقية 2', NULL, 8, 1, 1, 1, NULL, NULL, NULL, N'Published');
SET IDENTITY_INSERT [LearningContent].[Tracks] OFF;
GO

INSERT INTO [LearningContent].[ContentTypes] ([Name])
VALUES
    (N'Text'),
    (N'Image'),
    (N'TextAndImage');
GO

SET NOEXEC OFF;
GO
