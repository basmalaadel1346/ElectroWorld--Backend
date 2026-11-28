/* ============================================================================
   Migration 016 — AI routing per audience, learners' own keys, spend history
   ----------------------------------------------------------------------------
   Three changes that come with the new AI routing:

   1. Users.UserAiKeys / Users.UserAiTaskRoutes — "Pro mode". A university
      student may add their own Claude, OpenAI or Gemini key and map it to tasks
      (hints, essay_grading, tutor); those tasks try their key first and fall back
      to the platform's free route. The key is stored ENCRYPTED (ASP.NET Data
      Protection, column EncryptedKey) and never returned; KeyHint ("…a1b2") is
      what the screen shows. One key per task: UserAiTaskRoutes' primary key is
      (UserId, Task).

   2. Tutoring.AiSpend accepts the new providers. The routing adds Gemini (the
      platform's free model) and UserKey (a learner's own key, at no cost to the
      platform). Before this, the CHECK constraint allowed FastApi and Direct only
      — and a spend row it refused stayed in the flush queue forever.

   3. Tutoring.AiSpendMonthly — the long-term spend history. Daily rows older than
      Tutoring:AiSpendDailyRetentionMonths (6) are rolled up into one row per
      (month, provider, feature, model) and deleted, so AiSpend stops growing
      without losing "what did AI cost in March last year".

   Order and safety: each part is one transaction (XACT_ABORT ON); every step is
   guarded, so the script is safe to re-run. No cross-module foreign keys.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ---------------------------------------------------------------- part 1: Users */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Users.UserAiKeys', N'U') IS NULL
    BEGIN
        CREATE TABLE Users.UserAiKeys
        (
            Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_UserAiKeys PRIMARY KEY,
            UserId        UNIQUEIDENTIFIER NOT NULL,
            Provider      NVARCHAR(20)     NOT NULL,
            EncryptedKey  NVARCHAR(MAX)    NOT NULL,
            KeyHint       NVARCHAR(12)     NOT NULL,
            Model         NVARCHAR(100)    NULL,
            IsActive      BIT              NOT NULL CONSTRAINT DF_UserAiKeys_IsActive DEFAULT (1),
            CreatedAt     DATETIME2(3)     NOT NULL CONSTRAINT DF_UserAiKeys_CreatedAt DEFAULT (SYSUTCDATETIME()),
            UpdatedAt     DATETIME2(3)     NOT NULL CONSTRAINT DF_UserAiKeys_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            LastUsedAt    DATETIME2(3)     NULL,
            LastErrorAt   DATETIME2(3)     NULL,
            LastError     NVARCHAR(40)     NULL,
            CONSTRAINT FK_UserAiKeys_Users FOREIGN KEY (UserId) REFERENCES Users.Users (Id) ON DELETE CASCADE,
            CONSTRAINT CK_UserAiKeys_Provider CHECK (Provider IN (N'Claude', N'OpenAI', N'Gemini'))
        );

        CREATE INDEX IX_UserAiKeys_UserId ON Users.UserAiKeys (UserId);
    END

    IF OBJECT_ID(N'Users.UserAiTaskRoutes', N'U') IS NULL
    BEGIN
        CREATE TABLE Users.UserAiTaskRoutes
        (
            UserId  UNIQUEIDENTIFIER NOT NULL,
            Task    NVARCHAR(30)     NOT NULL,
            KeyId   BIGINT           NOT NULL,
            CONSTRAINT PK_UserAiTaskRoutes PRIMARY KEY (UserId, Task),
            -- The key's own row cascades from Users; this one cascades from the key.
            -- (Two cascade paths to Users would be refused by SQL Server.)
            CONSTRAINT FK_UserAiTaskRoutes_UserAiKeys FOREIGN KEY (KeyId) REFERENCES Users.UserAiKeys (Id) ON DELETE CASCADE,
            CONSTRAINT CK_UserAiTaskRoutes_Task CHECK (Task IN (N'hints', N'essay_grading', N'tutor'))
        );

        CREATE INDEX IX_UserAiTaskRoutes_KeyId ON Users.UserAiTaskRoutes (KeyId);
    END

COMMIT TRANSACTION;
GO

/* ---------------------------------------------------------------- part 2: AiSpend providers */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_AiSpend_Provider' AND definition NOT LIKE N'%UserKey%')
        ALTER TABLE Tutoring.AiSpend DROP CONSTRAINT CK_AiSpend_Provider;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_AiSpend_Provider')
        ALTER TABLE Tutoring.AiSpend
            ADD CONSTRAINT CK_AiSpend_Provider CHECK (Provider IN (N'FastApi', N'Direct', N'Gemini', N'UserKey'));

COMMIT TRANSACTION;
GO

/* ---------------------------------------------------------------- part 3: AiSpendMonthly */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Tutoring.AiSpendMonthly', N'U') IS NULL
    BEGIN
        CREATE TABLE Tutoring.AiSpendMonthly
        (
            Id               BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AiSpendMonthly PRIMARY KEY,
            SpendMonth       DATE          NOT NULL,
            Provider         NVARCHAR(20)  NOT NULL,
            Feature          NVARCHAR(40)  NOT NULL,
            Model            NVARCHAR(80)  NOT NULL,
            Calls            BIGINT        NOT NULL CONSTRAINT DF_AiSpendMonthly_Calls DEFAULT (0),
            Refusals         BIGINT        NOT NULL CONSTRAINT DF_AiSpendMonthly_Refusals DEFAULT (0),
            InputTokens      BIGINT        NOT NULL CONSTRAINT DF_AiSpendMonthly_InputTokens DEFAULT (0),
            OutputTokens     BIGINT        NOT NULL CONSTRAINT DF_AiSpendMonthly_OutputTokens DEFAULT (0),
            CacheReadTokens  BIGINT        NOT NULL CONSTRAINT DF_AiSpendMonthly_CacheReadTokens DEFAULT (0),
            CacheWriteTokens BIGINT        NOT NULL CONSTRAINT DF_AiSpendMonthly_CacheWriteTokens DEFAULT (0),
            UpdatedAt        DATETIME2(3)  NOT NULL CONSTRAINT DF_AiSpendMonthly_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            CONSTRAINT CK_AiSpendMonthly_Provider CHECK (Provider IN (N'FastApi', N'Direct', N'Gemini', N'UserKey')),
            CONSTRAINT CK_AiSpendMonthly_FirstOfMonth CHECK (DAY(SpendMonth) = 1),
            CONSTRAINT CK_AiSpendMonthly_NonNegative
                CHECK (Calls >= 0 AND Refusals >= 0 AND InputTokens >= 0 AND OutputTokens >= 0
                       AND CacheReadTokens >= 0 AND CacheWriteTokens >= 0)
        );

        CREATE UNIQUE INDEX UQ_AiSpendMonthly_Month_Provider_Feature_Model
            ON Tutoring.AiSpendMonthly (SpendMonth, Provider, Feature, Model);
    END

COMMIT TRANSACTION;
GO
