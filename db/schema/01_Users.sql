/* ============================================================================
   01 — the Users schema
   ----------------------------------------------------------------------------
   Creates the Users schema from nothing: 8 tables with their keys, defaults,
   checks and foreign keys, their indexes, and the reference rows the
   application needs.

   Run 00_CreateDatabase.sql first, then 01 … 05 in order. Tables: Users,
   AccountTypeChanges, ParentChildLinks, PasswordResetOTPs, RefreshTokens,
   UniversityAdminAssignments, UserAiKeys, UserAiTaskRoutes.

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
IF EXISTS (SELECT 1 FROM sys.tables WHERE SCHEMA_NAME(schema_id) IN (N'Users'))
BEGIN
    RAISERROR(N'VoltDB already has tables in Users. These scripts build an empty database from scratch; upgrade an existing one with db/migrations. Nothing was changed.', 16, 1);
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
    CONSTRAINT [PK_RefreshTokens] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_RefreshTokens_Users] FOREIGN KEY ([UserId]) REFERENCES [Users].[Users] ([Id]) ON DELETE CASCADE
);
GO

CREATE NONCLUSTERED INDEX [IX_RefreshTokens_UserId] ON [Users].[RefreshTokens] ([UserId]);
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

SET NOEXEC OFF;
GO
