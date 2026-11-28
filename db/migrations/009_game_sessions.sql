/* ============================================================================
   Migration 009 — Gamification.GameSessions
   ----------------------------------------------------------------------------
   One row per game a learner plays: started, then finished or abandoned.

   WHY
   ---
   The AI recommendations have always accepted game_history and practice_history,
   and the game recommendation's prompt says "don't offer the game they just
   played" — but nothing recorded a game, so both fields were always empty and
   the rule was dead. This table is the producer. It lives in Gamification, not
   in a module of its own, because a finished game pays Sparks through the same
   idempotent ledger (SparkTransactions, ReferenceKey "game:{id}") as lessons and
   quizzes do.

   The score is the APP'S report — the game runs on the device. So nothing of
   value hangs on it: Sparks are paid for finishing, within a daily cap and above
   a minimum play time measured by the SERVER (StartedAt → FinishedAt).

   Safe to re-run: every object is created only if it is missing.
   This script contains NO DDL for any other module. UserId → Users.Users.Id is a
   plain column with no foreign key, the convention every module follows.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF SCHEMA_ID(N'Gamification') IS NULL
    THROW 50901, N'009: the Gamification schema is required (run 004 first).', 1;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Gamification.GameSessions', N'U') IS NULL
    BEGIN
        CREATE TABLE Gamification.GameSessions
        (
            Id               BIGINT IDENTITY(1,1)    NOT NULL,
            -- Cross-module, no FK (see header).
            UserId           UNIQUEIDENTIFIER        NOT NULL,
            -- One of the AI's game types: matching, memory, sort, find_mistake,
            -- component_catch, circuit_builder, drag_drop. Validated by the
            -- application against Shared.Tutoring.Contracts.AiGameTypes.
            GameType         NVARCHAR(30)            NOT NULL,
            -- game | practice — whether it was offered as play or as practice.
            Mode             NVARCHAR(10)            NOT NULL,
            Concept          NVARCHAR(100)           NULL,
            Status           NVARCHAR(12)            NOT NULL,
            StartedAt        DATETIME2(3)            NOT NULL
                CONSTRAINT DF_GameSessions_StartedAt DEFAULT (SYSUTCDATETIME()),
            FinishedAt       DATETIME2(3)            NULL,
            ScorePercentage  TINYINT                 NULL,
            CorrectAnswers   SMALLINT                NULL,
            TotalQuestions   SMALLINT                NULL,
            -- Server-measured play time; what the reward's minimum is checked against.
            DurationSeconds  INT                     NULL,
            -- What finishing paid: 0 under the daily cap or the minimum play time.
            SparksEarned     INT                     NOT NULL
                CONSTRAINT DF_GameSessions_SparksEarned DEFAULT (0),
            -- A double-tapped Finish cannot pay twice.
            RowVersion       ROWVERSION              NOT NULL,

            CONSTRAINT PK_GameSessions PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT CK_GameSessions_Status
                CHECK (Status IN (N'InProgress', N'Finished', N'Abandoned')),
            CONSTRAINT CK_GameSessions_Mode CHECK (Mode IN (N'game', N'practice')),
            CONSTRAINT CK_GameSessions_Score CHECK (ScorePercentage IS NULL OR ScorePercentage <= 100),
            CONSTRAINT CK_GameSessions_Answers
                CHECK (CorrectAnswers IS NULL OR TotalQuestions IS NULL OR CorrectAnswers <= TotalQuestions),
            CONSTRAINT CK_GameSessions_SparksEarned CHECK (SparksEarned >= 0),
            -- A finished session has its end and its result; an unfinished one has no result.
            CONSTRAINT CK_GameSessions_FinishedIsComplete
                CHECK ((Status = N'Finished' AND FinishedAt IS NOT NULL AND ScorePercentage IS NOT NULL)
                    OR (Status <> N'Finished' AND ScorePercentage IS NULL))
        );

        -- History, the daily reward cap and the recommendations all read
        -- "this learner's recent sessions".
        CREATE INDEX IX_GameSessions_UserId_StartedAt
            ON Gamification.GameSessions (UserId, StartedAt);
    END

COMMIT TRANSACTION;
GO

PRINT N'009: Gamification.GameSessions is in place.';
GO
