
USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'Assessment.Quizzes') IS NULL
    THROW 51401, N'014: Assessment.Quizzes is required (run 000 first).', 1;
GO


/* ============================================================================
   Part 1 — Quizzes.ImportKey
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    -- "import:{jobId}:lesson:{lessonId}" — 100 characters leave ample room.
    IF COL_LENGTH(N'Assessment.Quizzes', N'ImportKey') IS NULL
        ALTER TABLE Assessment.Quizzes ADD ImportKey NVARCHAR(100) NULL;

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 2 — one quiz per import key
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    -- Filtered: hand-made quizzes (NULL) are not keyed and never collide.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'UQ_Quizzes_ImportKey'
                     AND object_id = OBJECT_ID(N'Assessment.Quizzes'))
        CREATE UNIQUE INDEX UQ_Quizzes_ImportKey
            ON Assessment.Quizzes (ImportKey)
            WHERE ImportKey IS NOT NULL;

COMMIT TRANSACTION;
GO

PRINT N'014: imported quizzes are keyed; University admins author their own university''s quizzes.';
GO
