/* ============================================================================
   Migration 014 — University admins author their own university's quizzes;
                   an imported quiz is created once
   ----------------------------------------------------------------------------
   1. University admins and quizzes: NO schema change.
      A content import (012) creates its questions as an INACTIVE lesson quiz of
      INACTIVE questions. Until now only the Platform admin could open the quiz
      endpoints, so a University admin could import and approve a book but not
      review or activate its questions. The quiz, question and option endpoints
      are now open to both kinds of admin, and a University admin reaches only the
      quizzes bound to a lesson or chapter of their own university. Who owns a
      lesson or chapter is the Content module's answer (Shared.Content.
      IContentScope), asked by id at run time — Quizzes.LessonId / LevelId stay
      plain columns with no foreign key, the convention for every cross-module
      reference, so nothing here touches the LearningContent schema.

   2. Assessment.Quizzes.ImportKey — the idempotency key of an imported quiz.
      Approving an import writes the lessons in one transaction and the quizzes
      AFTER it commits, through Shared.Assessment.IImportedQuestionWriter: the
      quizzes live in another module's tables, so they cannot share that
      transaction. A step that failed half way therefore has to be retried, and a
      retry must not create the same quiz twice. The approver names each quiz
      "import:{jobId}:lesson:{lessonId}"; the writer returns the existing quiz
      when the key is already there. The filtered unique index makes that true
      even for two retries racing each other. Every quiz created by hand keeps
      ImportKey NULL, which the filter leaves out of the index entirely.

   Order and safety
   * Each part is ONE transaction (XACT_ABORT ON). Every step is guarded, so the
     script is safe to re-run. Run with `sqlcmd -b`.
   * The column and its index are in separate batches: a batch that adds a column
     cannot also compile a statement that names it.
   * Assessment schema only.
   ========================================================================== */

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
