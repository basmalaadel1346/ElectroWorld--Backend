/* ============================================================================
   Migration 010 — account type, and the University admin
   ----------------------------------------------------------------------------
   The Users side of the university track (spec phase 1). Two changes:

   1. Users.AccountType — Child | UniversityStudent, chosen ONCE at first login
      and saved. Every later login enters as the same type; only Support or a
      Platform admin can change it.

      Until now the learner type lived on each ENROLMENT (006), so the same person
      could pick "child" on one screen and "university student" on the next. The
      product decision is now that it is a property of the account. Enrolments
      keep their own LearnerType column (it records what a past enrolment was);
      the account's type is what decides what the app offers from now on.

      EXISTING USERS GET NULL, on purpose: the approved decision is that existing
      students choose an account type at their first login after the update. A NULL
      is what makes the app show the chooser. Nothing is inferred from their
      enrolments — a parent account that once tried the kids track is not a child.

   2. The UniversityAdmin role, and which university each one manages.
      Platform admin = the existing 'Admin' role: everything, every university.
      University admin = 'UniversityAdmin': faculties, years, departments,
      subjects, references, import and publishing for their own university only.

   Order and safety
   * Each part is ONE transaction (XACT_ABORT ON). Every step is guarded, so the
     script is safe to re-run. Run with `sqlcmd -b`.
   * This script contains NO DDL for any other module. UniversityAdminAssignments.
     UniversityId → LearningContent.Universities.Id is a plain column with no
     foreign key, the convention every cross-module reference follows.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'Users.Users') IS NULL
    THROW 51001, N'010: Users.Users is required.', 1;
GO


/* ============================================================================
   Part 1 — Users.AccountType
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'Users.Users', N'AccountType') IS NULL
        ALTER TABLE Users.Users ADD AccountType NVARCHAR(20) NULL;

    -- When the choice was made, and by whom when it was not the learner: a change
    -- made by Support is a different fact from a child's own first choice.
    IF COL_LENGTH(N'Users.Users', N'AccountTypeChosenAt') IS NULL
        ALTER TABLE Users.Users ADD AccountTypeChosenAt DATETIME2(3) NULL;

    IF COL_LENGTH(N'Users.Users', N'AccountTypeSetByUserId') IS NULL
        ALTER TABLE Users.Users ADD AccountTypeSetByUserId UNIQUEIDENTIFIER NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Users_AccountType')
        ALTER TABLE Users.Users
            ADD CONSTRAINT CK_Users_AccountType
                CHECK (AccountType IS NULL OR AccountType IN (N'Child', N'UniversityStudent'));

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 2 — the UniversityAdmin role

   Users.Role may carry a CHECK constraint from the original database whose name
   this repository never recorded. It is found by what it checks, dropped, and
   recreated under a known name with the new value added. A database whose Role
   column has no CHECK at all simply gains one.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    DECLARE @roleCheck SYSNAME;

    SELECT TOP (1) @roleCheck = cc.name
    FROM   sys.check_constraints AS cc
    JOIN   sys.columns AS c
           ON c.object_id = cc.parent_object_id AND c.column_id = cc.parent_column_id
    WHERE  cc.parent_object_id = OBJECT_ID(N'Users.Users')
      AND  c.name = N'Role'
      AND  cc.definition NOT LIKE N'%UniversityAdmin%';

    IF @roleCheck IS NULL
        SELECT TOP (1) @roleCheck = cc.name
        FROM   sys.check_constraints AS cc
        WHERE  cc.parent_object_id = OBJECT_ID(N'Users.Users')
          AND  cc.parent_column_id = 0
          AND  cc.definition LIKE N'%[[]Role]%'
          AND  cc.definition NOT LIKE N'%UniversityAdmin%';

    IF @roleCheck IS NOT NULL
        EXEC(N'ALTER TABLE Users.Users DROP CONSTRAINT ' + @roleCheck);

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Users_Role')
        ALTER TABLE Users.Users
            ADD CONSTRAINT CK_Users_Role
                CHECK (Role IN (N'Parent', N'Child', N'Admin', N'UniversityAdmin'));

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 3 — Users.UniversityAdminAssignments
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Users.UniversityAdminAssignments', N'U') IS NULL
    BEGIN
        CREATE TABLE Users.UniversityAdminAssignments
        (
            UserId              UNIQUEIDENTIFIER    NOT NULL,
            -- Cross-module, no FK (see header).
            UniversityId        INT                 NOT NULL,
            AssignedAt          DATETIME2(3)        NOT NULL
                CONSTRAINT DF_UniversityAdminAssignments_AssignedAt DEFAULT (SYSUTCDATETIME()),
            -- The Platform admin who made the assignment. Kept for the audit trail.
            AssignedByUserId    UNIQUEIDENTIFIER    NULL,

            CONSTRAINT PK_UniversityAdminAssignments PRIMARY KEY CLUSTERED (UserId, UniversityId),
            CONSTRAINT FK_UniversityAdminAssignments_Users FOREIGN KEY (UserId)
                REFERENCES Users.Users (Id) ON DELETE CASCADE
        );

        -- "Who administers this university" — the Platform admin's list.
        CREATE INDEX IX_UniversityAdminAssignments_UniversityId
            ON Users.UniversityAdminAssignments (UniversityId);
    END

COMMIT TRANSACTION;
GO

PRINT N'010: account type and university admins are in place.';
GO
