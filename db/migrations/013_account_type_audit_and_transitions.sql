/* ============================================================================
   Migration 013 — account type history, and what a type change does to enrolments
   ----------------------------------------------------------------------------
   Follow-up to 010. Three gaps the account-type review found:

   1. Users.AccountTypeChanges — the audit trail. Until now an admin's change was
      one log line: the database kept only the LAST setter and the time
      (AccountTypeSetByUserId, AccountTypeChosenAt), so "who made this learner a
      university student, from what, and why" could not be answered once the logs
      rolled over. Every change — the learner's own first choice and Support's
      override — now writes one row, in the SAME transaction as the change, so the
      history can neither miss a change nor record one that did not happen.
      An override must carry its reason (CK_AccountTypeChanges_Reason).

      Accounts that already have a type get one row each (Part 2), dated when the
      type was set. A row set by the learner is their SelfChoice; a row set by
      somebody else is an AdminOverride whose previous type and reason were never
      stored, and it says so in its Reason.

   2. A type change now ends the "current" flag of every enrolment of the other
      learner type, so the app shows the track chooser instead of opening the kids
      ladder for a university student (or the reverse). The application does this
      from now on; Part 3 does it once for the accounts that changed before this
      script. Only IsCurrent changes: no enrolment, completion or progress row is
      deleted, so switching back later loses nothing.

   3. IX_Users_CreatedAt — the Platform admin's user list is newest first.

   Order and safety
   * Each part is ONE transaction (XACT_ABORT ON). Every step is guarded, so the
     script is safe to re-run. Run with `sqlcmd -b`.
   * Part 3 is the only statement that spans two schemas: it reads Users.Users and
     updates LearningContent.LearnerEnrollments, because the fact that decides it
     (the account type) and the row it changes live in different modules — the
     same reason 006 spans two. It is DML only; no foreign key crosses modules.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'Users.Users', N'AccountType') IS NULL
   OR OBJECT_ID(N'LearningContent.LearnerEnrollments') IS NULL
    THROW 51301, N'013: run 006 and 010 first (Users.Users.AccountType and LearningContent.LearnerEnrollments are required).', 1;
GO


/* ============================================================================
   Part 1 — Users.AccountTypeChanges
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Users.AccountTypeChanges', N'U') IS NULL
    BEGIN
        CREATE TABLE Users.AccountTypeChanges
        (
            Id                  BIGINT IDENTITY(1,1)    NOT NULL,
            UserId              UNIQUEIDENTIFIER        NOT NULL,
            -- NULL for a first choice: there was no type before it.
            PreviousType        NVARCHAR(20)            NULL,
            NewType             NVARCHAR(20)            NOT NULL,
            -- SelfChoice: the learner's own first choice. AdminOverride: Support's
            -- change, made by a Platform admin.
            Source              NVARCHAR(20)            NOT NULL,
            -- Why. Required for an override; a learner's own choice has none.
            Reason              NVARCHAR(500)           NULL,
            -- The learner for a self choice, the admin for an override. No foreign key:
            -- the record of who changed what must outlive the admin's account.
            ChangedByUserId     UNIQUEIDENTIFIER        NOT NULL,
            ChangedAt           DATETIME2(3)            NOT NULL
                CONSTRAINT DF_AccountTypeChanges_ChangedAt DEFAULT (SYSUTCDATETIME()),

            CONSTRAINT PK_AccountTypeChanges PRIMARY KEY CLUSTERED (Id),
            -- The learner's history goes with the learner's account, like every other
            -- row of theirs in this schema.
            CONSTRAINT FK_AccountTypeChanges_Users FOREIGN KEY (UserId)
                REFERENCES Users.Users (Id) ON DELETE CASCADE,
            CONSTRAINT CK_AccountTypeChanges_PreviousType
                CHECK (PreviousType IS NULL OR PreviousType IN (N'Child', N'UniversityStudent')),
            CONSTRAINT CK_AccountTypeChanges_NewType
                CHECK (NewType IN (N'Child', N'UniversityStudent')),
            CONSTRAINT CK_AccountTypeChanges_Source
                CHECK (Source IN (N'SelfChoice', N'AdminOverride')),
            -- Spelled out with IS NOT NULL: a CHECK that evaluates to UNKNOWN passes, so
            -- "LEN(Reason) > 0" alone would let a NULL reason through. LEN ignores
            -- trailing spaces, so a reason of blanks is refused too.
            CONSTRAINT CK_AccountTypeChanges_Reason
                CHECK (Source <> N'AdminOverride' OR (Reason IS NOT NULL AND LEN(Reason) > 0)),
            -- A learner chooses once, from nothing, for themselves. Anything else is an
            -- override and must say so.
            CONSTRAINT CK_AccountTypeChanges_SelfChoice
                CHECK (Source <> N'SelfChoice' OR (PreviousType IS NULL AND ChangedByUserId = UserId))
        );

        -- "This learner's history, newest first" — the only way the table is read.
        CREATE INDEX IX_AccountTypeChanges_UserId_ChangedAt
            ON Users.AccountTypeChanges (UserId, ChangedAt DESC);
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 2 — one history row for every account that already has a type

   Guarded per user: an account with any history row is skipped, so a re-run (or
   an account that changed after this script was first applied) gets no duplicate.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    INSERT INTO Users.AccountTypeChanges
        (UserId, PreviousType, NewType, Source, Reason, ChangedByUserId, ChangedAt)
    SELECT u.Id,
           NULL,
           u.AccountType,
           CASE WHEN u.AccountTypeSetByUserId IS NULL OR u.AccountTypeSetByUserId = u.Id
                THEN N'SelfChoice' ELSE N'AdminOverride' END,
           CASE WHEN u.AccountTypeSetByUserId IS NULL OR u.AccountTypeSetByUserId = u.Id
                THEN NULL
                ELSE N'اتغيّر قبل ما سجل التغييرات يتعمل (013)، فالنوع اللي قبله والسبب موجودين في لوج السيرفر بس.' END,
           COALESCE(u.AccountTypeSetByUserId, u.Id),
           COALESCE(u.AccountTypeChosenAt, SYSUTCDATETIME())
    FROM   Users.Users AS u
    WHERE  u.AccountType IS NOT NULL
      AND  NOT EXISTS (SELECT 1 FROM Users.AccountTypeChanges AS c WHERE c.UserId = u.Id);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 3 — the enrolment transition, once, for changes made before this script

   A learner whose account type is set but whose current enrolment is of the other
   learner type — an override before 013, or a pre-010 learner (put on the kids
   ladder by 006) who then chose University Student — stops having a current track
   and is shown the chooser. Naturally idempotent: a second run finds nothing.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    UPDATE e
    SET    e.IsCurrent = 0,
           e.UpdatedAt = SYSUTCDATETIME()
    FROM   LearningContent.LearnerEnrollments AS e
    JOIN   Users.Users AS u ON u.Id = e.UserId
    WHERE  e.IsCurrent = 1
      AND  u.AccountType IS NOT NULL
      AND  e.LearnerType <> u.AccountType;

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 4 — IX_Users_CreatedAt, for GET /api/admin/users (newest first, paged)
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_Users_CreatedAt' AND object_id = OBJECT_ID(N'Users.Users'))
        CREATE INDEX IX_Users_CreatedAt ON Users.Users (CreatedAt DESC);

COMMIT TRANSACTION;
GO

PRINT N'013: account type history and the enrolment transition are in place.';
GO
