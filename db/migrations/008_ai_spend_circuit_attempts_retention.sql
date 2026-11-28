/* ============================================================================
   Migration 008 — what the AI cost, what the lab remembers, and how long a
   transcript lives
   ----------------------------------------------------------------------------
   The Tutoring side of the AI-seam work (phases A, C and B of the 2026-09-28
   proposal). Three parts, all in the Tutoring schema:

   1. Tutoring.AiSpend
      Running totals of AI usage per (UTC day, provider, feature, model). Until
      now token counts were logged once at Debug level and discarded, so "what did
      the tutor cost last week" was a log-grep. The application aggregates in
      memory and MERGEs into this table about once a minute
      (AiSpendFlushWorker), so the table grows with the number of DISTINCT
      features and models — a few dozen rows a day — not with traffic.

      Deliberately NO learner column: the direct clients only ever see a
      pseudonym, and per-learner cost would be a per-child profile of how much
      help they needed. Per feature answers the operational question.

   2. Tutoring.CircuitAttempts
      The circuit-hints endpoint received the simulator's error codes and stored
      nothing, so two documented rules were dead code: the home screen's "a lab
      error sends today's mission back to the lab", and the tutor's "you've hit
      this one before". One row per hints request, holding CATALOGUE CODES ONLY —
      never the client's message, never anything the child typed.

   3. Retention support
      Migration 005 documented a 90-day transcript purge and nothing ran it. The
      application now does (TutoringRetentionWorker, Tutoring:TranscriptRetentionDays).
      This part adds the index the purge seeks on.

   Order and safety
   * Each part is ONE transaction (XACT_ABORT ON): a failure rolls that part back.
   * Every step is guarded, so the script is safe to re-run.
   * Run with `sqlcmd -b` (or stop on the first error in SSMS).
   * This script contains NO DDL for any other module.

   Cross-module references are plain columns with NO foreign key, the convention
   every module follows: CircuitAttempts.UserId → Users.Users.Id.

   Deploy with the application code of this change. The old code never reads or
   writes these objects, so the script may also go first.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* GATE — the Tutoring schema from 005 must exist. */
IF OBJECT_ID(N'Tutoring.TutorConversations') IS NULL
    THROW 50801, N'008: Tutoring.TutorConversations is required (run 005 first).', 1;
GO


/* ============================================================================
   Part 1 — Tutoring.AiSpend
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Tutoring.AiSpend', N'U') IS NULL
    BEGIN
        CREATE TABLE Tutoring.AiSpend
        (
            Id                  BIGINT IDENTITY(1,1)    NOT NULL,
            -- The UTC day the calls were made.
            SpendDate           DATE                    NOT NULL,
            -- FastApi | Direct — which path answered.
            Provider            NVARCHAR(20)            NOT NULL,
            -- tutor, conversation, circuit-hints, Hints, Hint, EssayEvaluation …
            Feature             NVARCHAR(40)            NOT NULL,
            -- The Claude model id, or 'FastApi' for the external service (which
            -- reports neither a model nor tokens, so its rows count calls only).
            Model               NVARCHAR(80)            NOT NULL,
            Calls               BIGINT                  NOT NULL
                CONSTRAINT DF_AiSpend_Calls DEFAULT (0),
            -- Calls the model's safety classifier declined. Billed like any other.
            Refusals            BIGINT                  NOT NULL
                CONSTRAINT DF_AiSpend_Refusals DEFAULT (0),
            InputTokens         BIGINT                  NOT NULL
                CONSTRAINT DF_AiSpend_InputTokens DEFAULT (0),
            OutputTokens        BIGINT                  NOT NULL
                CONSTRAINT DF_AiSpend_OutputTokens DEFAULT (0),
            CacheReadTokens     BIGINT                  NOT NULL
                CONSTRAINT DF_AiSpend_CacheReadTokens DEFAULT (0),
            CacheWriteTokens    BIGINT                  NOT NULL
                CONSTRAINT DF_AiSpend_CacheWriteTokens DEFAULT (0),
            UpdatedAt           DATETIME2(3)            NOT NULL
                CONSTRAINT DF_AiSpend_UpdatedAt DEFAULT (SYSUTCDATETIME()),

            CONSTRAINT PK_AiSpend PRIMARY KEY CLUSTERED (Id),
            -- One running total per key. The application MERGEs WITH (HOLDLOCK) into
            -- it, so two instances flushing the same key both land.
            CONSTRAINT UQ_AiSpend_Day_Provider_Feature_Model
                UNIQUE (SpendDate, Provider, Feature, Model),
            CONSTRAINT CK_AiSpend_Provider CHECK (Provider IN (N'FastApi', N'Direct')),
            CONSTRAINT CK_AiSpend_NonNegative
                CHECK (Calls >= 0 AND Refusals >= 0 AND InputTokens >= 0 AND OutputTokens >= 0
                   AND CacheReadTokens >= 0 AND CacheWriteTokens >= 0)
        );
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 2 — Tutoring.CircuitAttempts
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Tutoring.CircuitAttempts', N'U') IS NULL
    BEGIN
        CREATE TABLE Tutoring.CircuitAttempts
        (
            Id              BIGINT IDENTITY(1,1)    NOT NULL,
            -- Cross-module, no FK (see header).
            UserId          UNIQUEIDENTIFIER        NOT NULL,
            -- What they were building, as the app named it.
            Concept         NVARCHAR(100)           NOT NULL,
            -- Catalogue codes (Shared.Tutoring.CircuitErrorCatalogue), comma-separated,
            -- in the order reported, no duplicates. One value because it is only ever
            -- read whole and never searched by code; bounded at 20 codes × 40 chars.
            ErrorCodes      NVARCHAR(900)           NOT NULL,
            -- Whether hints were produced for it.
            HintsGiven      BIT                     NOT NULL
                CONSTRAINT DF_CircuitAttempts_HintsGiven DEFAULT (0),
            CreatedAt       DATETIME2(3)            NOT NULL
                CONSTRAINT DF_CircuitAttempts_CreatedAt DEFAULT (SYSUTCDATETIME()),

            CONSTRAINT PK_CircuitAttempts PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT CK_CircuitAttempts_ErrorCodes CHECK (LEN(ErrorCodes) > 0)
        );

        -- "This learner's recent attempts" — the only read.
        CREATE INDEX IX_CircuitAttempts_UserId_CreatedAt
            ON Tutoring.CircuitAttempts (UserId, CreatedAt);

        -- The retention purge's seek: oldest first, across all learners.
        CREATE INDEX IX_CircuitAttempts_CreatedAt
            ON Tutoring.CircuitAttempts (CreatedAt);
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 3 — the transcript purge's index

   The purge deletes finished and abandoned dialogues whose CompletedAt is older
   than the retention period, oldest first, in batches. CompletedAt IS NOT NULL is
   exactly "not Active" (CK_TutorConversations_CompletedMatchesStatus), so the
   filter keeps active dialogues — which are never purged — out of the index.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_TutorConversations_CompletedAt'
                     AND object_id = OBJECT_ID(N'Tutoring.TutorConversations'))
        CREATE INDEX IX_TutorConversations_CompletedAt
            ON Tutoring.TutorConversations (CompletedAt)
            INCLUDE (Status)
            WHERE CompletedAt IS NOT NULL;

COMMIT TRANSACTION;
GO


/* ============================================================================
   Verification — prints what should now be true. Nothing is changed here.
   ========================================================================== */

PRINT N'--- 008 verification ---';

SELECT name FROM sys.tables
WHERE  schema_id = SCHEMA_ID(N'Tutoring') AND name IN (N'AiSpend', N'CircuitAttempts');
-- Expected: both.

SELECT name FROM sys.indexes
WHERE  name IN (N'UQ_AiSpend_Day_Provider_Feature_Model',
                N'IX_CircuitAttempts_UserId_CreatedAt',
                N'IX_CircuitAttempts_CreatedAt',
                N'IX_TutorConversations_CompletedAt');
-- Expected: all four.

PRINT N'--- 008 done ---';
GO
