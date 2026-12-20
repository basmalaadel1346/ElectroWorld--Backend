/* ============================================================================
   Migration 020 — the XP multiplier an attempt earned its points under
   ----------------------------------------------------------------------------
   A double-XP boost is sold in the shop (Gamification.ShopItems, code
   double_xp_15, Multiplier 2, 15 minutes) and stored in
   Gamification.LearnerBoosts, but nothing ever read it: XP is derived from the
   attempt history (Assessment.QuizAttemptQuestions.Points), so the multiplier
   had nowhere to live once the boost window closed.

   So it is frozen on the attempt, the same way Points and CorrectOptionId are
   frozen: what the child earned does not change when the boost expires, and a
   later change to the shop item does not rewrite past progress. XP for an
   attempt is Points x XpMultiplier.

   The multiplier is decided when the attempt is submitted, from the boost rows
   (which stay after expiry), and it counts when either the boost was running
   when the attempt started and the submit landed within
   Gamification:BoostFinishGraceMinutes of its expiry, or the boost was running
   at submit - a quiz bought mid-attempt. Highest multiplier wins.

   1 means "no boost" and is the default, so every existing attempt keeps
   exactly the XP it already shows. Sparks are untouched: the item is sold as
   double XP, and a boost does not change the streak either.

   Order and safety: one transaction (XACT_ABORT ON); the column and the check
   are added only when they are missing, so the script is safe to re-run.
   Assessment schema only; no cross-module object.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'Assessment.QuizAttempts', N'U') IS NULL
    THROW 52001, N'020: Assessment.QuizAttempts is missing (run the Assessment baseline first).', 1;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'Assessment.QuizAttempts', N'XpMultiplier') IS NULL
        ALTER TABLE Assessment.QuizAttempts
            ADD XpMultiplier INT NOT NULL
                CONSTRAINT DF_QuizAttempts_XpMultiplier DEFAULT (1);

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
                   WHERE name = N'CK_QuizAttempts_XpMultiplier'
                     AND parent_object_id = OBJECT_ID(N'Assessment.QuizAttempts'))
        EXEC(N'ALTER TABLE Assessment.QuizAttempts
               ADD CONSTRAINT CK_QuizAttempts_XpMultiplier CHECK (XpMultiplier >= 1);');
COMMIT TRANSACTION;
GO

PRINT N'020: an attempt remembers the XP multiplier it was submitted under.';
GO
