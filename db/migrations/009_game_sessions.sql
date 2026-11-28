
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
