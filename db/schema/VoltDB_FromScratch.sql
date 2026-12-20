/* ============================================================================
   VoltDB — the whole database from scratch
   ----------------------------------------------------------------------------
   Creates the VoltDB database and all 5 schemas (Users, LearningContent,
   Assessment, Gamification, Tutoring): 65 tables, their indexes and the
   reference rows.

   Paste it into SSMS (or run: sqlcmd -S <server> -E -i VoltDB_FromScratch.sql)
   against a server without a VoltDB, or with an empty one.

   Plain CREATE statements only: every key, default, check and foreign key
   is declared inside its CREATE TABLE, tables are created in foreign-key
   order, and nothing is ALTERed.

   Generated from db/test/000_baseline_users_learningcontent.sql +
   db/migrations 000 … 020_quiz_attempt_xp_multiplier.sql.
   Do not edit by hand: change the schema with a new migration, then
   regenerate (db/schema/README.md). An integration test compares a database
   built from these scripts with one built by the migrations.
   ============================================================================ */
USE [master];
GO

IF DB_ID(N'VoltDB') IS NULL
    CREATE DATABASE [VoltDB] COLLATE SQL_Latin1_General_CP1_CI_AS;
GO

USE [VoltDB];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
GO

IF EXISTS (SELECT 1 FROM sys.tables WHERE SCHEMA_NAME(schema_id) IN (N'Users', N'LearningContent', N'Assessment', N'Gamification', N'Tutoring'))
BEGIN
    RAISERROR(N'VoltDB already has tables in Users, LearningContent, Assessment, Gamification, Tutoring. These scripts build an empty database from scratch; upgrade an existing one with db/migrations. Nothing was changed.', 16, 1);
    SET NOEXEC ON;
END
GO

/* ==========================================================================
   Users
   ========================================================================== */

IF SCHEMA_ID(N'Users') IS NULL EXEC(N'CREATE SCHEMA [Users]');
GO

CREATE TABLE [Users].[Users] (
    [Id]                     uniqueidentifier NOT NULL CONSTRAINT [DF_Users_Id] DEFAULT (newid()),
    [Email]                  nvarchar(255) NULL,
    [PasswordHash]           nvarchar(500) NULL,
    [FullName]               nvarchar(150) NOT NULL,
    [Role]                   nvarchar(20) NOT NULL,
    [AuthProvider]           nvarchar(20) NOT NULL,
    [ProviderUserId]         nvarchar(255) NULL,
    [Age]                    int NULL,
    [IsActive]               bit NOT NULL CONSTRAINT [DF_Users_IsActive] DEFAULT (CONVERT([bit],(1))),
    [ConvertedFromGuestAt]   datetime2(7) NULL,
    [CreatedAt]              datetime2(7) NOT NULL CONSTRAINT [DF_Users_CreatedAt] DEFAULT (sysutcdatetime()),
    [AccountType]            nvarchar(20) NULL,
    [AccountTypeChosenAt]    datetime2(3) NULL,
    [AccountTypeSetByUserId] uniqueidentifier NULL,
    CONSTRAINT [PK_Users] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_Users_AccountType] CHECK ([AccountType] IS NULL OR ([AccountType]=N'UniversityStudent' OR [AccountType]=N'Child')),
    CONSTRAINT [CK_Users_Role] CHECK ([Role]=N'UniversityAdmin' OR [Role]=N'Admin' OR [Role]=N'Child' OR [Role]=N'Parent')
);
GO

CREATE NONCLUSTERED INDEX [IX_Users_CreatedAt] ON [Users].[Users] ([CreatedAt] DESC);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Users_Email] ON [Users].[Users] ([Email]) WHERE ([Email] IS NOT NULL);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Users_Provider] ON [Users].[Users] ([AuthProvider], [ProviderUserId]) WHERE ([ProviderUserId] IS NOT NULL);
GO

CREATE TABLE [Users].[AccountTypeChanges] (
    [Id]              bigint IDENTITY(1,1) NOT NULL,
    [UserId]          uniqueidentifier NOT NULL,
    [PreviousType]    nvarchar(20) NULL,
    [NewType]         nvarchar(20) NOT NULL,
    [Source]          nvarchar(20) NOT NULL,
    [Reason]          nvarchar(500) NULL,
    [ChangedByUserId] uniqueidentifier NOT NULL,
    [ChangedAt]       datetime2(3) NOT NULL CONSTRAINT [DF_AccountTypeChanges_ChangedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_AccountTypeChanges] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_AccountTypeChanges_Users] FOREIGN KEY ([UserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_AccountTypeChanges_NewType] CHECK ([NewType]=N'UniversityStudent' OR [NewType]=N'Child'),
    CONSTRAINT [CK_AccountTypeChanges_PreviousType] CHECK ([PreviousType] IS NULL OR ([PreviousType]=N'UniversityStudent' OR [PreviousType]=N'Child')),
    CONSTRAINT [CK_AccountTypeChanges_Reason] CHECK ([Source]<>N'AdminOverride' OR [Reason] IS NOT NULL AND len([Reason])>(0)),
    CONSTRAINT [CK_AccountTypeChanges_SelfChoice] CHECK ([Source]<>N'SelfChoice' OR [PreviousType] IS NULL AND [ChangedByUserId]=[UserId]),
    CONSTRAINT [CK_AccountTypeChanges_Source] CHECK ([Source]=N'AdminOverride' OR [Source]=N'SelfChoice')
);
GO

CREATE NONCLUSTERED INDEX [IX_AccountTypeChanges_UserId_ChangedAt] ON [Users].[AccountTypeChanges] ([UserId], [ChangedAt] DESC);
GO

CREATE TABLE [Users].[ParentChildLinks] (
    [Id]           uniqueidentifier NOT NULL CONSTRAINT [DF_ParentChildLinks_Id] DEFAULT (newid()),
    [ParentUserId] uniqueidentifier NOT NULL,
    [ChildUserId]  uniqueidentifier NOT NULL,
    [CreatedAt]    datetime2(7) NOT NULL CONSTRAINT [DF_ParentChildLinks_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_ParentChildLinks] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_ParentChildLinks_Child] FOREIGN KEY ([ChildUserId]) REFERENCES [Users].[Users] ([Id]),
    CONSTRAINT [FK_ParentChildLinks_Parent] FOREIGN KEY ([ParentUserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE
);
GO

CREATE NONCLUSTERED INDEX [IX_ParentChildLinks_ChildUserId] ON [Users].[ParentChildLinks] ([ChildUserId]);
CREATE NONCLUSTERED INDEX [IX_ParentChildLinks_ParentUserId] ON [Users].[ParentChildLinks] ([ParentUserId]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_ParentChildLinks] ON [Users].[ParentChildLinks] ([ParentUserId], [ChildUserId]);
GO

CREATE TABLE [Users].[PasswordResetOTPs] (
    [Id]                  uniqueidentifier NOT NULL CONSTRAINT [DF_PasswordResetOTPs_Id] DEFAULT (newid()),
    [UserId]              uniqueidentifier NOT NULL,
    [OTPHash]             nvarchar(500) NOT NULL,
    [ExpiresAt]           datetime2(7) NOT NULL,
    [VerifiedAt]          datetime2(7) NULL,
    [Attempts]            int NOT NULL,
    [ResetTokenHash]      nvarchar(500) NULL,
    [ResetTokenExpiresAt] datetime2(7) NULL,
    [CreatedAt]           datetime2(7) NOT NULL CONSTRAINT [DF_PasswordResetOTPs_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_PasswordResetOTPs] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_PasswordResetOTPs_Users] FOREIGN KEY ([UserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE
);
GO

CREATE NONCLUSTERED INDEX [IX_PasswordResetOTPs_UserId] ON [Users].[PasswordResetOTPs] ([UserId]);
GO

CREATE TABLE [Users].[RefreshTokens] (
    [Id]        uniqueidentifier NOT NULL CONSTRAINT [DF_RefreshTokens_Id] DEFAULT (newid()),
    [UserId]    uniqueidentifier NOT NULL,
    [TokenHash] nvarchar(500) NOT NULL,
    [ExpiresAt] datetime2(7) NOT NULL,
    [RevokedAt] datetime2(7) NULL,
    [CreatedAt] datetime2(7) NOT NULL CONSTRAINT [DF_RefreshTokens_CreatedAt] DEFAULT (sysutcdatetime()),
    [FamilyId]  uniqueidentifier NOT NULL CONSTRAINT [DF_RefreshTokens_FamilyId] DEFAULT (newid()),
    CONSTRAINT [PK_RefreshTokens] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_RefreshTokens_Users] FOREIGN KEY ([UserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE
);
GO

CREATE NONCLUSTERED INDEX [IX_RefreshTokens_UserId] ON [Users].[RefreshTokens] ([UserId]);

CREATE NONCLUSTERED INDEX [IX_RefreshTokens_FamilyId] ON [Users].[RefreshTokens] ([FamilyId]);
GO

CREATE TABLE [Users].[UniversityAdminAssignments] (
    [UserId]           uniqueidentifier NOT NULL,
    [UniversityId]     int NOT NULL,
    [AssignedAt]       datetime2(3) NOT NULL CONSTRAINT [DF_UniversityAdminAssignments_AssignedAt] DEFAULT (sysutcdatetime()),
    [AssignedByUserId] uniqueidentifier NULL,
    CONSTRAINT [PK_UniversityAdminAssignments] PRIMARY KEY CLUSTERED ([UserId], [UniversityId]),
    CONSTRAINT [FK_UniversityAdminAssignments_Users] FOREIGN KEY ([UserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE
);
GO

CREATE NONCLUSTERED INDEX [IX_UniversityAdminAssignments_UniversityId] ON [Users].[UniversityAdminAssignments] ([UniversityId]);
GO

CREATE TABLE [Users].[UserAiKeys] (
    [Id]           bigint IDENTITY(1,1) NOT NULL,
    [UserId]       uniqueidentifier NOT NULL,
    [Provider]     nvarchar(20) NOT NULL,
    [EncryptedKey] nvarchar(max) NOT NULL,
    [KeyHint]      nvarchar(12) NOT NULL,
    [Model]        nvarchar(100) NULL,
    [IsActive]     bit NOT NULL CONSTRAINT [DF_UserAiKeys_IsActive] DEFAULT ((1)),
    [CreatedAt]    datetime2(3) NOT NULL CONSTRAINT [DF_UserAiKeys_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]    datetime2(3) NOT NULL CONSTRAINT [DF_UserAiKeys_UpdatedAt] DEFAULT (sysutcdatetime()),
    [LastUsedAt]   datetime2(3) NULL,
    [LastErrorAt]  datetime2(3) NULL,
    [LastError]    nvarchar(40) NULL,
    CONSTRAINT [PK_UserAiKeys] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_UserAiKeys_Users] FOREIGN KEY ([UserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_UserAiKeys_Provider] CHECK ([Provider]=N'Gemini' OR [Provider]=N'OpenAI' OR [Provider]=N'Claude')
);
GO

CREATE NONCLUSTERED INDEX [IX_UserAiKeys_UserId] ON [Users].[UserAiKeys] ([UserId]);
GO

CREATE TABLE [Users].[UserAiTaskRoutes] (
    [UserId] uniqueidentifier NOT NULL,
    [Task]   nvarchar(30) NOT NULL,
    [KeyId]  bigint NOT NULL,
    CONSTRAINT [PK_UserAiTaskRoutes] PRIMARY KEY CLUSTERED ([UserId], [Task]),
    CONSTRAINT [FK_UserAiTaskRoutes_UserAiKeys] FOREIGN KEY ([KeyId]) REFERENCES [Users].[UserAiKeys] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_UserAiTaskRoutes_Task] CHECK ([Task]=N'tutor' OR [Task]=N'essay_grading' OR [Task]=N'hints')
);
GO

CREATE NONCLUSTERED INDEX [IX_UserAiTaskRoutes_KeyId] ON [Users].[UserAiTaskRoutes] ([KeyId]);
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

/* ==========================================================================
   Assessment
   ========================================================================== */

IF SCHEMA_ID(N'Assessment') IS NULL EXEC(N'CREATE SCHEMA [Assessment]');
GO

CREATE TABLE [Assessment].[Categories] (
    [Id]        tinyint NOT NULL,
    [Name]      nvarchar(100) NOT NULL,
    [SortOrder] smallint NOT NULL CONSTRAINT [DF_Categories_SortOrder] DEFAULT ((0)),
    [IsActive]  bit NOT NULL CONSTRAINT [DF_Categories_IsActive] DEFAULT ((1)),
    CONSTRAINT [PK_Categories] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Categories_Name] UNIQUE NONCLUSTERED ([Name])
);
GO

CREATE TABLE [Assessment].[Languages] (
    [Code]     nvarchar(5) NOT NULL,
    [Name]     nvarchar(50) NOT NULL,
    [IsActive] bit NOT NULL CONSTRAINT [DF_Languages_IsActive] DEFAULT ((1)),
    CONSTRAINT [PK_Languages] PRIMARY KEY CLUSTERED ([Code]),
    CONSTRAINT [UQ_Languages_Name] UNIQUE NONCLUSTERED ([Name])
);
GO

CREATE TABLE [Assessment].[CategoryTranslations] (
    [Id]           int IDENTITY(1,1) NOT NULL,
    [CategoryId]   tinyint NOT NULL,
    [LanguageCode] nvarchar(5) NOT NULL,
    [Name]         nvarchar(100) NOT NULL,
    CONSTRAINT [PK_CategoryTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_CategoryTranslations_CategoryId_Language] UNIQUE NONCLUSTERED ([CategoryId], [LanguageCode]),
    CONSTRAINT [FK_CategoryTranslations_Categories] FOREIGN KEY ([CategoryId]) REFERENCES [Assessment].[Categories] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_CategoryTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code])
);
GO

CREATE TABLE [Assessment].[Quizzes] (
    [Id]          int IDENTITY(1,1) NOT NULL,
    [Title]       nvarchar(300) NOT NULL,
    [Description] nvarchar(max) NULL,
    [QuizType]    nvarchar(30) NOT NULL CONSTRAINT [DF_Quizzes_QuizType] DEFAULT ('Standalone'),
    [LevelId]     int NULL,
    [LessonId]    int NULL,
    [IsActive]    bit NOT NULL CONSTRAINT [DF_Quizzes_IsActive] DEFAULT ((0)),
    [CreatedAt]   datetime2(3) NOT NULL CONSTRAINT [DF_Quizzes_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]   datetime2(3) NULL,
    [ImportKey]   nvarchar(100) NULL,
    CONSTRAINT [PK_Quizzes] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_Quizzes_QuizType] CHECK ([QuizType]='LevelSkip' OR [QuizType]='Placement' OR [QuizType]='Standalone' OR [QuizType]='LessonReview' OR [QuizType]='LessonQuiz' OR [QuizType]='LevelAssessment'),
    CONSTRAINT [CK_Quizzes_TypeMatchesReference] CHECK (([QuizType]='LevelSkip' OR [QuizType]='LevelAssessment') AND [LevelId] IS NOT NULL AND [LessonId] IS NULL OR ([QuizType]='LessonReview' OR [QuizType]='LessonQuiz') AND [LessonId] IS NOT NULL AND [LevelId] IS NULL OR ([QuizType]='Placement' OR [QuizType]='Standalone') AND [LevelId] IS NULL AND [LessonId] IS NULL)
);
GO

CREATE NONCLUSTERED INDEX [IX_Quizzes_IsActive] ON [Assessment].[Quizzes] ([IsActive]);
CREATE NONCLUSTERED INDEX [IX_Quizzes_LessonId] ON [Assessment].[Quizzes] ([LessonId]);
CREATE NONCLUSTERED INDEX [IX_Quizzes_LevelId] ON [Assessment].[Quizzes] ([LevelId]);
CREATE NONCLUSTERED INDEX [IX_Quizzes_QuizType] ON [Assessment].[Quizzes] ([QuizType]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Quizzes_ImportKey] ON [Assessment].[Quizzes] ([ImportKey]) WHERE ([ImportKey] IS NOT NULL);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Quizzes_OneActiveLessonQuizPerLesson] ON [Assessment].[Quizzes] ([LessonId]) WHERE ([QuizType]=N'LessonQuiz' AND [IsActive]=(1));
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Quizzes_OneActiveLevelSkipPerLevel] ON [Assessment].[Quizzes] ([LevelId]) WHERE ([QuizType]=N'LevelSkip' AND [IsActive]=(1));
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Quizzes_OneActivePlacement] ON [Assessment].[Quizzes] ([QuizType]) WHERE ([QuizType]=N'Placement' AND [IsActive]=(1));
GO

CREATE TABLE [Assessment].[QuizAttempts] (
    [Id]                      bigint IDENTITY(1,1) NOT NULL,
    [QuizId]                  int NOT NULL,
    [UserId]                  uniqueidentifier NOT NULL,
    [QuestionsAnsweredCount]  smallint NOT NULL,
    [TotalQuestionsAtAttempt] smallint NOT NULL,
    [CorrectAnswersCount]     smallint NOT NULL,
    [WrongAnswersCount]       AS ([QuestionsAnsweredCount]-[CorrectAnswersCount]) PERSISTED,
    [ScorePercentage]         decimal(5, 2) NOT NULL,
    [Status]                  nvarchar(20) NOT NULL CONSTRAINT [DF_QuizAttempts_Status] DEFAULT ('InProgress'),
    [StartedAt]               datetime2(3) NOT NULL CONSTRAINT [DF_QuizAttempts_StartedAt] DEFAULT (sysutcdatetime()),
    [CompletedAt]             datetime2(3) NULL,
    [DurationSeconds]         AS (datediff(second,[StartedAt],[CompletedAt])) PERSISTED,
    [PreviousAttemptId]       bigint NULL,
    [RowVersion]              rowversion NOT NULL,
    [XpMultiplier]            int NOT NULL CONSTRAINT [DF_QuizAttempts_XpMultiplier] DEFAULT ((1)),
    CONSTRAINT [PK_QuizAttempts] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_QuizAttempts_PreviousAttempt] FOREIGN KEY ([PreviousAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]),
    CONSTRAINT [FK_QuizAttempts_Quizzes] FOREIGN KEY ([QuizId]) REFERENCES [Assessment].[Quizzes] ([Id]),
    CONSTRAINT [CK_QuizAttempts_AnsweredVsTotal] CHECK ([QuestionsAnsweredCount]<=[TotalQuestionsAtAttempt]),
    CONSTRAINT [CK_QuizAttempts_CompletedAfterStarted] CHECK ([CompletedAt] IS NULL OR [CompletedAt]>=[StartedAt]),
    CONSTRAINT [CK_QuizAttempts_CompletedRequiresAllAnswered] CHECK ([Status]<>'Completed' OR [QuestionsAnsweredCount]=[TotalQuestionsAtAttempt] AND [CompletedAt] IS NOT NULL),
    CONSTRAINT [CK_QuizAttempts_CorrectVsAnswered] CHECK ([CorrectAnswersCount]>=(0) AND [CorrectAnswersCount]<=[QuestionsAnsweredCount]),
    CONSTRAINT [CK_QuizAttempts_NotSelfReferencing] CHECK ([PreviousAttemptId] IS NULL OR [PreviousAttemptId]<>[Id]),
    CONSTRAINT [CK_QuizAttempts_ScorePercentage] CHECK ([ScorePercentage]>=(0) AND [ScorePercentage]<=(100)),
    CONSTRAINT [CK_QuizAttempts_Status] CHECK ([Status]='Abandoned' OR [Status]='Completed' OR [Status]='InProgress'),
    CONSTRAINT [CK_QuizAttempts_TotalQuestionsPositive] CHECK ([TotalQuestionsAtAttempt]>(0)),
    CONSTRAINT [CK_QuizAttempts_XpMultiplier] CHECK ([XpMultiplier]>=(1))
);
GO

CREATE NONCLUSTERED INDEX [IX_QuizAttempts_InProgress_StartedAt] ON [Assessment].[QuizAttempts] ([StartedAt]) WHERE ([Status]=N'InProgress');
CREATE NONCLUSTERED INDEX [IX_QuizAttempts_QuizId] ON [Assessment].[QuizAttempts] ([QuizId]);
CREATE NONCLUSTERED INDEX [IX_QuizAttempts_UserId_QuizId_StartedAt] ON [Assessment].[QuizAttempts] ([UserId], [QuizId], [StartedAt]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_QuizAttempts_OneInProgressPerUserQuiz] ON [Assessment].[QuizAttempts] ([UserId], [QuizId]) WHERE ([Status]=N'InProgress');
CREATE UNIQUE NONCLUSTERED INDEX [UQ_QuizAttempts_PreviousAttemptId] ON [Assessment].[QuizAttempts] ([PreviousAttemptId]) WHERE ([PreviousAttemptId] IS NOT NULL);
GO

CREATE TABLE [Assessment].[QuizTranslations] (
    [Id]           int IDENTITY(1,1) NOT NULL,
    [QuizId]       int NOT NULL,
    [LanguageCode] nvarchar(5) NOT NULL,
    [Title]        nvarchar(300) NOT NULL,
    [Description]  nvarchar(max) NULL,
    CONSTRAINT [PK_QuizTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuizTranslations_QuizId_Language] UNIQUE NONCLUSTERED ([QuizId], [LanguageCode]),
    CONSTRAINT [FK_QuizTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuizTranslations_Quizzes] FOREIGN KEY ([QuizId]) REFERENCES [Assessment].[Quizzes] ([Id]) ON DELETE CASCADE
);
GO

CREATE TABLE [Assessment].[Topics] (
    [Id]            int IDENTITY(1,1) NOT NULL,
    [Name]          nvarchar(200) NOT NULL,
    [Description]   nvarchar(max) NULL,
    [CategoryId]    tinyint NOT NULL,
    [LearningLevel] nvarchar(20) NOT NULL,
    [IsActive]      bit NOT NULL CONSTRAINT [DF_Topics_IsActive] DEFAULT ((1)),
    [CreatedAt]     datetime2(3) NOT NULL CONSTRAINT [DF_Topics_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]     datetime2(3) NULL,
    CONSTRAINT [PK_Topics] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Topics_Name] UNIQUE NONCLUSTERED ([Name]),
    CONSTRAINT [FK_Topics_Categories] FOREIGN KEY ([CategoryId]) REFERENCES [Assessment].[Categories] ([Id]),
    CONSTRAINT [CK_Topics_LearningLevel] CHECK ([LearningLevel]='Advanced' OR [LearningLevel]='Intermediate' OR [LearningLevel]='Beginner')
);
GO

CREATE NONCLUSTERED INDEX [IX_Topics_CategoryId] ON [Assessment].[Topics] ([CategoryId]);
CREATE NONCLUSTERED INDEX [IX_Topics_LearningLevel] ON [Assessment].[Topics] ([LearningLevel]);
GO

CREATE TABLE [Assessment].[Questions] (
    [Id]               int IDENTITY(1,1) NOT NULL,
    [QuizId]           int NOT NULL,
    [TopicId]          int NULL,
    [QuestionText]     nvarchar(max) NOT NULL,
    [QuestionType]     nvarchar(30) NOT NULL CONSTRAINT [DF_Questions_QuestionType] DEFAULT ('MultipleChoice'),
    [ImageUrl]         nvarchar(500) NULL,
    [ImageDescription] nvarchar(1000) NULL,
    [EssayKeywords]    nvarchar(1000) NULL,
    [Difficulty]       nvarchar(20) NOT NULL CONSTRAINT [DF_Questions_Difficulty] DEFAULT ('Medium'),
    [DisplayOrder]     smallint NOT NULL CONSTRAINT [DF_Questions_DisplayOrder] DEFAULT ((0)),
    [Points]           tinyint NOT NULL CONSTRAINT [DF_Questions_Points] DEFAULT ((1)),
    [IsActive]         bit NOT NULL CONSTRAINT [DF_Questions_IsActive] DEFAULT ((0)),
    [CreatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_Questions_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_Questions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Questions_QuizId_DisplayOrder] UNIQUE NONCLUSTERED ([QuizId], [DisplayOrder]),
    CONSTRAINT [FK_Questions_Quizzes] FOREIGN KEY ([QuizId]) REFERENCES [Assessment].[Quizzes] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_Questions_Topics] FOREIGN KEY ([TopicId]) REFERENCES [Assessment].[Topics] ([Id]),
    CONSTRAINT [CK_Questions_Difficulty] CHECK ([Difficulty]='Advanced' OR [Difficulty]='Hard' OR [Difficulty]='Medium' OR [Difficulty]='Easy'),
    CONSTRAINT [CK_Questions_EssayKeywordsOnlyForEssay] CHECK ([EssayKeywords] IS NULL OR [QuestionType]='Essay'),
    CONSTRAINT [CK_Questions_ImageHasDescription] CHECK ([ImageUrl] IS NULL OR [ImageDescription] IS NOT NULL AND ltrim(rtrim([ImageDescription]))<>N''),
    CONSTRAINT [CK_Questions_Points] CHECK ([Points]>(0)),
    CONSTRAINT [CK_Questions_QuestionType] CHECK ([QuestionType]='Essay' OR [QuestionType]='TrueFalse' OR [QuestionType]='MultipleChoice')
);
GO

CREATE NONCLUSTERED INDEX [IX_Questions_Difficulty] ON [Assessment].[Questions] ([Difficulty]);
CREATE NONCLUSTERED INDEX [IX_Questions_QuestionType] ON [Assessment].[Questions] ([QuestionType]);
CREATE NONCLUSTERED INDEX [IX_Questions_TopicId] ON [Assessment].[Questions] ([TopicId]);
GO

CREATE TABLE [Assessment].[QuestionOptions] (
    [Id]               int IDENTITY(1,1) NOT NULL,
    [QuestionId]       int NOT NULL,
    [OptionText]       nvarchar(max) NULL,
    [ImageUrl]         nvarchar(500) NULL,
    [ImageDescription] nvarchar(1000) NULL,
    [IsCorrect]        bit NOT NULL CONSTRAINT [DF_QuestionOptions_IsCorrect] DEFAULT ((0)),
    [DisplayOrder]     smallint NOT NULL CONSTRAINT [DF_QuestionOptions_DisplayOrder] DEFAULT ((0)),
    [CreatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_QuestionOptions_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_QuestionOptions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuestionOptions_QuestionId_DisplayOrder] UNIQUE NONCLUSTERED ([QuestionId], [DisplayOrder]),
    CONSTRAINT [UQ_QuestionOptions_QuestionId_Id] UNIQUE NONCLUSTERED ([QuestionId], [Id]),
    CONSTRAINT [FK_QuestionOptions_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_QuestionOptions_ImageHasDescription] CHECK ([ImageUrl] IS NULL OR [ImageDescription] IS NOT NULL AND ltrim(rtrim([ImageDescription]))<>N''),
    CONSTRAINT [CK_QuestionOptions_TextOrImage] CHECK ([OptionText] IS NOT NULL OR [ImageUrl] IS NOT NULL)
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_QuestionOptions_OneCorrectPerQuestion] ON [Assessment].[QuestionOptions] ([QuestionId]) WHERE ([IsCorrect]=(1));
GO

CREATE TABLE [Assessment].[QuestionOptionTranslations] (
    [Id]               int IDENTITY(1,1) NOT NULL,
    [QuestionOptionId] int NOT NULL,
    [LanguageCode]     nvarchar(5) NOT NULL,
    [OptionText]       nvarchar(max) NULL,
    CONSTRAINT [PK_QuestionOptionTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuestionOptionTranslations_OptionId_Language] UNIQUE NONCLUSTERED ([QuestionOptionId], [LanguageCode]),
    CONSTRAINT [FK_QuestionOptionTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuestionOptionTranslations_QuestionOptions] FOREIGN KEY ([QuestionOptionId]) REFERENCES [Assessment].[QuestionOptions] ([Id]) ON DELETE CASCADE
);
GO

CREATE TABLE [Assessment].[QuestionTranslations] (
    [Id]           int IDENTITY(1,1) NOT NULL,
    [QuestionId]   int NOT NULL,
    [LanguageCode] nvarchar(5) NOT NULL,
    [QuestionText] nvarchar(max) NOT NULL,
    CONSTRAINT [PK_QuestionTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuestionTranslations_QuestionId_Language] UNIQUE NONCLUSTERED ([QuestionId], [LanguageCode]),
    CONSTRAINT [FK_QuestionTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuestionTranslations_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]) ON DELETE CASCADE
);
GO

CREATE TABLE [Assessment].[QuizAttemptQuestions] (
    [Id]              bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]   bigint NOT NULL,
    [QuestionId]      int NOT NULL,
    [TopicId]         int NULL,
    [Difficulty]      nvarchar(20) NOT NULL,
    [CorrectOptionId] int NULL,
    [QuestionType]    nvarchar(30) NOT NULL CONSTRAINT [DF_QuizAttemptQuestions_QuestionType] DEFAULT ('MultipleChoice'),
    [Points]          tinyint NOT NULL CONSTRAINT [DF_QuizAttemptQuestions_Points] DEFAULT ((1)),
    [CreatedAt]       datetime2(3) NOT NULL CONSTRAINT [DF_QuizAttemptQuestions_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_QuizAttemptQuestions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuizAttemptQuestions_AttemptId_QuestionId] UNIQUE NONCLUSTERED ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptQuestions_QuestionId_CorrectOptionId] FOREIGN KEY ([QuestionId], [CorrectOptionId]) REFERENCES [Assessment].[QuestionOptions] ([QuestionId], [Id]),
    CONSTRAINT [FK_QuizAttemptQuestions_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]),
    CONSTRAINT [FK_QuizAttemptQuestions_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_QuizAttemptQuestions_Topics] FOREIGN KEY ([TopicId]) REFERENCES [Assessment].[Topics] ([Id]),
    CONSTRAINT [CK_QuizAttemptQuestions_Difficulty] CHECK ([Difficulty]='Advanced' OR [Difficulty]='Hard' OR [Difficulty]='Medium' OR [Difficulty]='Easy'),
    CONSTRAINT [CK_QuizAttemptQuestions_EssayHasNoKey] CHECK ([QuestionType]='Essay' AND [CorrectOptionId] IS NULL OR [QuestionType]<>'Essay' AND [CorrectOptionId] IS NOT NULL),
    CONSTRAINT [CK_QuizAttemptQuestions_Points] CHECK ([Points]>(0)),
    CONSTRAINT [CK_QuizAttemptQuestions_QuestionType] CHECK ([QuestionType]='Essay' OR [QuestionType]='TrueFalse' OR [QuestionType]='MultipleChoice')
);
GO

CREATE NONCLUSTERED INDEX [IX_QuizAttemptQuestions_QuestionId] ON [Assessment].[QuizAttemptQuestions] ([QuestionId]);
GO

CREATE TABLE [Assessment].[QuizAttemptEssayAnswers] (
    [Id]                   bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]        bigint NOT NULL,
    [QuestionId]           int NOT NULL,
    [AnswerText]           nvarchar(max) NOT NULL,
    [Status]               nvarchar(20) NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_Status] DEFAULT ('Pending'),
    [AwardedPoints]        tinyint NULL,
    [Feedback]             nvarchar(max) NULL,
    [GradedBy]             nvarchar(20) NULL,
    [GradedAt]             datetime2(3) NULL,
    [CreatedAt]            datetime2(3) NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_CreatedAt] DEFAULT (sysutcdatetime()),
    [LanguageCode]         nvarchar(5) NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_LanguageCode] DEFAULT (N'ar'),
    [MaxPoints]            tinyint NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_MaxPoints] DEFAULT ((1)),
    [AiOutcome]            nvarchar(20) NULL,
    [AiEvaluationAttempts] tinyint NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_AiEvaluationAttempts] DEFAULT ((0)),
    [AiLastAttemptAt]      datetime2(3) NULL,
    [AiClaimId]            uniqueidentifier NULL,
    [AiConfidence]         decimal(3, 2) NULL,
    CONSTRAINT [PK_QuizAttemptEssayAnswers] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuizAttemptEssayAnswers_AttemptId_QuestionId] UNIQUE NONCLUSTERED ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptEssayAnswers_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuizAttemptEssayAnswers_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]),
    CONSTRAINT [FK_QuizAttemptEssayAnswers_QuizAttemptQuestions] FOREIGN KEY ([QuizAttemptId], [QuestionId]) REFERENCES [Assessment].[QuizAttemptQuestions] ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptEssayAnswers_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_QuizAttemptEssayAnswers_AiConfidence] CHECK ([AiConfidence] IS NULL OR [AiConfidence]>=(0) AND [AiConfidence]<=(1)),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_AiOutcome] CHECK ([AiOutcome] IS NULL OR ([AiOutcome]='TimedOut' OR [AiOutcome]='Fallback' OR [AiOutcome]='Failed' OR [AiOutcome]='Declined' OR [AiOutcome]='Accepted')),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_AwardedWithinMax] CHECK ([AwardedPoints] IS NULL OR [AwardedPoints]<=[MaxPoints]),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_GradedBy] CHECK ([GradedBy] IS NULL OR ([GradedBy]='Keywords' OR [GradedBy]='Ai')),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_GradedIsComplete] CHECK ([Status]='Graded' AND [AwardedPoints] IS NOT NULL AND [GradedAt] IS NOT NULL AND [GradedBy] IS NOT NULL OR [Status]<>'Graded' AND [AwardedPoints] IS NULL AND [GradedAt] IS NULL AND [GradedBy] IS NULL),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_OutcomeMatchesStatus] CHECK ([Status]='Pending' AND [AiOutcome] IS NULL OR [Status]='Graded' AND ([AiOutcome]='Fallback' OR [AiOutcome]='Accepted') OR [Status]='NotGraded' AND ([AiOutcome]='TimedOut' OR [AiOutcome]='Failed' OR [AiOutcome]='Declined')),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_Status] CHECK ([Status]='NotGraded' OR [Status]='Graded' OR [Status]='Pending')
);
GO

CREATE NONCLUSTERED INDEX [IX_QuizAttemptEssayAnswers_AiDue] ON [Assessment].[QuizAttemptEssayAnswers] ([CreatedAt]) INCLUDE ([AiLastAttemptAt], [AiEvaluationAttempts]) WHERE ([Status]=N'Pending' AND [AiOutcome] IS NULL);
CREATE NONCLUSTERED INDEX [IX_QuizAttemptEssayAnswers_QuestionId] ON [Assessment].[QuizAttemptEssayAnswers] ([QuestionId]);
CREATE NONCLUSTERED INDEX [IX_QuizAttemptEssayAnswers_Status] ON [Assessment].[QuizAttemptEssayAnswers] ([Status]) WHERE ([Status]=N'Pending');
GO

CREATE TABLE [Assessment].[QuizAttemptMistakes] (
    [Id]               bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]    bigint NOT NULL,
    [QuestionId]       int NOT NULL,
    [SelectedOptionId] int NOT NULL,
    [CreatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_QuizAttemptMistakes_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_QuizAttemptMistakes] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuizAttemptMistakes_AttemptId_QuestionId] UNIQUE NONCLUSTERED ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptMistakes_QuestionId_SelectedOptionId] FOREIGN KEY ([QuestionId], [SelectedOptionId]) REFERENCES [Assessment].[QuestionOptions] ([QuestionId], [Id]),
    CONSTRAINT [FK_QuizAttemptMistakes_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]),
    CONSTRAINT [FK_QuizAttemptMistakes_QuizAttemptQuestions] FOREIGN KEY ([QuizAttemptId], [QuestionId]) REFERENCES [Assessment].[QuizAttemptQuestions] ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptMistakes_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE CASCADE
);
GO

CREATE NONCLUSTERED INDEX [IX_QuizAttemptMistakes_QuestionId] ON [Assessment].[QuizAttemptMistakes] ([QuestionId]);
GO

CREATE TABLE [Assessment].[QuestionHints] (
    [Id]                   bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]        bigint NOT NULL,
    [QuestionId]           int NOT NULL,
    [QuizAttemptMistakeId] bigint NULL,
    [HintText]             nvarchar(max) NOT NULL,
    [HintSequence]         tinyint NOT NULL,
    [AttemptNumber]        tinyint NULL,
    [LanguageCode]         nvarchar(5) NOT NULL CONSTRAINT [DF_QuestionHints_LanguageCode] DEFAULT (N'ar'),
    [GeneratedAt]          datetime2(3) NOT NULL CONSTRAINT [DF_QuestionHints_GeneratedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_QuestionHints] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuestionHints_AttemptId_QuestionId_Language_Sequence] UNIQUE NONCLUSTERED ([QuizAttemptId], [QuestionId], [LanguageCode], [HintSequence]),
    CONSTRAINT [FK_QuestionHints_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuestionHints_QuizAttemptMistakes] FOREIGN KEY ([QuizAttemptMistakeId]) REFERENCES [Assessment].[QuizAttemptMistakes] ([Id]),
    CONSTRAINT [FK_QuestionHints_QuizAttemptQuestions] FOREIGN KEY ([QuizAttemptId], [QuestionId]) REFERENCES [Assessment].[QuizAttemptQuestions] ([QuizAttemptId], [QuestionId]) ON DELETE CASCADE,
    CONSTRAINT [CK_QuestionHints_AttemptNumber] CHECK ([AttemptNumber] IS NULL OR [AttemptNumber]>=(1) AND [AttemptNumber]<=(5)),
    CONSTRAINT [CK_QuestionHints_HintSequence] CHECK ([HintSequence]>(0))
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_QuestionHints_AttemptId_QuestionId_AttemptNumber] ON [Assessment].[QuestionHints] ([QuizAttemptId], [QuestionId], [AttemptNumber]) WHERE ([AttemptNumber] IS NOT NULL);
GO

CREATE TABLE [Assessment].[TopicTranslations] (
    [Id]           int IDENTITY(1,1) NOT NULL,
    [TopicId]      int NOT NULL,
    [LanguageCode] nvarchar(5) NOT NULL,
    [Name]         nvarchar(200) NOT NULL,
    [Description]  nvarchar(max) NULL,
    CONSTRAINT [PK_TopicTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_TopicTranslations_TopicId_Language] UNIQUE NONCLUSTERED ([TopicId], [LanguageCode]),
    CONSTRAINT [FK_TopicTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_TopicTranslations_Topics] FOREIGN KEY ([TopicId]) REFERENCES [Assessment].[Topics] ([Id]) ON DELETE CASCADE
);
GO

CREATE TABLE [Assessment].[UserPlacementStages] (
    [Id]              bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]   bigint NOT NULL,
    [StageNumber]     smallint NOT NULL,
    [LevelId]         int NOT NULL,
    [LevelRank]       smallint NOT NULL,
    [QuestionsAsked]  smallint NOT NULL,
    [CorrectAnswers]  smallint NULL,
    [TotalPoints]     smallint NOT NULL,
    [EarnedPoints]    smallint NULL,
    [ScorePercentage] decimal(5, 2) NULL,
    [Mastered]        bit NULL,
    [CreatedAt]       datetime2(3) NOT NULL CONSTRAINT [DF_UserPlacementStages_CreatedAt] DEFAULT (sysutcdatetime()),
    [GradedAt]        datetime2(3) NULL,
    CONSTRAINT [PK_UserPlacementStages] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_UserPlacementStages_AttemptId_LevelId] UNIQUE NONCLUSTERED ([QuizAttemptId], [LevelId]),
    CONSTRAINT [UQ_UserPlacementStages_AttemptId_StageNumber] UNIQUE NONCLUSTERED ([QuizAttemptId], [StageNumber]),
    CONSTRAINT [FK_UserPlacementStages_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_UserPlacementStages_GradedIsComplete] CHECK ([Mastered] IS NULL AND [CorrectAnswers] IS NULL AND [EarnedPoints] IS NULL AND [ScorePercentage] IS NULL AND [GradedAt] IS NULL OR [Mastered] IS NOT NULL AND [CorrectAnswers] IS NOT NULL AND [EarnedPoints] IS NOT NULL AND [ScorePercentage] IS NOT NULL AND [GradedAt] IS NOT NULL),
    CONSTRAINT [CK_UserPlacementStages_LevelRank] CHECK ([LevelRank]>=(0)),
    CONSTRAINT [CK_UserPlacementStages_QuestionsAsked] CHECK ([QuestionsAsked]>(0)),
    CONSTRAINT [CK_UserPlacementStages_ScorePercentage] CHECK ([ScorePercentage] IS NULL OR [ScorePercentage]>=(0) AND [ScorePercentage]<=(100)),
    CONSTRAINT [CK_UserPlacementStages_StageNumber] CHECK ([StageNumber]>(0))
);
GO

CREATE TABLE [Assessment].[UserPlacements] (
    [Id]                     bigint IDENTITY(1,1) NOT NULL,
    [UserId]                 uniqueidentifier NOT NULL,
    [QuizAttemptId]          bigint NOT NULL,
    [PlacedLevelId]          int NOT NULL,
    [ScorePercentage]        decimal(5, 2) NOT NULL,
    [PassPercentage]         tinyint NOT NULL,
    [PlacedAt]               datetime2(3) NOT NULL CONSTRAINT [DF_UserPlacements_PlacedAt] DEFAULT (sysutcdatetime()),
    [TrackId]                int NULL,
    [QuestionsAsked]         smallint NOT NULL CONSTRAINT [DF_UserPlacements_QuestionsAsked] DEFAULT ((0)),
    [StoppedAtQuestionLimit] bit NOT NULL CONSTRAINT [DF_UserPlacements_StoppedAtQuestionLimit] DEFAULT ((0)),
    CONSTRAINT [PK_UserPlacements] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_UserPlacements_QuizAttemptId] UNIQUE NONCLUSTERED ([QuizAttemptId]),
    CONSTRAINT [FK_UserPlacements_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]),
    CONSTRAINT [CK_UserPlacements_PassPercentage] CHECK ([PassPercentage]>=(1) AND [PassPercentage]<=(100)),
    CONSTRAINT [CK_UserPlacements_ScorePercentage] CHECK ([ScorePercentage]>=(0) AND [ScorePercentage]<=(100))
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_UserPlacements_UserId_TrackId] ON [Assessment].[UserPlacements] ([UserId], [TrackId]);
GO

CREATE TABLE [Assessment].[UserTopicStats] (
    [Id]                     bigint IDENTITY(1,1) NOT NULL,
    [UserId]                 uniqueidentifier NOT NULL,
    [TopicId]                int NOT NULL,
    [Difficulty]             nvarchar(20) NOT NULL,
    [QuestionsAnsweredCount] int NOT NULL CONSTRAINT [DF_UserTopicStats_QAC] DEFAULT ((0)),
    [CorrectCount]           int NOT NULL CONSTRAINT [DF_UserTopicStats_CC] DEFAULT ((0)),
    [WrongCount]             AS ([QuestionsAnsweredCount]-[CorrectCount]) PERSISTED,
    [HintsUsedCount]         int NOT NULL CONSTRAINT [DF_UserTopicStats_HUC] DEFAULT ((0)),
    [LastQuizAttemptId]      bigint NULL,
    [LastPracticedAt]        datetime2(3) NULL,
    [UpdatedAt]              datetime2(3) NOT NULL CONSTRAINT [DF_UserTopicStats_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]             rowversion NOT NULL,
    CONSTRAINT [PK_UserTopicStats] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_UserTopicStats_UserId_TopicId_Difficulty] UNIQUE NONCLUSTERED ([UserId], [TopicId], [Difficulty]),
    CONSTRAINT [FK_UserTopicStats_QuizAttempts] FOREIGN KEY ([LastQuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE SET NULL,
    CONSTRAINT [FK_UserTopicStats_Topics] FOREIGN KEY ([TopicId]) REFERENCES [Assessment].[Topics] ([Id]),
    CONSTRAINT [CK_UserTopicStats_CorrectCountNonNegative] CHECK ([CorrectCount]>=(0)),
    CONSTRAINT [CK_UserTopicStats_CorrectVsAnswered] CHECK ([CorrectCount]<=[QuestionsAnsweredCount]),
    CONSTRAINT [CK_UserTopicStats_Difficulty] CHECK ([Difficulty]='Advanced' OR [Difficulty]='Hard' OR [Difficulty]='Medium' OR [Difficulty]='Easy'),
    CONSTRAINT [CK_UserTopicStats_HintsUsedNonNegative] CHECK ([HintsUsedCount]>=(0)),
    CONSTRAINT [CK_UserTopicStats_QuestionsAnsweredNonNegative] CHECK ([QuestionsAnsweredCount]>=(0))
);
GO

CREATE NONCLUSTERED INDEX [IX_UserTopicStats_TopicId] ON [Assessment].[UserTopicStats] ([TopicId]);
GO

-- Reference rows for Assessment.
INSERT INTO [Assessment].[Languages] ([Code], [Name], [IsActive])
VALUES
    (N'ar', N'Arabic', 1),
    (N'en', N'English', 1);
GO

/* ==========================================================================
   Gamification
   ========================================================================== */

IF SCHEMA_ID(N'Gamification') IS NULL EXEC(N'CREATE SCHEMA [Gamification]');
GO

CREATE TABLE [Gamification].[GameSessions] (
    [Id]              bigint IDENTITY(1,1) NOT NULL,
    [UserId]          uniqueidentifier NOT NULL,
    [GameType]        nvarchar(30) NOT NULL,
    [Mode]            nvarchar(10) NOT NULL,
    [Concept]         nvarchar(100) NULL,
    [Status]          nvarchar(12) NOT NULL,
    [StartedAt]       datetime2(3) NOT NULL CONSTRAINT [DF_GameSessions_StartedAt] DEFAULT (sysutcdatetime()),
    [FinishedAt]      datetime2(3) NULL,
    [ScorePercentage] tinyint NULL,
    [CorrectAnswers]  smallint NULL,
    [TotalQuestions]  smallint NULL,
    [DurationSeconds] int NULL,
    [SparksEarned]    int NOT NULL CONSTRAINT [DF_GameSessions_SparksEarned] DEFAULT ((0)),
    [RowVersion]      rowversion NOT NULL,
    CONSTRAINT [PK_GameSessions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_GameSessions_Answers] CHECK ([CorrectAnswers] IS NULL OR [TotalQuestions] IS NULL OR [CorrectAnswers]<=[TotalQuestions]),
    CONSTRAINT [CK_GameSessions_FinishedIsComplete] CHECK ([Status]=N'Finished' AND [FinishedAt] IS NOT NULL AND [ScorePercentage] IS NOT NULL OR [Status]<>N'Finished' AND [ScorePercentage] IS NULL),
    CONSTRAINT [CK_GameSessions_Mode] CHECK ([Mode]=N'practice' OR [Mode]=N'game'),
    CONSTRAINT [CK_GameSessions_Score] CHECK ([ScorePercentage] IS NULL OR [ScorePercentage]<=(100)),
    CONSTRAINT [CK_GameSessions_SparksEarned] CHECK ([SparksEarned]>=(0)),
    CONSTRAINT [CK_GameSessions_Status] CHECK ([Status]=N'Abandoned' OR [Status]=N'Finished' OR [Status]=N'InProgress')
);
GO

CREATE NONCLUSTERED INDEX [IX_GameSessions_InProgress_StartedAt] ON [Gamification].[GameSessions] ([StartedAt]) WHERE ([Status]=N'InProgress');
CREATE NONCLUSTERED INDEX [IX_GameSessions_StartedAt] ON [Gamification].[GameSessions] ([StartedAt]);
CREATE NONCLUSTERED INDEX [IX_GameSessions_UserId_StartedAt] ON [Gamification].[GameSessions] ([UserId], [StartedAt]);
GO

CREATE TABLE [Gamification].[LearnerWallets] (
    [UserId]            uniqueidentifier NOT NULL,
    [SparksBalance]     int NOT NULL CONSTRAINT [DF_LearnerWallets_SparksBalance] DEFAULT ((0)),
    [LifetimeSparks]    int NOT NULL CONSTRAINT [DF_LearnerWallets_LifetimeSparks] DEFAULT ((0)),
    [CurrentStreakDays] int NOT NULL CONSTRAINT [DF_LearnerWallets_CurrentStreakDays] DEFAULT ((0)),
    [LongestStreakDays] int NOT NULL CONSTRAINT [DF_LearnerWallets_LongestStreakDays] DEFAULT ((0)),
    [LastActivityOn]    date NULL,
    [StreakFreezes]     tinyint NOT NULL CONSTRAINT [DF_LearnerWallets_StreakFreezes] DEFAULT ((0)),
    [StreakFreezesUsed] int NOT NULL CONSTRAINT [DF_LearnerWallets_StreakFreezesUsed] DEFAULT ((0)),
    [CreatedAt]         datetime2(3) NOT NULL CONSTRAINT [DF_LearnerWallets_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]         datetime2(3) NOT NULL CONSTRAINT [DF_LearnerWallets_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]        rowversion NOT NULL,
    CONSTRAINT [PK_LearnerWallets] PRIMARY KEY CLUSTERED ([UserId]),
    CONSTRAINT [CK_LearnerWallets_CurrentStreak] CHECK ([CurrentStreakDays]>=(0)),
    CONSTRAINT [CK_LearnerWallets_LifetimeSparks] CHECK ([LifetimeSparks]>=(0)),
    CONSTRAINT [CK_LearnerWallets_LongestStreak] CHECK ([LongestStreakDays]>=[CurrentStreakDays]),
    CONSTRAINT [CK_LearnerWallets_SparksBalance] CHECK ([SparksBalance]>=(0))
);
GO

CREATE TABLE [Gamification].[ShopItems] (
    [Id]              int IDENTITY(1,1) NOT NULL,
    [Code]            nvarchar(40) NOT NULL,
    [Kind]            nvarchar(20) NOT NULL,
    [NameAr]          nvarchar(100) NOT NULL,
    [NameEn]          nvarchar(100) NOT NULL,
    [DescriptionAr]   nvarchar(500) NULL,
    [DescriptionEn]   nvarchar(500) NULL,
    [PriceSparks]     int NOT NULL,
    [MaxOwned]        tinyint NULL,
    [BoostMultiplier] tinyint NULL,
    [BoostMinutes]    int NULL,
    [ImageUrl]        nvarchar(500) NULL,
    [IsActive]        bit NOT NULL CONSTRAINT [DF_ShopItems_IsActive] DEFAULT ((1)),
    [SortOrder]       smallint NOT NULL CONSTRAINT [DF_ShopItems_SortOrder] DEFAULT ((0)),
    CONSTRAINT [PK_ShopItems] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_ShopItems_Code] UNIQUE NONCLUSTERED ([Code]),
    CONSTRAINT [CK_ShopItems_BoostIsComplete] CHECK ([Kind]='Boost' AND [BoostMultiplier]>(1) AND [BoostMinutes]>(0) OR [Kind]<>'Boost' AND [BoostMultiplier] IS NULL AND [BoostMinutes] IS NULL),
    CONSTRAINT [CK_ShopItems_Kind] CHECK ([Kind]='Boost' OR [Kind]='Avatar' OR [Kind]='StreakFreeze'),
    CONSTRAINT [CK_ShopItems_Price] CHECK ([PriceSparks]>=(0))
);
GO

CREATE TABLE [Gamification].[LearnerBoosts] (
    [Id]         bigint IDENTITY(1,1) NOT NULL,
    [UserId]     uniqueidentifier NOT NULL,
    [ShopItemId] int NOT NULL,
    [Multiplier] tinyint NOT NULL,
    [StartedAt]  datetime2(3) NOT NULL,
    [ExpiresAt]  datetime2(3) NOT NULL,
    CONSTRAINT [PK_LearnerBoosts] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_LearnerBoosts_LearnerWallets] FOREIGN KEY ([UserId]) REFERENCES [Gamification].[LearnerWallets] ([UserId]) ON DELETE CASCADE,
    CONSTRAINT [FK_LearnerBoosts_ShopItems] FOREIGN KEY ([ShopItemId]) REFERENCES [Gamification].[ShopItems] ([Id]),
    CONSTRAINT [CK_LearnerBoosts_Multiplier] CHECK ([Multiplier]>(1)),
    CONSTRAINT [CK_LearnerBoosts_Window] CHECK ([ExpiresAt]>[StartedAt])
);
GO

CREATE NONCLUSTERED INDEX [IX_LearnerBoosts_UserId_ExpiresAt] ON [Gamification].[LearnerBoosts] ([UserId], [ExpiresAt]);
GO

CREATE TABLE [Gamification].[LearnerItems] (
    [Id]         bigint IDENTITY(1,1) NOT NULL,
    [UserId]     uniqueidentifier NOT NULL,
    [ShopItemId] int NOT NULL,
    [Quantity]   int NOT NULL,
    [IsEquipped] bit NOT NULL CONSTRAINT [DF_LearnerItems_IsEquipped] DEFAULT ((0)),
    [AcquiredAt] datetime2(3) NOT NULL CONSTRAINT [DF_LearnerItems_AcquiredAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]  datetime2(3) NOT NULL CONSTRAINT [DF_LearnerItems_UpdatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_LearnerItems] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_LearnerItems_UserId_ShopItemId] UNIQUE NONCLUSTERED ([UserId], [ShopItemId]),
    CONSTRAINT [FK_LearnerItems_LearnerWallets] FOREIGN KEY ([UserId]) REFERENCES [Gamification].[LearnerWallets] ([UserId]) ON DELETE CASCADE,
    CONSTRAINT [FK_LearnerItems_ShopItems] FOREIGN KEY ([ShopItemId]) REFERENCES [Gamification].[ShopItems] ([Id]),
    CONSTRAINT [CK_LearnerItems_Quantity] CHECK ([Quantity]>(0))
);
GO

CREATE TABLE [Gamification].[SparkTransactions] (
    [Id]           bigint IDENTITY(1,1) NOT NULL,
    [UserId]       uniqueidentifier NOT NULL,
    [Amount]       int NOT NULL,
    [Reason]       nvarchar(40) NOT NULL,
    [ReferenceKey] nvarchar(100) NULL,
    [BalanceAfter] int NOT NULL,
    [CreatedAt]    datetime2(3) NOT NULL CONSTRAINT [DF_SparkTransactions_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_SparkTransactions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_SparkTransactions_LearnerWallets] FOREIGN KEY ([UserId]) REFERENCES [Gamification].[LearnerWallets] ([UserId]) ON DELETE CASCADE,
    CONSTRAINT [CK_SparkTransactions_AmountNotZero] CHECK ([Amount]<>(0)),
    CONSTRAINT [CK_SparkTransactions_BalanceAfter] CHECK ([BalanceAfter]>=(0))
);
GO

CREATE NONCLUSTERED INDEX [IX_SparkTransactions_UserId_CreatedAt] ON [Gamification].[SparkTransactions] ([UserId], [CreatedAt]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_SparkTransactions_UserId_Reason_ReferenceKey] ON [Gamification].[SparkTransactions] ([UserId], [Reason], [ReferenceKey]) WHERE ([ReferenceKey] IS NOT NULL);
GO

-- Reference rows for Gamification.
SET IDENTITY_INSERT [Gamification].[ShopItems] ON;
INSERT INTO [Gamification].[ShopItems] ([Id], [Code], [Kind], [NameAr], [NameEn], [DescriptionAr], [DescriptionEn], [PriceSparks], [MaxOwned], [BoostMultiplier], [BoostMinutes], [ImageUrl], [IsActive], [SortOrder])
VALUES
    (1, N'streak_freeze', N'StreakFreeze', N'تجميد السلسلة', N'Streak Freeze', N'بيحمي سلسلتك لو نسيت تدخل يوم. بيتستخدم لوحده أول ما ترجع.', N'Protects your streak if you miss a day. It is used automatically when you come back.', 200, 2, NULL, NULL, NULL, 1, 1),
    (2, N'double_xp_15', N'Boost', N'نقاط خبرة مضاعفة', N'Double XP', N'نقاط خبرة مضاعفة لمدة ١٥ دقيقة. بيبدأ أول ما تشتريه.', N'Double XP for 15 minutes. It starts the moment you buy it.', 120, NULL, 2, 15, NULL, 1, 2),
    (3, N'avatar_robot_helmet', N'Avatar', N'خوذة الروبوت', N'Robot Helmet', N'خوذة روبوت لشخصيتك في اللعبة.', N'A robot helmet for your character.', 150, 1, NULL, NULL, NULL, 1, 3),
    (4, N'avatar_astronaut_suit', N'Avatar', N'بدلة رائد الفضاء', N'Astronaut Suit', N'بدلة رائد فضاء لشخصيتك في اللعبة.', N'An astronaut suit for your character.', 300, 1, NULL, NULL, NULL, 1, 4);
SET IDENTITY_INSERT [Gamification].[ShopItems] OFF;
GO

/* ==========================================================================
   Tutoring
   ========================================================================== */

IF SCHEMA_ID(N'Tutoring') IS NULL EXEC(N'CREATE SCHEMA [Tutoring]');
GO

CREATE TABLE [Tutoring].[AiSpend] (
    [Id]               bigint IDENTITY(1,1) NOT NULL,
    [SpendDate]        date NOT NULL,
    [Provider]         nvarchar(20) NOT NULL,
    [Feature]          nvarchar(40) NOT NULL,
    [Model]            nvarchar(80) NOT NULL,
    [Calls]            bigint NOT NULL CONSTRAINT [DF_AiSpend_Calls] DEFAULT ((0)),
    [Refusals]         bigint NOT NULL CONSTRAINT [DF_AiSpend_Refusals] DEFAULT ((0)),
    [InputTokens]      bigint NOT NULL CONSTRAINT [DF_AiSpend_InputTokens] DEFAULT ((0)),
    [OutputTokens]     bigint NOT NULL CONSTRAINT [DF_AiSpend_OutputTokens] DEFAULT ((0)),
    [CacheReadTokens]  bigint NOT NULL CONSTRAINT [DF_AiSpend_CacheReadTokens] DEFAULT ((0)),
    [CacheWriteTokens] bigint NOT NULL CONSTRAINT [DF_AiSpend_CacheWriteTokens] DEFAULT ((0)),
    [UpdatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_AiSpend_UpdatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_AiSpend] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_AiSpend_Day_Provider_Feature_Model] UNIQUE NONCLUSTERED ([SpendDate], [Provider], [Feature], [Model]),
    CONSTRAINT [CK_AiSpend_NonNegative] CHECK ([Calls]>=(0) AND [Refusals]>=(0) AND [InputTokens]>=(0) AND [OutputTokens]>=(0) AND [CacheReadTokens]>=(0) AND [CacheWriteTokens]>=(0)),
    CONSTRAINT [CK_AiSpend_Provider] CHECK ([Provider]=N'UserKey' OR [Provider]=N'Gemini' OR [Provider]=N'Direct' OR [Provider]=N'FastApi')
);
GO

CREATE TABLE [Tutoring].[AiSpendMonthly] (
    [Id]               bigint IDENTITY(1,1) NOT NULL,
    [SpendMonth]       date NOT NULL,
    [Provider]         nvarchar(20) NOT NULL,
    [Feature]          nvarchar(40) NOT NULL,
    [Model]            nvarchar(80) NOT NULL,
    [Calls]            bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_Calls] DEFAULT ((0)),
    [Refusals]         bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_Refusals] DEFAULT ((0)),
    [InputTokens]      bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_InputTokens] DEFAULT ((0)),
    [OutputTokens]     bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_OutputTokens] DEFAULT ((0)),
    [CacheReadTokens]  bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_CacheReadTokens] DEFAULT ((0)),
    [CacheWriteTokens] bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_CacheWriteTokens] DEFAULT ((0)),
    [UpdatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_AiSpendMonthly_UpdatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_AiSpendMonthly] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_AiSpendMonthly_FirstOfMonth] CHECK (datepart(day,[SpendMonth])=(1)),
    CONSTRAINT [CK_AiSpendMonthly_NonNegative] CHECK ([Calls]>=(0) AND [Refusals]>=(0) AND [InputTokens]>=(0) AND [OutputTokens]>=(0) AND [CacheReadTokens]>=(0) AND [CacheWriteTokens]>=(0)),
    CONSTRAINT [CK_AiSpendMonthly_Provider] CHECK ([Provider]=N'UserKey' OR [Provider]=N'Gemini' OR [Provider]=N'Direct' OR [Provider]=N'FastApi')
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_AiSpendMonthly_Month_Provider_Feature_Model] ON [Tutoring].[AiSpendMonthly] ([SpendMonth], [Provider], [Feature], [Model]);
GO

CREATE TABLE [Tutoring].[AiUsageCounters] (
    [Id]                    bigint IDENTITY(1,1) NOT NULL,
    [UserId]                uniqueidentifier NOT NULL,
    [Feature]               nvarchar(30) NOT NULL,
    [MinuteWindowStartedAt] datetime2(3) NOT NULL,
    [MinuteCalls]           smallint NOT NULL CONSTRAINT [DF_AiUsageCounters_MinuteCalls] DEFAULT ((0)),
    [DayWindowStartedAt]    datetime2(3) NOT NULL,
    [DayCalls]              int NOT NULL CONSTRAINT [DF_AiUsageCounters_DayCalls] DEFAULT ((0)),
    [TotalCalls]            bigint NOT NULL CONSTRAINT [DF_AiUsageCounters_TotalCalls] DEFAULT ((0)),
    [RefusalsToday]         int NOT NULL CONSTRAINT [DF_AiUsageCounters_RefusalsToday] DEFAULT ((0)),
    [UpdatedAt]             datetime2(3) NOT NULL CONSTRAINT [DF_AiUsageCounters_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]            rowversion NOT NULL,
    CONSTRAINT [PK_AiUsageCounters] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_AiUsageCounters_UserId_Feature] UNIQUE NONCLUSTERED ([UserId], [Feature]),
    CONSTRAINT [CK_AiUsageCounters_DayCalls] CHECK ([DayCalls]>=(0)),
    CONSTRAINT [CK_AiUsageCounters_MinuteCalls] CHECK ([MinuteCalls]>=(0)),
    CONSTRAINT [CK_AiUsageCounters_RefusalsToday] CHECK ([RefusalsToday]>=(0)),
    CONSTRAINT [CK_AiUsageCounters_TotalCalls] CHECK ([TotalCalls]>=(0))
);
GO

CREATE TABLE [Tutoring].[CircuitAttempts] (
    [Id]            bigint IDENTITY(1,1) NOT NULL,
    [UserId]        uniqueidentifier NOT NULL,
    [Concept]       nvarchar(100) NOT NULL,
    [HintsGiven]    bit NOT NULL CONSTRAINT [DF_CircuitAttempts_HintsGiven] DEFAULT ((0)),
    [CreatedAt]     datetime2(3) NOT NULL CONSTRAINT [DF_CircuitAttempts_CreatedAt] DEFAULT (sysutcdatetime()),
    [ClientVersion] nvarchar(50) NULL,
    CONSTRAINT [PK_CircuitAttempts] PRIMARY KEY CLUSTERED ([Id])
);
GO

CREATE NONCLUSTERED INDEX [IX_CircuitAttempts_CreatedAt] ON [Tutoring].[CircuitAttempts] ([CreatedAt]);
CREATE NONCLUSTERED INDEX [IX_CircuitAttempts_UserId_CreatedAt] ON [Tutoring].[CircuitAttempts] ([UserId], [CreatedAt]);
GO

CREATE TABLE [Tutoring].[CircuitErrorTypes] (
    [Code]             nvarchar(40) NOT NULL,
    [ModelDescription] nvarchar(500) NOT NULL,
    [LabelAr]          nvarchar(200) NOT NULL,
    [LabelEn]          nvarchar(200) NOT NULL,
    [Concept]          nvarchar(100) NOT NULL,
    [Severity]         nvarchar(10) NOT NULL,
    [IsActive]         bit NOT NULL CONSTRAINT [DF_CircuitErrorTypes_IsActive] DEFAULT ((1)),
    [CreatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_CircuitErrorTypes_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_CircuitErrorTypes_UpdatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_CircuitErrorTypes] PRIMARY KEY CLUSTERED ([Code]),
    CONSTRAINT [CK_CircuitErrorTypes_Code] CHECK (len([Code])>(0) AND NOT ([Code]) collate Latin1_General_BIN2 like N'%[^a-z0-9_]%' AND left([Code],(1))<>N'_' AND right([Code],(1))<>N'_'),
    CONSTRAINT [CK_CircuitErrorTypes_Severity] CHECK ([Severity]=N'High' OR [Severity]=N'Medium' OR [Severity]=N'Low')
);
GO

CREATE TABLE [Tutoring].[CircuitAttemptErrors] (
    [Id]               bigint IDENTITY(1,1) NOT NULL,
    [CircuitAttemptId] bigint NOT NULL,
    [UserId]           uniqueidentifier NOT NULL,
    [Code]             nvarchar(40) NOT NULL,
    [Position]         smallint NOT NULL,
    [Resolved]         bit NOT NULL CONSTRAINT [DF_CircuitAttemptErrors_Resolved] DEFAULT ((0)),
    [ResolvedAt]       datetime2(3) NULL,
    [ResolvedBy]       nvarchar(10) NULL,
    [HintGiven]        bit NOT NULL CONSTRAINT [DF_CircuitAttemptErrors_HintGiven] DEFAULT ((0)),
    [CreatedAt]        datetime2(3) NOT NULL,
    CONSTRAINT [PK_CircuitAttemptErrors] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_CircuitAttemptErrors_Attempt_Code] UNIQUE NONCLUSTERED ([CircuitAttemptId], [Code]),
    CONSTRAINT [FK_CircuitAttemptErrors_CircuitAttempts] FOREIGN KEY ([CircuitAttemptId]) REFERENCES [Tutoring].[CircuitAttempts] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_CircuitAttemptErrors_CircuitErrorTypes] FOREIGN KEY ([Code]) REFERENCES [Tutoring].[CircuitErrorTypes] ([Code]),
    CONSTRAINT [CK_CircuitAttemptErrors_Position] CHECK ([Position]>=(1)),
    CONSTRAINT [CK_CircuitAttemptErrors_Resolution] CHECK ([Resolved]=(0) AND [ResolvedAt] IS NULL AND [ResolvedBy] IS NULL OR [Resolved]=(1) AND [ResolvedAt] IS NOT NULL AND [ResolvedBy] IS NOT NULL),
    CONSTRAINT [CK_CircuitAttemptErrors_ResolvedBy] CHECK ([ResolvedBy] IS NULL OR ([ResolvedBy]=N'Inferred' OR [ResolvedBy]=N'Learner'))
);
GO

CREATE NONCLUSTERED INDEX [IX_CircuitAttemptErrors_Code_CreatedAt] ON [Tutoring].[CircuitAttemptErrors] ([Code], [CreatedAt]) INCLUDE ([UserId], [Resolved]);
CREATE NONCLUSTERED INDEX [IX_CircuitAttemptErrors_CreatedAt] ON [Tutoring].[CircuitAttemptErrors] ([CreatedAt]) INCLUDE ([Code], [UserId], [Resolved], [HintGiven]);
CREATE NONCLUSTERED INDEX [IX_CircuitAttemptErrors_UserId_CreatedAt] ON [Tutoring].[CircuitAttemptErrors] ([UserId], [CreatedAt]) INCLUDE ([Code], [Resolved]);
GO

CREATE TABLE [Tutoring].[TutorConversations] (
    [Id]                bigint IDENTITY(1,1) NOT NULL,
    [UserId]            uniqueidentifier NOT NULL,
    [LessonId]          int NULL,
    [LessonTitle]       nvarchar(200) NOT NULL,
    [Topic]             nvarchar(100) NOT NULL,
    [LearningObjective] nvarchar(500) NULL,
    [LanguageCode]      nvarchar(5) NOT NULL,
    [LearningLevel]     tinyint NOT NULL,
    [Status]            nvarchar(20) NOT NULL CONSTRAINT [DF_TutorConversations_Status] DEFAULT ('Active'),
    [TurnsTaken]        smallint NOT NULL CONSTRAINT [DF_TutorConversations_TurnsTaken] DEFAULT ((0)),
    [ConceptUnderstood] bit NOT NULL CONSTRAINT [DF_TutorConversations_ConceptUnderstood] DEFAULT ((0)),
    [PendingQuestion]   nvarchar(1000) NULL,
    [LastFeedback]      nvarchar(2000) NULL,
    [StartedAt]         datetime2(3) NOT NULL CONSTRAINT [DF_TutorConversations_StartedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]         datetime2(3) NOT NULL CONSTRAINT [DF_TutorConversations_UpdatedAt] DEFAULT (sysutcdatetime()),
    [CompletedAt]       datetime2(3) NULL,
    [RowVersion]        rowversion NOT NULL,
    CONSTRAINT [PK_TutorConversations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_TutorConversations_CompletedMatchesStatus] CHECK ([Status]='Active' AND [CompletedAt] IS NULL OR [Status]<>'Active' AND [CompletedAt] IS NOT NULL),
    CONSTRAINT [CK_TutorConversations_LearningLevel] CHECK ([LearningLevel]=(2) OR [LearningLevel]=(1)),
    CONSTRAINT [CK_TutorConversations_Status] CHECK ([Status]='Abandoned' OR [Status]='Finished' OR [Status]='Active'),
    CONSTRAINT [CK_TutorConversations_TurnsTaken] CHECK ([TurnsTaken]>=(0))
);
GO

CREATE NONCLUSTERED INDEX [IX_TutorConversations_CompletedAt] ON [Tutoring].[TutorConversations] ([CompletedAt]) INCLUDE ([Status]) WHERE ([CompletedAt] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_TutorConversations_UserId_StartedAt] ON [Tutoring].[TutorConversations] ([UserId], [StartedAt]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_TutorConversations_OneActivePerUser] ON [Tutoring].[TutorConversations] ([UserId]) WHERE ([Status]=N'Active');
GO

CREATE TABLE [Tutoring].[TutorConversationTurns] (
    [Id]                  bigint IDENTITY(1,1) NOT NULL,
    [TutorConversationId] bigint NOT NULL,
    [TurnNumber]          smallint NOT NULL,
    [AiQuestion]          nvarchar(1000) NULL,
    [ChildAnswer]         nvarchar(2000) NULL,
    [Feedback]            nvarchar(2000) NULL,
    [AnswerEvaluation]    nvarchar(20) NULL,
    [NextAction]          nvarchar(20) NULL,
    [NextQuestion]        nvarchar(1000) NULL,
    [ConceptUnderstood]   bit NOT NULL CONSTRAINT [DF_TutorConversationTurns_ConceptUnderstood] DEFAULT ((0)),
    [Confidence]          decimal(3, 2) NULL,
    [FallbackRequired]    bit NOT NULL CONSTRAINT [DF_TutorConversationTurns_FallbackRequired] DEFAULT ((0)),
    [CreatedAt]           datetime2(3) NOT NULL CONSTRAINT [DF_TutorConversationTurns_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_TutorConversationTurns] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_TutorConversationTurns_ConversationId_TurnNumber] UNIQUE NONCLUSTERED ([TutorConversationId], [TurnNumber]),
    CONSTRAINT [FK_TutorConversationTurns_TutorConversations] FOREIGN KEY ([TutorConversationId]) REFERENCES [Tutoring].[TutorConversations] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_TutorConversationTurns_Confidence] CHECK ([Confidence] IS NULL OR [Confidence]>=(0) AND [Confidence]<=(1)),
    CONSTRAINT [CK_TutorConversationTurns_TurnNumber] CHECK ([TurnNumber]>(0))
);
GO

CREATE TABLE [Tutoring].[UnknownCircuitCodes] (
    [Id]            bigint IDENTITY(1,1) NOT NULL,
    [Code]          nvarchar(40) NOT NULL,
    [ClientVersion] nvarchar(50) NOT NULL CONSTRAINT [DF_UnknownCircuitCodes_ClientVersion] DEFAULT (N''),
    [FirstSeenAt]   datetime2(3) NOT NULL,
    [LastSeenAt]    datetime2(3) NOT NULL,
    [SeenCount]     bigint NOT NULL CONSTRAINT [DF_UnknownCircuitCodes_SeenCount] DEFAULT ((1)),
    CONSTRAINT [PK_UnknownCircuitCodes] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_UnknownCircuitCodes_Code_ClientVersion] UNIQUE NONCLUSTERED ([Code], [ClientVersion]),
    CONSTRAINT [CK_UnknownCircuitCodes_SeenCount] CHECK ([SeenCount]>=(1))
);
GO

CREATE NONCLUSTERED INDEX [IX_UnknownCircuitCodes_LastSeenAt] ON [Tutoring].[UnknownCircuitCodes] ([LastSeenAt]);
GO

-- Reference rows for Tutoring.
INSERT INTO [Tutoring].[CircuitErrorTypes] ([Code], [ModelDescription], [LabelAr], [LabelEn], [Concept], [Severity], [IsActive])
VALUES
    (N'battery_empty', N'The simulated battery is flat, so it supplies no voltage.', N'البطارية فاضية في المحاكاة', N'The battery is empty.', N'power source', N'Low', 1),
    (N'ground_missing', N'The circuit has no common ground or return path to the source''s negative.', N'مافيش رجوع للسالب (الأرضي) في الدائرة', N'There''s no return path to negative.', N'ground', N'Medium', 1),
    (N'missing_power_source', N'There is no battery or power source in the circuit.', N'الدائرة مافيهاش بطارية أو مصدر كهربا', N'The circuit has no power source.', N'power source', N'Low', 1),
    (N'missing_resistor', N'An LED or similar part has no current-limiting resistor in series.', N'اللمبة (LED) محتاجة مقاومة معاها عشان ما تتحرقش', N'The LED needs a resistor in series.', N'current limiting', N'High', 1),
    (N'open_circuit', N'The circuit is not a closed loop, so no current can flow.', N'الدائرة مفتوحة، التيار مش لاقي طريق يكمّل فيه', N'The circuit isn''t closed, so current can''t flow.', N'closed loop', N'Medium', 1),
    (N'overcurrent', N'More current flows through a part than it can safely carry.', N'التيار اللي بيعدّي في قطعة أكبر من اللي تستحمله', N'Too much current through a part.', N'current', N'High', 1),
    (N'overvoltage', N'A part receives a higher voltage than it is rated for.', N'قطعة واخدة جهد (فولت) أعلى من المسموح ليها', N'A part gets too much voltage.', N'voltage', N'High', 1),
    (N'reversed_polarity', N'A polarised part (LED, diode, electrolytic capacitor, battery) is connected the wrong way round.', N'فيه قطعة متوصّلة بالعكس (الموجب مكان السالب)', N'A part is connected the wrong way round.', N'polarity', N'Medium', 1),
    (N'series_parallel_mismatch', N'Parts that should be in series are in parallel, or the reverse.', N'قطع متوصّلة توالي وهي المفروض توازي، أو العكس', N'Series and parallel are mixed up.', N'series and parallel', N'Medium', 1),
    (N'short_circuit', N'Current takes a path with almost no resistance and bypasses the load.', N'فيه قصر في الدائرة: التيار بياخد طريق مختصر من غير ما يعدّي على الحِمل', N'There''s a short circuit: current skips the load.', N'short circuit', N'High', 1),
    (N'switch_open', N'The switch is in the off position, so the loop is broken there.', N'المفتاح مقفول (مفصول)، فالدائرة مقطوعة عنده', N'The switch is off.', N'switches', N'Low', 1),
    (N'unconnected_terminal', N'A component has a terminal or pin that is not connected to anything.', N'فيه طرف في قطعة مش متوصّل بحاجة', N'A component has a loose terminal.', N'connections', N'Low', 1),
    (N'wrong_component', N'A different component was used where the design needs another one.', N'القطعة دي مش هي المطلوبة في المكان ده', N'The wrong component is in this place.', N'components', N'Medium', 1),
    (N'wrong_resistor_value', N'A resistor''s value is far from what the circuit needs.', N'قيمة المقاومة بعيدة عن المطلوب', N'The resistor value is off.', N'resistance', N'Medium', 1);
GO

SET NOEXEC OFF;
PRINT N'VoltDB is ready: 65 tables.';
GO
