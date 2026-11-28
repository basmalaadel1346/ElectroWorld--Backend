/* ============================================================================
   Migration 007 — a level as a CHAPTER, taught three ways, and skippable by the
                   student's own word
   ----------------------------------------------------------------------------
   Everything in this script exists to support one sentence about how a university
   course is actually taught:

     A level is a chapter, and the chapter is taught three times over — from the
     book, from the tutorial section, and from the lecture. They are the same
     material said three ways, so finishing ANY ONE of them finishes the chapter.

   ------------------------------------------------------------------------------
   WHY THE EXISTING TABLES COULD NOT SAY THAT
   ------------------------------------------------------------------------------
   Progress was per lesson, and gating was "the next lesson opens when the previous
   lesson's quiz is passed, in level order". Put three presentations of one chapter
   into one level and that rule produces the wrong course: a student reading the
   lecture notes would have to work through the book's lessons and the section's
   lessons first, because they sort earlier. Three parallel paths would have become
   one long queue through the same material three times.

   Two things were missing:

   1. A lesson had no way to say WHICH presentation it belongs to. → Lessons.ChapterSource
   2. Nothing could say "this chapter is satisfied", as a fact separate from which
      lessons happen to be ticked. → LearningContent.ChapterCompletions

   With both, the gate becomes "the next lesson in MY SOURCE opens when the previous
   one in my source is passed", and the chapter unlocks the next chapter.

   ------------------------------------------------------------------------------
   AND WHY A STUDENT MAY SIMPLY SAY THEY ARE DONE
   ------------------------------------------------------------------------------
   Tracks.AllowsSelfDeclaredSkip turns on an unverified skip: no quiz, no lessons,
   the student's word.

   That is deliberate, not a loophole. The learner this is for has already covered
   the chapter in their own lectures, and possibly holds a grade in it. Making them
   re-sit it — or pass a skip quiz on material they were examined on last term — is
   a reason to close the app, not a reason to study. So they may say so, it is
   recorded as UNVERIFIED (IsSelfDeclared = 1, CompletedVia = 'self'), and they can
   undo it the moment the next chapter turns out to depend on something they missed.

   It is OFF for the kids track, and that is equally deliberate: an eight-year-old
   tapping "I already know this" is not a statement about what they know, and the
   gamified ladder only works if its order is real.

   ------------------------------------------------------------------------------
   PARTS
   ------------------------------------------------------------------------------
   1. Tracks.UsesChapters, Tracks.AllowsSelfDeclaredSkip   the two policy flags,
                                                           seeded per track
   2. Lessons.ChapterSource                                book | section | lecture
   3. LearningContent.ChapterCompletions                   one chapter, one row
   4. Verification                                         what should now be true

   Order and safety
   * Each part is ONE transaction (XACT_ABORT ON): a failure rolls that part back.
   * Every step is guarded, so the script is safe to re-run.
   * Run with `sqlcmd -b` (or stop on the first error in SSMS).

   Nothing here is destructive and nothing existing changes meaning: every current
   row gets ChapterSource = NULL and every current track gets UsesChapters = 0, which
   is exactly the behaviour those rows have today. Deploy with the application code
   of this change; the old code ignores all three columns.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO


/* ============================================================================
   Part 1 — the two policy flags on a track

   Both default to 0, so an existing track behaves exactly as it does today and a
   track added later has to opt in rather than inherit chapter semantics silently.

   They are separate flags, and separate from LearnerType, because they answer three
   different questions: who the track is for, whether its levels are chapters, and
   whether its learners may skip on their own word. A professional or adult track
   added later would be non-child without being chapter-shaped.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.Tracks', N'UsesChapters') IS NULL
        ALTER TABLE LearningContent.Tracks
            ADD UsesChapters BIT NOT NULL
                CONSTRAINT DF_Tracks_UsesChapters DEFAULT (0);

    IF COL_LENGTH(N'LearningContent.Tracks', N'AllowsSelfDeclaredSkip') IS NULL
        ALTER TABLE LearningContent.Tracks
            ADD AllowsSelfDeclaredSkip BIT NOT NULL
                CONSTRAINT DF_Tracks_AllowsSelfDeclaredSkip DEFAULT (0);

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    -- The eight university courses are chapter-shaped and allow the self-declared
    -- skip. Matched on Code, never on the identity value, so a reseed does not
    -- silently flip the flags on the wrong track.
    UPDATE LearningContent.Tracks
    SET UsesChapters           = 1,
        AllowsSelfDeclaredSkip = 1
    WHERE Code IN (N'electronics-1', N'electronics-2',
                   N'circuits-1',    N'circuits-2',
                   N'control-1',     N'control-2',
                   N'logic-1',       N'logic-2')
      AND (UsesChapters = 0 OR AllowsSelfDeclaredSkip = 0);

    -- Stated rather than left to the default, so the intent survives somebody
    -- changing the default later: the kids ladder has no chapters and no skipping.
    UPDATE LearningContent.Tracks
    SET UsesChapters           = 0,
        AllowsSelfDeclaredSkip = 0
    WHERE Code = N'kids'
      AND (UsesChapters = 1 OR AllowsSelfDeclaredSkip = 1);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 2 — which presentation of the chapter a lesson belongs to

   NULL means "not tied to one", which is the right answer for every lesson that
   exists right now: the kids track has no chapters, and a university lesson that
   covers the whole chapter rather than one telling of it is also NULL.

   NULL is therefore also the nullability: a NOT NULL column would force every
   existing lesson into one of three buckets it does not belong to.

   The index matches the order the gate reads in — level, then source, then position
   within the source — because that composite IS the ordering once a level is three
   parallel paths instead of one.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.Lessons', N'ChapterSource') IS NULL
        ALTER TABLE LearningContent.Lessons ADD ChapterSource NVARCHAR(20) NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
                   WHERE name = N'CK_Lessons_ChapterSource')
        ALTER TABLE LearningContent.Lessons
            ADD CONSTRAINT CK_Lessons_ChapterSource
                CHECK (ChapterSource IS NULL
                       OR ChapterSource IN (N'book', N'section', N'lecture'));

    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_Lessons_LevelId_ChapterSource_SortOrder'
                     AND object_id = OBJECT_ID(N'LearningContent.Lessons'))
        CREATE INDEX IX_Lessons_LevelId_ChapterSource_SortOrder
            ON LearningContent.Lessons (LevelId, ChapterSource, SortOrder);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 3 — LearningContent.ChapterCompletions

   One row per (learner, chapter), and the unique index is the whole point: it makes
   "this chapter is done" a SINGLE fact, whichever of the three sources produced it.
   That single fact is what lets the other two sources become optional, and what
   unlocks the next chapter.

   CompletedVia keeps the history that the boolean throws away — read from the book,
   passed the skip quiz, placed above it, or simply said so. IsSelfDeclared is the
   same information as a boolean because "show me all unverified progress" should be
   an index-friendly query, not a string comparison against a set that will grow.

   The second check constraint keeps the two honest: 'self' and only 'self' may be
   self-declared. Without it a row could claim both that a quiz was passed and that
   the learner asserted it, and any report on unverified progress would be a lie.

   UserId carries NO foreign key — the cross-module convention used throughout this
   codebase. LevelId does, because both tables live in LearningContent.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.ChapterCompletions', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.ChapterCompletions
        (
            Id             INT              IDENTITY(1,1) NOT NULL,
            UserId         UNIQUEIDENTIFIER NOT NULL,
            LevelId        INT              NOT NULL,
            CompletedVia   NVARCHAR(20)     NOT NULL,
            IsSelfDeclared BIT              NOT NULL
                CONSTRAINT DF_ChapterCompletions_IsSelfDeclared DEFAULT (0),
            CompletedAt    DATETIME2(7)     NOT NULL
                CONSTRAINT DF_ChapterCompletions_CompletedAt DEFAULT (SYSUTCDATETIME()),
            RowVersion     ROWVERSION       NOT NULL,

            CONSTRAINT PK_ChapterCompletions PRIMARY KEY CLUSTERED (Id),

            CONSTRAINT FK_ChapterCompletions_Levels FOREIGN KEY (LevelId)
                REFERENCES LearningContent.Levels (Id),

            -- Mirrors ContentDA.Entities.ChapterCompletionSources and
            -- Shared.Content.ChapterCompletionReasons. All three change together;
            -- this constraint is what catches it when they do not.
            CONSTRAINT CK_ChapterCompletions_CompletedVia
                CHECK (CompletedVia IN (N'book', N'section', N'lecture',
                                        N'quiz', N'placement', N'self')),

            CONSTRAINT CK_ChapterCompletions_SelfDeclaredMatchesSource
                CHECK ((CompletedVia =  N'self' AND IsSelfDeclared = 1)
                    OR (CompletedVia <> N'self' AND IsSelfDeclared = 0))
        );
    END

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    -- One chapter, one completion. This is the constraint the whole feature rests on.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'UQ_ChapterCompletions_UserId_LevelId'
                     AND object_id = OBJECT_ID(N'LearningContent.ChapterCompletions'))
        CREATE UNIQUE INDEX UQ_ChapterCompletions_UserId_LevelId
            ON LearningContent.ChapterCompletions (UserId, LevelId);

    -- "Which chapters has this learner finished" is the read on the hot path of
    -- every lesson-gate and chapter-map request, and it wants CompletedVia without
    -- a lookup.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_ChapterCompletions_UserId'
                     AND object_id = OBJECT_ID(N'LearningContent.ChapterCompletions'))
        CREATE INDEX IX_ChapterCompletions_UserId
            ON LearningContent.ChapterCompletions (UserId)
            INCLUDE (LevelId, CompletedVia, IsSelfDeclared);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 4 — verification

   Prints what should now be true. Nothing is changed here.
   ========================================================================== */

PRINT N'--- 007 verification ---';

SELECT Code, LearnerType, UsesChapters, AllowsSelfDeclaredSkip
FROM   LearningContent.Tracks
ORDER  BY LearnerType, SortOrder;
-- Expected: kids → 0, 0.  The eight university courses → 1, 1.

SELECT ChapterSource, COUNT(*) AS Lessons
FROM   LearningContent.Lessons
GROUP  BY ChapterSource;
-- Expected right after this migration: one row, ChapterSource = NULL, holding every
-- existing lesson. Authoring the three sources is content work, not a migration.

SELECT COUNT(*) AS ChapterCompletions FROM LearningContent.ChapterCompletions;
-- Expected: 0. Rows appear as learners finish a source, pass a skip quiz, are placed
-- above a chapter, or declare one complete themselves.

SELECT name FROM sys.check_constraints
WHERE  name IN (N'CK_Lessons_ChapterSource',
                N'CK_ChapterCompletions_CompletedVia',
                N'CK_ChapterCompletions_SelfDeclaredMatchesSource');
-- Expected: all three.

SELECT name FROM sys.indexes
WHERE  name IN (N'IX_Lessons_LevelId_ChapterSource_SortOrder',
                N'UQ_ChapterCompletions_UserId_LevelId',
                N'IX_ChapterCompletions_UserId');
-- Expected: all three.

PRINT N'--- 007 done ---';
GO
