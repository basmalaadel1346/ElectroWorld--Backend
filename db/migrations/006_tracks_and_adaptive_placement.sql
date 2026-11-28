/* ============================================================================
   Migration 006 — learning tracks, and placement that fits in 20 questions
   ----------------------------------------------------------------------------
   Two changes that are really one, which is why they share a script: placement
   becomes adaptive, and it becomes per TRACK. Neither works without the other —
   an adaptive test needs a bounded ladder to bisect, and a track is that ladder.

   ⚠️ This script touches TWO schemas (LearningContent and Assessment). That is a
   deliberate exception to the one-module-per-script convention: the placement
   rows and the tracks they point at have to change together or a placement would
   briefly belong to no curriculum.

   ------------------------------------------------------------------------------
   WHY
   ------------------------------------------------------------------------------
   The placement test sampled EVERY level, four questions each. With three levels
   that is twelve questions and fine. With forty it is a hundred and sixty
   questions standing between a new learner and the app, which in practice means
   the test is never completed — so a feature meant to help a learner start
   becomes the thing that stops them.

   Capping the old design would not have helped: a cap on an exhaustive sweep just
   truncates it somewhere arbitrary. So the test now bisects. Levels are ordered
   and mastery is monotonic, so "the first level not mastered" is a boundary, and a
   boundary is found in about log₂(n) probes — forty levels in roughly six stages,
   eighteen questions, whatever the learner's true level is.

   Tracks exist because the product serves two audiences. A child follows one
   gamified ladder; a university student takes Circuits 1, and may take Logic 1 the
   same term without either course knowing about the other. One global level list
   meant placing both on the same ladder, and adding eight courses to it would have
   made the child's map forty levels long.

   ------------------------------------------------------------------------------
   PARTS
   ------------------------------------------------------------------------------
   1. LearningContent.Tracks           the curricula, seeded with the kids ladder
                                       and eight university courses
   2. Levels.TrackId                   every existing level joins the kids track
   3. LearningContent.LearnerEnrollments  who is following what
   4. Assessment.UserPlacementStages   one probe of the adaptive test
   5. Assessment.UserPlacements        per-track, and records what it cost
   6. In-flight placement attempts     abandoned: they have no stages to resume

   Order and safety
   * Each part is ONE transaction (XACT_ABORT ON): a failure rolls that part back.
   * Every step is guarded, so the script is safe to re-run.
   * Run with `sqlcmd -b` (or stop on the first error in SSMS).

   Deploy together with the application code of this change: the old code has no
   notion of a track, and the new code cannot resume an old-style placement attempt.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* GATE — both schemas must already exist. */
IF OBJECT_ID(N'LearningContent.Levels') IS NULL
   OR OBJECT_ID(N'Assessment.UserPlacements') IS NULL
    THROW 50001, N'006: LearningContent.Levels and Assessment.UserPlacements are both required.', 1;
GO


/* ============================================================================
   Part 1 — Tracks
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.Tracks') IS NULL
    BEGIN
        CREATE TABLE LearningContent.Tracks
        (
            Id          INT IDENTITY(1,1)   NOT NULL,
            -- Stable machine name. Code depends on this, never on the identity value,
            -- so seed data and application logic survive a reseed.
            Code        NVARCHAR(40)        NOT NULL,
            LearnerType NVARCHAR(20)        NOT NULL,
            Title       NVARCHAR(200)       NOT NULL,
            Description NVARCHAR(1000)      NULL,
            SortOrder   INT                 NOT NULL
                CONSTRAINT DF_Tracks_SortOrder DEFAULT (0),
            -- An inactive track keeps working for everyone already enrolled: retiring
            -- a course must not strand the students halfway through it.
            IsActive    BIT                 NOT NULL
                CONSTRAINT DF_Tracks_IsActive DEFAULT (1),
            CreatedAt   DATETIME2(3)        NOT NULL
                CONSTRAINT DF_Tracks_CreatedAt DEFAULT (SYSUTCDATETIME()),

            CONSTRAINT PK_Tracks PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT UQ_Tracks_Code UNIQUE (Code),
            CONSTRAINT CK_Tracks_LearnerType
                CHECK (LearnerType IN ('Child', 'UniversityStudent'))
        );

        CREATE INDEX IX_Tracks_LearnerType_SortOrder
            ON LearningContent.Tracks (LearnerType, SortOrder);
    END

COMMIT TRANSACTION;
GO

-- Seed. Matched on Code, so re-running neither duplicates a track nor overwrites
-- an admin's edits to its title or order.
MERGE LearningContent.Tracks AS target
USING (VALUES
    (N'kids',           N'Child',            N'عالم الكهرباء',   N'رحلة ملعّبة في عالم الكهرباء، مستوى ورا مستوى.', 1),
    (N'electronics-1',  N'UniversityStudent', N'إلكترونيات 1',   NULL, 1),
    (N'electronics-2',  N'UniversityStudent', N'إلكترونيات 2',   NULL, 2),
    (N'circuits-1',     N'UniversityStudent', N'دوائر كهربية 1', NULL, 3),
    (N'circuits-2',     N'UniversityStudent', N'دوائر كهربية 2', NULL, 4),
    (N'control-1',      N'UniversityStudent', N'تحكم 1',         NULL, 5),
    (N'control-2',      N'UniversityStudent', N'تحكم 2',         NULL, 6),
    (N'logic-1',        N'UniversityStudent', N'دوائر منطقية 1', NULL, 7),
    (N'logic-2',        N'UniversityStudent', N'دوائر منطقية 2', NULL, 8)
) AS source (Code, LearnerType, Title, Description, SortOrder)
ON target.Code = source.Code
WHEN NOT MATCHED BY TARGET THEN
    INSERT (Code, LearnerType, Title, Description, SortOrder)
    VALUES (source.Code, source.LearnerType, source.Title, source.Description, source.SortOrder);
GO


/* ============================================================================
   Part 2 — every level belongs to a track

   Existing levels are the kids ladder: that is what they were before tracks, and
   assigning them anywhere else would move content out from under the learners
   already in it.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.Levels', N'TrackId') IS NULL
        ALTER TABLE LearningContent.Levels ADD TrackId INT NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    DECLARE @KidsTrackId INT =
        (SELECT Id FROM LearningContent.Tracks WHERE Code = N'kids');

    IF @KidsTrackId IS NULL
        THROW 50002, N'006: the seeded "kids" track is missing; Part 1 did not complete.', 1;

    -- NULL means a level nobody can reach once the application filters by track, so
    -- the backfill is the point of this part, not a convenience.
    UPDATE LearningContent.Levels
       SET TrackId = @KidsTrackId
     WHERE TrackId IS NULL;

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Levels_Tracks')
        ALTER TABLE LearningContent.Levels
            ADD CONSTRAINT FK_Levels_Tracks FOREIGN KEY (TrackId)
                REFERENCES LearningContent.Tracks (Id);

    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_Levels_TrackId'
                     AND object_id = OBJECT_ID(N'LearningContent.Levels'))
        CREATE INDEX IX_Levels_TrackId ON LearningContent.Levels (TrackId);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 3 — LearnerEnrollments: who is following what
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.LearnerEnrollments') IS NULL
    BEGIN
        CREATE TABLE LearningContent.LearnerEnrollments
        (
            Id          INT IDENTITY(1,1)   NOT NULL,
            -- Cross-module, no FK: the same convention every other user reference uses.
            UserId      UNIQUEIDENTIFIER    NOT NULL,
            -- On the enrolment rather than on the user, because it is a property of the
            -- CHOICE: the same person could be a child on one track and, years later, a
            -- university student on another, and nothing about the old enrolment should
            -- change when they are.
            LearnerType NVARCHAR(20)        NOT NULL,
            TrackId     INT                 NOT NULL,
            -- The track the app opens on. Exactly one per learner.
            IsCurrent   BIT                 NOT NULL
                CONSTRAINT DF_LearnerEnrollments_IsCurrent DEFAULT (1),
            EnrolledAt  DATETIME2(3)        NOT NULL
                CONSTRAINT DF_LearnerEnrollments_EnrolledAt DEFAULT (SYSUTCDATETIME()),
            UpdatedAt   DATETIME2(3)        NOT NULL
                CONSTRAINT DF_LearnerEnrollments_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            -- Makes switching tracks atomic: the old current enrolment is cleared and
            -- the new one set in one write, so two taps cannot leave a learner with
            -- none or two.
            RowVersion  ROWVERSION          NOT NULL,

            CONSTRAINT PK_LearnerEnrollments PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT UQ_LearnerEnrollments_UserId_TrackId UNIQUE (UserId, TrackId),
            -- No ON DELETE: a track somebody is enrolled in cannot be deleted.
            CONSTRAINT FK_LearnerEnrollments_Tracks FOREIGN KEY (TrackId)
                REFERENCES LearningContent.Tracks (Id),
            CONSTRAINT CK_LearnerEnrollments_LearnerType
                CHECK (LearnerType IN ('Child', 'UniversityStudent'))
        );

        -- Exactly one track a learner is currently "in", however many they are enrolled
        -- in. FILTERED, so past enrolments never block a new current one.
        CREATE UNIQUE INDEX UQ_LearnerEnrollments_OneCurrentPerUser
            ON LearningContent.LearnerEnrollments (UserId)
            WHERE IsCurrent = 1;
    END

COMMIT TRANSACTION;
GO

-- Everyone who already has progress or a placement was, by definition, on the kids
-- ladder. Enrolling them now means they are not sent back to the landing page to
-- re-choose something they effectively already chose.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

    DECLARE @KidsTrack INT = (SELECT Id FROM LearningContent.Tracks WHERE Code = N'kids');

    INSERT INTO LearningContent.LearnerEnrollments (UserId, LearnerType, TrackId, IsCurrent)
    SELECT DISTINCT existing.UserId, N'Child', @KidsTrack, 1
      FROM (
            SELECT UserId FROM LearningContent.LearningProgress
            UNION
            SELECT UserId FROM Assessment.UserPlacements
           ) AS existing
     WHERE NOT EXISTS (
               SELECT 1 FROM LearningContent.LearnerEnrollments AS e
                WHERE e.UserId = existing.UserId);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 4 — UserPlacementStages: one probe of the adaptive test

   The backend has to know which questions belong to the stage currently awaiting
   an answer, and it cannot be derived: only WRONG answers are stored, so
   "answered correctly" and "not answered yet" are indistinguishable in
   QuizAttemptMistakes, and the insertion order of snapshot rows is not something
   SQL Server guarantees for a batched insert.

   Making the stage explicit also makes the search state explicit: the bisection is
   a pure function of these rows, so there is no cursor to persist or go stale.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Assessment.UserPlacementStages') IS NULL
    BEGIN
        CREATE TABLE Assessment.UserPlacementStages
        (
            Id              BIGINT IDENTITY(1,1)    NOT NULL,
            QuizAttemptId   BIGINT                  NOT NULL,
            StageNumber     SMALLINT                NOT NULL,
            -- Loose reference to LearningContent.Levels, like Quizzes.LevelId.
            LevelId         INT                     NOT NULL,
            -- The level's position in its track when the stage was created. FROZEN,
            -- because the bisection works in ranks and an admin reordering levels
            -- mid-test would otherwise change what the earlier answers meant.
            LevelRank       SMALLINT                NOT NULL,
            QuestionsAsked  SMALLINT                NOT NULL,
            CorrectAnswers  SMALLINT                NULL,
            TotalPoints     SMALLINT                NOT NULL,
            EarnedPoints    SMALLINT                NULL,
            ScorePercentage DECIMAL(5,2)            NULL,
            -- NULL means the stage is still awaiting an answer — which is how the
            -- service finds the current stage, and why it is nullable rather than
            -- defaulted to 0.
            Mastered        BIT                     NULL,
            CreatedAt       DATETIME2(3)            NOT NULL
                CONSTRAINT DF_UserPlacementStages_CreatedAt DEFAULT (SYSUTCDATETIME()),
            GradedAt        DATETIME2(3)            NULL,

            CONSTRAINT PK_UserPlacementStages PRIMARY KEY CLUSTERED (Id),
            -- One stage per number, and one per level: the bisection never asks about a
            -- level twice, and a repeated "answer this stage" cannot insert a second copy.
            CONSTRAINT UQ_UserPlacementStages_AttemptId_StageNumber
                UNIQUE (QuizAttemptId, StageNumber),
            CONSTRAINT UQ_UserPlacementStages_AttemptId_LevelId
                UNIQUE (QuizAttemptId, LevelId),
            CONSTRAINT FK_UserPlacementStages_QuizAttempts FOREIGN KEY (QuizAttemptId)
                REFERENCES Assessment.QuizAttempts (Id) ON DELETE CASCADE,
            CONSTRAINT CK_UserPlacementStages_StageNumber CHECK (StageNumber > 0),
            CONSTRAINT CK_UserPlacementStages_QuestionsAsked CHECK (QuestionsAsked > 0),
            CONSTRAINT CK_UserPlacementStages_LevelRank CHECK (LevelRank >= 0),
            CONSTRAINT CK_UserPlacementStages_ScorePercentage
                CHECK (ScorePercentage IS NULL OR ScorePercentage BETWEEN 0 AND 100),
            -- Mastered IS NULL marks the stage ungraded, so a graded stage must carry
            -- its whole result and an ungraded one none of it.
            CONSTRAINT CK_UserPlacementStages_GradedIsComplete
                CHECK ((Mastered IS NULL AND CorrectAnswers IS NULL AND EarnedPoints IS NULL
                        AND ScorePercentage IS NULL AND GradedAt IS NULL)
                    OR (Mastered IS NOT NULL AND CorrectAnswers IS NOT NULL AND EarnedPoints IS NOT NULL
                        AND ScorePercentage IS NOT NULL AND GradedAt IS NOT NULL))
        );
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 5 — placement is per track, and records what it cost
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'Assessment.UserPlacements', N'TrackId') IS NULL
        ALTER TABLE Assessment.UserPlacements ADD TrackId INT NULL;

    IF COL_LENGTH(N'Assessment.UserPlacements', N'QuestionsAsked') IS NULL
        ALTER TABLE Assessment.UserPlacements
            ADD QuestionsAsked SMALLINT NOT NULL
                CONSTRAINT DF_UserPlacements_QuestionsAsked DEFAULT (0);

    IF COL_LENGTH(N'Assessment.UserPlacements', N'StoppedAtQuestionLimit') IS NULL
        ALTER TABLE Assessment.UserPlacements
            ADD StoppedAtQuestionLimit BIT NOT NULL
                CONSTRAINT DF_UserPlacements_StoppedAtQuestionLimit DEFAULT (0);

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    -- Separate batch: the column must exist before it can be written or indexed.
    DECLARE @KidsTrack INT = (SELECT Id FROM LearningContent.Tracks WHERE Code = N'kids');

    UPDATE Assessment.UserPlacements
       SET TrackId = @KidsTrack
     WHERE TrackId IS NULL;

    -- One placement per learner PER TRACK. The old one-per-learner rule would have
    -- made a university student's second course unplaceable.
    --
    -- 000 creates the old rule as a UNIQUE CONSTRAINT, which DROP INDEX refuses
    -- (Msg 3723), so a database built from this repository failed here. Fixed
    -- 2026-10-05: drop it as a constraint when it is one, as an index otherwise. A
    -- database where this part already succeeded is unaffected; one where it failed
    -- simply completes on the re-run (the part rolled back as one transaction).
    IF EXISTS (SELECT 1 FROM sys.key_constraints
               WHERE name = N'UQ_UserPlacements_UserId'
                 AND parent_object_id = OBJECT_ID(N'Assessment.UserPlacements'))
        ALTER TABLE Assessment.UserPlacements DROP CONSTRAINT UQ_UserPlacements_UserId;
    ELSE IF EXISTS (SELECT 1 FROM sys.indexes
                    WHERE name = N'UQ_UserPlacements_UserId'
                      AND object_id = OBJECT_ID(N'Assessment.UserPlacements'))
        DROP INDEX UQ_UserPlacements_UserId ON Assessment.UserPlacements;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'UQ_UserPlacements_UserId_TrackId'
                     AND object_id = OBJECT_ID(N'Assessment.UserPlacements'))
        CREATE UNIQUE INDEX UQ_UserPlacements_UserId_TrackId
            ON Assessment.UserPlacements (UserId, TrackId);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 6 — retire placement attempts that are mid-flight

   An old-style attempt holds every level's questions and no stages, so the new
   code can find no stage awaiting an answer and the learner would be stuck on a
   test that cannot be answered OR restarted. Abandoning them lets the learner
   start a fresh, short one — which is the whole point of the change.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    UPDATE a
       SET a.Status = N'Abandoned'
      FROM Assessment.QuizAttempts AS a
      JOIN Assessment.Quizzes      AS q ON q.Id = a.QuizId
     WHERE q.QuizType = N'Placement'
       AND a.Status = N'InProgress';

COMMIT TRANSACTION;
GO

PRINT N'006: tracks, learner enrolments and adaptive placement are in place.';
GO
