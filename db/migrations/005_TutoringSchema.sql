/* ============================================================================
   005_TutoringSchema.sql — the Tutoring schema, from nothing
   ----------------------------------------------------------------------------
   Backs the AI tutoring features: the tutor, the turn-by-turn dialogue, circuit
   hints, project help and the two recommendation endpoints.

   Two things live here, and it is worth being clear about why each one needs a
   table at all — a naive reading of "the AI service is stateless" suggests
   neither does.

   1. TutorConversations / TutorConversationTurns
      The AI service keeps NO state: every turn of a dialogue must resend the
      question it asked, the feedback it gave and the turn number. Without a
      stored thread, turn 2 is indistinguishable from turn 1 and a dialogue can
      never progress. The turn table's unique (conversation, turn) is also what
      makes a double-tapped "Send" idempotent instead of a second paid call.

   2. AiUsageCounters
      A SECURITY control. Every AI endpoint is authenticated, takes free text and
      costs money per call — there is no cheaper denial-of-service against a
      model-backed product than a loop on its most expensive endpoint, and the
      victim is the bill. The budget is CLAIMED before each call under the row's
      RowVersion, so concurrent requests cannot all pass one "have you used too
      much?" check and all spend.

   This script contains NO DDL for any other module.

   Cross-module references are plain columns with NO foreign key, by design — the
   same convention Assessment and Gamification use:
       TutorConversations.UserId, AiUsageCounters.UserId → Users.Users.Id
       TutorConversations.LessonId                       → LearningContent.Lessons.Id

   ⚠️ PRIVACY. TutorConversationTurns.ChildAnswer and .AiQuestion hold a child's
   own words and the model's replies to them. They exist because the dialogue
   cannot continue without them, and they are the most sensitive rows in the
   database. They are never written to a log, never put in an error message, and
   never leave the module except in the AI call they belong to. Any retention
   policy the product adopts should start here — see the note at the end of this
   script for the one-statement purge.

   Safe to re-run: every object is created only if it is missing.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF SCHEMA_ID(N'Tutoring') IS NULL
    EXEC(N'CREATE SCHEMA Tutoring');
GO


/* ============================================================================
   TutorConversations — one tutoring dialogue.
   ========================================================================== */

IF OBJECT_ID(N'Tutoring.TutorConversations') IS NULL
BEGIN
    CREATE TABLE Tutoring.TutorConversations
    (
        Id                  BIGINT IDENTITY(1,1)    NOT NULL,
        -- Cross-module, no FK (see header).
        UserId              UNIQUEIDENTIFIER        NOT NULL,
        LessonId            INT                     NULL,
        -- Frozen at the start: the AI is resent this exact string every turn, and a
        -- lesson renamed mid-dialogue would make the thread incoherent to the model.
        LessonTitle         NVARCHAR(200)           NOT NULL,
        Topic               NVARCHAR(100)           NOT NULL,
        LearningObjective   NVARCHAR(500)           NULL,
        -- The dialogue is conducted in one language; it cannot change mid-thread.
        LanguageCode        NVARCHAR(5)             NOT NULL,
        LearningLevel       TINYINT                 NOT NULL,
        Status              NVARCHAR(20)            NOT NULL
            CONSTRAINT DF_TutorConversations_Status DEFAULT ('Active'),
        TurnsTaken          SMALLINT                NOT NULL
            CONSTRAINT DF_TutorConversations_TurnsTaken DEFAULT (0),
        ConceptUnderstood   BIT                     NOT NULL
            CONSTRAINT DF_TutorConversations_ConceptUnderstood DEFAULT (0),
        -- ⚠️ Model-authored text shown to a child. See the privacy note above.
        PendingQuestion     NVARCHAR(1000)          NULL,
        LastFeedback        NVARCHAR(2000)          NULL,
        StartedAt           DATETIME2(3)            NOT NULL
            CONSTRAINT DF_TutorConversations_StartedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt           DATETIME2(3)            NOT NULL
            CONSTRAINT DF_TutorConversations_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        CompletedAt         DATETIME2(3)            NULL,
        -- Makes "take the next turn" happen exactly once: two taps on Send cannot
        -- both advance the thread.
        RowVersion          ROWVERSION              NOT NULL,

        CONSTRAINT PK_TutorConversations PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT CK_TutorConversations_Status
            CHECK (Status IN ('Active', 'Finished', 'Abandoned')),
        CONSTRAINT CK_TutorConversations_LearningLevel CHECK (LearningLevel IN (1, 2)),
        CONSTRAINT CK_TutorConversations_TurnsTaken CHECK (TurnsTaken >= 0),
        -- A finished dialogue has an end; an active one does not.
        CONSTRAINT CK_TutorConversations_CompletedMatchesStatus
            CHECK ((Status = 'Active' AND CompletedAt IS NULL)
                OR (Status <> 'Active' AND CompletedAt IS NOT NULL))
    );

    -- One OPEN dialogue per learner. A product decision as much as a cost control:
    -- a child holding three half-finished dialogues learns from none of them, and
    -- each turn is a model call. FILTERED, so finished and abandoned threads never
    -- block a new one.
    CREATE UNIQUE INDEX UQ_TutorConversations_OneActivePerUser
        ON Tutoring.TutorConversations (UserId)
        WHERE Status = N'Active';

    CREATE INDEX IX_TutorConversations_UserId_StartedAt
        ON Tutoring.TutorConversations (UserId, StartedAt);
END
GO


/* ============================================================================
   TutorConversationTurns — one exchange within a dialogue.
   ========================================================================== */

IF OBJECT_ID(N'Tutoring.TutorConversationTurns') IS NULL
BEGIN
    CREATE TABLE Tutoring.TutorConversationTurns
    (
        Id                      BIGINT IDENTITY(1,1)    NOT NULL,
        TutorConversationId     BIGINT                  NOT NULL,
        TurnNumber              SMALLINT                NOT NULL,
        -- ⚠️ ChildAnswer is a child's own words. See the privacy note in the header.
        AiQuestion              NVARCHAR(1000)          NULL,
        ChildAnswer             NVARCHAR(2000)          NULL,
        Feedback                NVARCHAR(2000)          NULL,
        AnswerEvaluation        NVARCHAR(20)            NULL,
        NextAction              NVARCHAR(20)            NULL,
        NextQuestion            NVARCHAR(1000)          NULL,
        ConceptUnderstood       BIT                     NOT NULL
            CONSTRAINT DF_TutorConversationTurns_ConceptUnderstood DEFAULT (0),
        -- What the AI reported with its judgement. Monitoring only: it never decides
        -- whether the turn counts.
        Confidence              DECIMAL(3,2)            NULL,
        -- True when this turn is the service's fallback rather than a real exchange.
        -- Counted, because a dialogue that is mostly fallbacks is not a dialogue.
        FallbackRequired        BIT                     NOT NULL
            CONSTRAINT DF_TutorConversationTurns_FallbackRequired DEFAULT (0),
        CreatedAt               DATETIME2(3)            NOT NULL
            CONSTRAINT DF_TutorConversationTurns_CreatedAt DEFAULT (SYSUTCDATETIME()),

        CONSTRAINT PK_TutorConversationTurns PRIMARY KEY CLUSTERED (Id),
        -- What makes a double-tapped "Send" harmless: the second insert of the same
        -- turn number loses here, and the application reports the turn that was
        -- saved instead of paying for a second model call.
        CONSTRAINT UQ_TutorConversationTurns_ConversationId_TurnNumber
            UNIQUE (TutorConversationId, TurnNumber),
        CONSTRAINT FK_TutorConversationTurns_TutorConversations
            FOREIGN KEY (TutorConversationId)
            REFERENCES Tutoring.TutorConversations (Id) ON DELETE CASCADE,
        CONSTRAINT CK_TutorConversationTurns_TurnNumber CHECK (TurnNumber > 0),
        CONSTRAINT CK_TutorConversationTurns_Confidence
            CHECK (Confidence IS NULL OR Confidence BETWEEN 0 AND 1)
    );
END
GO


/* ============================================================================
   AiUsageCounters — one learner's call budget for one feature.

   One row per (learner, feature): the windows roll over IN PLACE, so this table
   never grows with traffic. A rolling call log would be more precise about window
   edges and would grow without bound; for a per-child budget the bucket is the
   right trade.
   ========================================================================== */

IF OBJECT_ID(N'Tutoring.AiUsageCounters') IS NULL
BEGIN
    CREATE TABLE Tutoring.AiUsageCounters
    (
        Id                      BIGINT IDENTITY(1,1)    NOT NULL,
        -- Cross-module, no FK (see header).
        UserId                  UNIQUEIDENTIFIER        NOT NULL,
        Feature                 NVARCHAR(30)            NOT NULL,
        -- The minute bucket stops a script: a child cannot ask six real questions a
        -- minute, so anything that can is not a child.
        MinuteWindowStartedAt   DATETIME2(3)            NOT NULL,
        MinuteCalls             SMALLINT                NOT NULL
            CONSTRAINT DF_AiUsageCounters_MinuteCalls DEFAULT (0),
        -- The day bucket stops sustained abuse that stays under the burst limit.
        DayWindowStartedAt      DATETIME2(3)            NOT NULL,
        DayCalls                INT                     NOT NULL
            CONSTRAINT DF_AiUsageCounters_DayCalls DEFAULT (0),
        -- Never reset: capacity planning and cost attribution.
        TotalCalls              BIGINT                  NOT NULL
            CONSTRAINT DF_AiUsageCounters_TotalCalls DEFAULT (0),
        -- Times the service refused today as unsafe or out of scope. Counted WITHOUT
        -- the text that caused it: the number is the signal worth acting on, and
        -- keeping a transcript of what a child tried to ask would be a worse
        -- liability than the problem it detects.
        RefusalsToday           INT                     NOT NULL
            CONSTRAINT DF_AiUsageCounters_RefusalsToday DEFAULT (0),
        UpdatedAt               DATETIME2(3)            NOT NULL
            CONSTRAINT DF_AiUsageCounters_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        -- Makes the read-modify-write of a budget safe: two simultaneous calls cannot
        -- both see the same remaining allowance.
        RowVersion              ROWVERSION              NOT NULL,

        CONSTRAINT PK_AiUsageCounters PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_AiUsageCounters_UserId_Feature UNIQUE (UserId, Feature),
        CONSTRAINT CK_AiUsageCounters_MinuteCalls CHECK (MinuteCalls >= 0),
        CONSTRAINT CK_AiUsageCounters_DayCalls CHECK (DayCalls >= 0),
        CONSTRAINT CK_AiUsageCounters_TotalCalls CHECK (TotalCalls >= 0),
        CONSTRAINT CK_AiUsageCounters_RefusalsToday CHECK (RefusalsToday >= 0)
    );
END
GO

PRINT N'005: the Tutoring schema is in place.';
GO


/* ============================================================================
   RETENTION (not run here — a product decision, not a schema one)

   TutorConversationTurns is the only place in this database that stores a
   child's free text. Nothing in the application needs a finished dialogue after
   the child has moved on, so the conservative default is to keep them only as
   long as they are useful for support and then delete them.

   To purge finished and abandoned dialogues older than 90 days — the turns go
   with them through ON DELETE CASCADE:

       DELETE TOP (1000) FROM Tutoring.TutorConversations
       WHERE Status <> N'Active'
         AND CompletedAt < DATEADD(DAY, -90, SYSUTCDATETIME());

   Run it in a loop until it affects 0 rows. Decide the number with whoever owns
   the privacy policy; 90 days is a starting point, not a recommendation.
   ========================================================================== */
