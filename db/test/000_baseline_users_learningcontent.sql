/* ============================================================================
   TEST BASELINE — Users.* and the core LearningContent.* tables
   ----------------------------------------------------------------------------
   ⚠️ NOT the production schema of record, and never run against a real database.

   The numbered migrations in db/migrations start at 000_AssessmentSchema and
   assume the Users and LearningContent schemas already exist: those modules were
   built database-first against an existing VoltDB, and their base tables were
   never captured as a migration. To build a database FROM THE REPO — for the
   integration tests in Tests/Integration.Tests — something has to stand them up.

   This file is that something: generated from UsersDbContext and ContentDbContext
   with EF Core's GenerateCreateScript(), then cut back to the state BEFORE
   migration 006 (no Levels.TrackId, no Lessons.ChapterSource, no Tracks /
   LearnerEnrollments / ChapterCompletions), so that 006 and later run for real
   and are tested rather than skipped by their own guards.

   Run order for a test database: this file, then db/migrations/000 … in order.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF SCHEMA_ID(N'Users') IS NULL EXEC(N'CREATE SCHEMA [Users];');
GO


CREATE TABLE [Users].[Users] (
    [Id] uniqueidentifier NOT NULL DEFAULT ((newid())),
    [Email] nvarchar(255) NULL,
    [PasswordHash] nvarchar(500) NULL,
    [FullName] nvarchar(150) NOT NULL,
    [Role] nvarchar(20) NOT NULL,
    [AuthProvider] nvarchar(20) NOT NULL,
    [ProviderUserId] nvarchar(255) NULL,
    [Age] int NULL,
    [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
    [ConvertedFromGuestAt] datetime2 NULL,
    [CreatedAt] datetime2 NOT NULL DEFAULT ((sysutcdatetime())),
    CONSTRAINT [PK_Users] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [Users].[ParentChildLinks] (
    [Id] uniqueidentifier NOT NULL DEFAULT ((newid())),
    [ParentUserId] uniqueidentifier NOT NULL,
    [ChildUserId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL DEFAULT ((sysutcdatetime())),
    CONSTRAINT [PK_ParentChildLinks] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_ParentChildLinks_Child] FOREIGN KEY ([ChildUserId]) REFERENCES [Users].[Users] ([Id]),
    CONSTRAINT [FK_ParentChildLinks_Parent] FOREIGN KEY ([ParentUserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [Users].[PasswordResetOTPs] (
    [Id] uniqueidentifier NOT NULL DEFAULT ((newid())),
    [UserId] uniqueidentifier NOT NULL,
    [OTPHash] nvarchar(500) NOT NULL,
    [ExpiresAt] datetime2 NOT NULL,
    [VerifiedAt] datetime2 NULL,
    [Attempts] int NOT NULL,
    [ResetTokenHash] nvarchar(500) NULL,
    [ResetTokenExpiresAt] datetime2 NULL,
    [CreatedAt] datetime2 NOT NULL DEFAULT ((sysutcdatetime())),
    CONSTRAINT [PK_PasswordResetOTPs] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_PasswordResetOTPs_Users] FOREIGN KEY ([UserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [Users].[RefreshTokens] (
    [Id] uniqueidentifier NOT NULL DEFAULT ((newid())),
    [UserId] uniqueidentifier NOT NULL,
    [TokenHash] nvarchar(500) NOT NULL,
    [ExpiresAt] datetime2 NOT NULL,
    [RevokedAt] datetime2 NULL,
    [CreatedAt] datetime2 NOT NULL DEFAULT ((sysutcdatetime())),
    CONSTRAINT [PK_RefreshTokens] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_RefreshTokens_Users] FOREIGN KEY ([UserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE
);
GO


CREATE INDEX [IX_ParentChildLinks_ChildUserId] ON [Users].[ParentChildLinks] ([ChildUserId]);
GO


CREATE INDEX [IX_ParentChildLinks_ParentUserId] ON [Users].[ParentChildLinks] ([ParentUserId]);
GO


CREATE UNIQUE INDEX [UQ_ParentChildLinks] ON [Users].[ParentChildLinks] ([ParentUserId], [ChildUserId]);
GO


CREATE INDEX [IX_PasswordResetOTPs_UserId] ON [Users].[PasswordResetOTPs] ([UserId]);
GO


CREATE INDEX [IX_RefreshTokens_UserId] ON [Users].[RefreshTokens] ([UserId]);
GO


CREATE UNIQUE INDEX [UQ_Users_Email] ON [Users].[Users] ([Email]) WHERE ([Email] IS NOT NULL);
GO


CREATE UNIQUE INDEX [UQ_Users_Provider] ON [Users].[Users] ([AuthProvider], [ProviderUserId]) WHERE ([ProviderUserId] IS NOT NULL);
GO

IF SCHEMA_ID(N'LearningContent') IS NULL EXEC(N'CREATE SCHEMA [LearningContent];');
GO

CREATE TABLE [LearningContent].[ContentTypes] (
    [Id] int NOT NULL IDENTITY,
    [Name] nvarchar(50) NOT NULL,
    CONSTRAINT [PK_ContentTypes] PRIMARY KEY ([Id])
);
GO

CREATE TABLE [LearningContent].[Levels] (
    [Id] int NOT NULL IDENTITY,
    [Title] nvarchar(200) NOT NULL,
    [Description] nvarchar(1000) NULL,
    [Order] int NOT NULL,
    CONSTRAINT [PK_Levels] PRIMARY KEY ([Id])
);
GO

CREATE TABLE [LearningContent].[Lessons] (
    [Id] int NOT NULL IDENTITY,
    [LevelId] int NOT NULL,
    [Title] nvarchar(200) NOT NULL,
    [Description] nvarchar(1000) NULL,
    [SortOrder] int NOT NULL,
    [IsPublished] bit NOT NULL,
    [LessonType] nvarchar(30) NOT NULL DEFAULT N'lesson',
    [CreatedAt] datetime2 NOT NULL DEFAULT ((getutcdate())),
    CONSTRAINT [PK_Lessons] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Lessons_Levels] FOREIGN KEY ([LevelId]) REFERENCES [LearningContent].[Levels] ([Id]) ON DELETE NO ACTION
);
GO

CREATE TABLE [LearningContent].[LearningProgress] (
    [Id] int NOT NULL IDENTITY,
    [UserId] uniqueidentifier NOT NULL,
    [LessonId] int NOT NULL,
    [UpdatedAt] datetime2 NOT NULL DEFAULT ((getutcdate())),
    CONSTRAINT [PK_LearningProgress] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_LearningProgress_Lesson] FOREIGN KEY ([LessonId]) REFERENCES [LearningContent].[Lessons] ([Id]) ON DELETE NO ACTION
);
GO

CREATE TABLE [LearningContent].[LessonContents] (
    [Id] int NOT NULL IDENTITY,
    [LessonId] int NOT NULL,
    [ContentTypeId] int NOT NULL,
    [Content] nvarchar(max) NULL,
    [MediaUrl] nvarchar(500) NULL,
    [SortOrder] int NOT NULL,
    CONSTRAINT [PK_ContentItems] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_LessonContents_ContentTypes] FOREIGN KEY ([ContentTypeId]) REFERENCES [LearningContent].[ContentTypes] ([Id]) ON DELETE NO ACTION,
    CONSTRAINT [FK_LessonContents_Lessons] FOREIGN KEY ([LessonId]) REFERENCES [LearningContent].[Lessons] ([Id]) ON DELETE NO ACTION
);
GO

CREATE UNIQUE INDEX [UQ_ContentTypes_Name] ON [LearningContent].[ContentTypes] ([Name]);
GO

CREATE INDEX [IX_LearningProgress_LessonId] ON [LearningContent].[LearningProgress] ([LessonId]);
GO

CREATE UNIQUE INDEX [UQ_LearningProgress_UserId_LessonId] ON [LearningContent].[LearningProgress] ([UserId], [LessonId]);
GO

CREATE INDEX [IX_LessonContents_ContentTypeId] ON [LearningContent].[LessonContents] ([ContentTypeId]);
GO

CREATE INDEX [IX_LessonContents_LessonId] ON [LearningContent].[LessonContents] ([LessonId]);
GO
