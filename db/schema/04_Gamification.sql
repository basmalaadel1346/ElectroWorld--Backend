/* ============================================================================
   04 — the Gamification schema
   ----------------------------------------------------------------------------
   Creates the Gamification schema from nothing: 6 tables with their keys,
   defaults, checks and foreign keys, their indexes, and the reference rows the
   application needs.

   Run 00_CreateDatabase.sql first, then 01 … 05 in order. Tables:
   GameSessions, LearnerWallets, ShopItems, LearnerBoosts, LearnerItems,
   SparkTransactions.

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
IF EXISTS (SELECT 1 FROM sys.tables WHERE SCHEMA_NAME(schema_id) IN (N'Gamification'))
BEGIN
    RAISERROR(N'VoltDB already has tables in Gamification. These scripts build an empty database from scratch; upgrade an existing one with db/migrations. Nothing was changed.', 16, 1);
    SET NOEXEC ON;
END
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

SET NOEXEC OFF;
GO
