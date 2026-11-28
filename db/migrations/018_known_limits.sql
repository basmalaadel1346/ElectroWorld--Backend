/* ============================================================================
   Migration 018 — indexes for the 2026-10-06 known-limits fixes
   ----------------------------------------------------------------------------
   No table, column or constraint changes. The fixes themselves are code; three
   of them added a query that runs often enough to need its own index:

   1. LessonContents.MediaUrl — IX_LessonContents_MediaUrl.
      Protected media now serves a lesson's image only to someone who may open
      that lesson: a learner who can see it, or an admin responsible for it.
      Before, any signed-in user who knew a DRAFT lesson's image URL could fetch
      it. Every GET /uploads/... therefore asks "which lessons show this file?",
      and MediaUrl had no index — that would be a scan of every content block on
      every image a screen loads. Filtered on IS NOT NULL (text blocks have no
      file) and covering LessonId, so the question is one seek.

   2. GameSessions — IX_GameSessions_InProgress_StartedAt.
      A new background sweep closes sessions left InProgress past
      Gamification:GameSessionMaxMinutes; before, a learner who never came back
      left them open for ever. Filtered on Status = 'InProgress', so the index
      holds only the few open sessions and the sweep never reads the history.

   3. GameSessions — IX_GameSessions_StartedAt.
      The new retention purge deletes sessions started more than
      Gamification:GameSessionRetentionDays ago (default 365, 0 = keep), oldest
      first, in batches. The existing IX_GameSessions_UserId_StartedAt leads
      with UserId and cannot serve a cross-learner date range.

   Order and safety: each part is one transaction (XACT_ABORT ON); every index
   is created only if it is missing, so the script is safe to re-run. Indexes
   only — nothing to backfill, nothing that can fail on existing data.
   LearningContent and Gamification schemas; no cross-module object.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'LearningContent.LessonContents', N'U') IS NULL
    THROW 51801, N'018: LearningContent.LessonContents is missing (run the LearningContent baseline first).', 1;
GO

IF OBJECT_ID(N'Gamification.GameSessions', N'U') IS NULL
    THROW 51802, N'018: Gamification.GameSessions is missing (run 009 first).', 1;
GO

/* ============================================================================
   Part 1 — "which lesson shows this file?" (protected media)
   ========================================================================== */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_LessonContents_MediaUrl'
                     AND object_id = OBJECT_ID(N'LearningContent.LessonContents'))
        CREATE INDEX IX_LessonContents_MediaUrl
            ON LearningContent.LessonContents (MediaUrl)
            INCLUDE (LessonId)
            WHERE MediaUrl IS NOT NULL;

COMMIT TRANSACTION;
GO

/* ============================================================================
   Part 2 — the game-session sweep and retention purge
   ========================================================================== */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    -- Only the open sessions: what the stale-session sweep looks for.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_GameSessions_InProgress_StartedAt'
                     AND object_id = OBJECT_ID(N'Gamification.GameSessions'))
        CREATE INDEX IX_GameSessions_InProgress_StartedAt
            ON Gamification.GameSessions (StartedAt)
            WHERE Status = N'InProgress';

    -- Every session by age: what the retention purge deletes, oldest first.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_GameSessions_StartedAt'
                     AND object_id = OBJECT_ID(N'Gamification.GameSessions'))
        CREATE INDEX IX_GameSessions_StartedAt
            ON Gamification.GameSessions (StartedAt);

COMMIT TRANSACTION;
GO

PRINT N'018: lesson images are looked up by URL; stale game sessions are swept and old ones purged by index.';
GO
