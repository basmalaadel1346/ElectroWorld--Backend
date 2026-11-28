/* ============================================================================
   Migration 011 — the university structure, references, and lesson states
   ----------------------------------------------------------------------------
   The LearningContent side of the university track (spec phase 1).

       University
        └─ Faculty
            └─ Year (Preparatory / First … — depending on the faculty)
                └─ Department (only if the Year has departments)
                    └─ Subject                      = LearningContent.Tracks
                        └─ Reference (source type, academic year, instructor)
                            └─ Chapter              = LearningContent.Levels
                                └─ Lesson           = LearningContent.Lessons

   WHY SUBJECT = TRACK AND CHAPTER = LEVEL
   ---------------------------------------
   A university course already IS a track whose levels are chapters (006, 007), and
   everything downstream — placement, level skip, quizzes, chapter completion, the
   tutor's audience — is keyed by track and level. Re-using them keeps every one of
   those working; this script only places a track inside a university, and adds the
   one concept that did not exist: the Reference.

   WHY A REFERENCE
   ---------------
   007 gave a lesson a ChapterSource — book, section or lecture — so a chapter could
   be taught three ways. Real courses have more than three: the 2026 book and the
   2027 book, the Doctor's slides and the TA's slides. A Reference names one of them
   (source type + title + academic year + instructor) and a lesson points at the
   reference it was taken from. The rule 007 established is unchanged, only
   generalised: finishing ANY ONE complete reference finishes the chapter, and the
   student may switch reference at any time without losing progress, because
   progress is kept per lesson and per chapter — never per reference.

   A reference shared between two universities is stored ONCE and linked to both
   subjects (SubjectReferences).

   LESSON STATES
   -------------
   Draft → Published → Hidden. Lessons.IsPublished stays the one bit every reader
   checks (it is 1 exactly when Status = 'Published', and a CHECK keeps the two
   honest); Status adds what a boolean could not say — a hidden lesson was published
   once, students may have progress in it, and it must never be deleted.

   PARTS
   -----
   1. Universities, Faculties, StudyYears, Departments
   2. Tracks become subjects: placed in the structure, with a status
   3. References and SubjectReferences
   4. Lessons: ReferenceId, Status, PublishedAt; 'slides' as a source type
   5. Levels: archive instead of delete
   6. ChapterCompletions: completed by a reference
   7. The learner's choices: LearnerAcademicProfiles, LearnerEnrollments.ReferenceId
   8. Verification

   Order and safety
   * Each part is ONE transaction (XACT_ABORT ON); every step is guarded, so the
     script is safe to re-run. Run with `sqlcmd -b`.
   * Nothing existing changes meaning: existing tracks are Published and belong to
     no university (they keep working exactly as before), existing lessons get the
     Status their IsPublished already said, and every new column is NULL or has the
     default an existing row already behaves as.
   * This script contains NO DDL for any other module. UserId columns carry no FK
     (the cross-module convention).
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'LearningContent.Tracks') IS NULL
   OR OBJECT_ID(N'LearningContent.ChapterCompletions') IS NULL
    THROW 51101, N'011: run 006 and 007 first.', 1;
GO


/* ============================================================================
   Part 1 — the academic structure
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.Universities', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.Universities
        (
            Id          INT IDENTITY(1,1)   NOT NULL,
            -- Stable machine name, so seed data and links survive a reseed.
            Code        NVARCHAR(40)        NOT NULL,
            Name        NVARCHAR(200)       NOT NULL,
            NameEn      NVARCHAR(200)       NULL,
            -- Active → Suspended → Archived. Suspension hides the content from
            -- students and keeps their progress; only a Platform admin moves it.
            Status      NVARCHAR(12)        NOT NULL
                CONSTRAINT DF_Universities_Status DEFAULT (N'Active'),
            SortOrder   INT                 NOT NULL
                CONSTRAINT DF_Universities_SortOrder DEFAULT (0),
            CreatedAt   DATETIME2(3)        NOT NULL
                CONSTRAINT DF_Universities_CreatedAt DEFAULT (SYSUTCDATETIME()),
            UpdatedAt   DATETIME2(3)        NOT NULL
                CONSTRAINT DF_Universities_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            RowVersion  ROWVERSION          NOT NULL,

            CONSTRAINT PK_Universities PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT UQ_Universities_Code UNIQUE (Code),
            CONSTRAINT CK_Universities_Status CHECK (Status IN (N'Active', N'Suspended', N'Archived'))
        );
    END

    IF OBJECT_ID(N'LearningContent.Faculties', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.Faculties
        (
            Id              INT IDENTITY(1,1)   NOT NULL,
            UniversityId    INT                 NOT NULL,
            Name            NVARCHAR(200)       NOT NULL,
            NameEn          NVARCHAR(200)       NULL,
            Status          NVARCHAR(12)        NOT NULL
                CONSTRAINT DF_Faculties_Status DEFAULT (N'Active'),
            SortOrder       INT                 NOT NULL
                CONSTRAINT DF_Faculties_SortOrder DEFAULT (0),
            CreatedAt       DATETIME2(3)        NOT NULL
                CONSTRAINT DF_Faculties_CreatedAt DEFAULT (SYSUTCDATETIME()),

            CONSTRAINT PK_Faculties PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT FK_Faculties_Universities FOREIGN KEY (UniversityId)
                REFERENCES LearningContent.Universities (Id),
            -- A faculty's name is unique within its university.
            CONSTRAINT UQ_Faculties_UniversityId_Name UNIQUE (UniversityId, Name),
            CONSTRAINT CK_Faculties_Status CHECK (Status IN (N'Active', N'Archived'))
        );
    END

    IF OBJECT_ID(N'LearningContent.StudyYears', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.StudyYears
        (
            Id              INT IDENTITY(1,1)   NOT NULL,
            FacultyId       INT                 NOT NULL,
            -- Preparatory, First … Seventh. Which ones a faculty has depends on the
            -- faculty, so the set is wide and the faculty's rows decide.
            Kind            NVARCHAR(12)        NOT NULL,
            -- The display name, when the faculty calls it something else.
            Name            NVARCHAR(100)       NULL,
            -- Whether this year splits into departments. Engineering Preparatory does
            -- not: its subjects are shared by every student and no department is asked.
            HasDepartments  BIT                 NOT NULL
                CONSTRAINT DF_StudyYears_HasDepartments DEFAULT (0),
            Status          NVARCHAR(12)        NOT NULL
                CONSTRAINT DF_StudyYears_Status DEFAULT (N'Active'),
            SortOrder       INT                 NOT NULL
                CONSTRAINT DF_StudyYears_SortOrder DEFAULT (0),
            CreatedAt       DATETIME2(3)        NOT NULL
                CONSTRAINT DF_StudyYears_CreatedAt DEFAULT (SYSUTCDATETIME()),

            CONSTRAINT PK_StudyYears PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT FK_StudyYears_Faculties FOREIGN KEY (FacultyId)
                REFERENCES LearningContent.Faculties (Id),
            CONSTRAINT UQ_StudyYears_FacultyId_Kind UNIQUE (FacultyId, Kind),
            CONSTRAINT CK_StudyYears_Kind CHECK (Kind IN (N'Preparatory', N'First', N'Second', N'Third',
                                                         N'Fourth', N'Fifth', N'Sixth', N'Seventh')),
            CONSTRAINT CK_StudyYears_Status CHECK (Status IN (N'Active', N'Archived'))
        );
    END

    IF OBJECT_ID(N'LearningContent.Departments', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.Departments
        (
            Id              INT IDENTITY(1,1)   NOT NULL,
            StudyYearId     INT                 NOT NULL,
            Name            NVARCHAR(200)       NOT NULL,
            NameEn          NVARCHAR(200)       NULL,
            Status          NVARCHAR(12)        NOT NULL
                CONSTRAINT DF_Departments_Status DEFAULT (N'Active'),
            SortOrder       INT                 NOT NULL
                CONSTRAINT DF_Departments_SortOrder DEFAULT (0),
            CreatedAt       DATETIME2(3)        NOT NULL
                CONSTRAINT DF_Departments_CreatedAt DEFAULT (SYSUTCDATETIME()),

            CONSTRAINT PK_Departments PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT FK_Departments_StudyYears FOREIGN KEY (StudyYearId)
                REFERENCES LearningContent.StudyYears (Id),
            CONSTRAINT UQ_Departments_StudyYearId_Name UNIQUE (StudyYearId, Name),
            CONSTRAINT CK_Departments_Status CHECK (Status IN (N'Active', N'Archived'))
        );
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 2 — a track becomes a subject

   UniversityId is denormalised from StudyYear → Faculty → University on purpose:
   "is this subject in the admin's university" is asked on EVERY admin write, and
   it should be one column, not a three-table join. The application sets it with
   StudyYearId and never lets the two disagree.

   Existing tracks: Status 'Published', no university. They are exactly what they
   were — the kids ladder and the eight original courses — and keep working through
   the existing learner-type endpoints.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.Tracks', N'UniversityId') IS NULL
        ALTER TABLE LearningContent.Tracks ADD UniversityId INT NULL;

    IF COL_LENGTH(N'LearningContent.Tracks', N'StudyYearId') IS NULL
        ALTER TABLE LearningContent.Tracks ADD StudyYearId INT NULL;

    IF COL_LENGTH(N'LearningContent.Tracks', N'DepartmentId') IS NULL
        ALTER TABLE LearningContent.Tracks ADD DepartmentId INT NULL;

    IF COL_LENGTH(N'LearningContent.Tracks', N'Status') IS NULL
        ALTER TABLE LearningContent.Tracks
            ADD Status NVARCHAR(12) NOT NULL
                CONSTRAINT DF_Tracks_Status DEFAULT (N'Published');

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Tracks_Status')
        ALTER TABLE LearningContent.Tracks
            ADD CONSTRAINT CK_Tracks_Status CHECK (Status IN (N'Draft', N'Published', N'Archived'));

    -- A university subject has a university AND a year; a department only with both.
    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Tracks_Placement')
        ALTER TABLE LearningContent.Tracks
            ADD CONSTRAINT CK_Tracks_Placement
                CHECK ((UniversityId IS NULL AND StudyYearId IS NULL AND DepartmentId IS NULL)
                    OR (UniversityId IS NOT NULL AND StudyYearId IS NOT NULL));

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Tracks_Universities')
        ALTER TABLE LearningContent.Tracks
            ADD CONSTRAINT FK_Tracks_Universities FOREIGN KEY (UniversityId)
                REFERENCES LearningContent.Universities (Id);

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Tracks_StudyYears')
        ALTER TABLE LearningContent.Tracks
            ADD CONSTRAINT FK_Tracks_StudyYears FOREIGN KEY (StudyYearId)
                REFERENCES LearningContent.StudyYears (Id);

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Tracks_Departments')
        ALTER TABLE LearningContent.Tracks
            ADD CONSTRAINT FK_Tracks_Departments FOREIGN KEY (DepartmentId)
                REFERENCES LearningContent.Departments (Id);

    -- The import's matching key: one subject per title within a year (and department).
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'UQ_Tracks_Subject'
                     AND object_id = OBJECT_ID(N'LearningContent.Tracks'))
        CREATE UNIQUE INDEX UQ_Tracks_Subject
            ON LearningContent.Tracks (StudyYearId, DepartmentId, Title)
            WHERE StudyYearId IS NOT NULL;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_Tracks_UniversityId'
                     AND object_id = OBJECT_ID(N'LearningContent.Tracks'))
        CREATE INDEX IX_Tracks_UniversityId ON LearningContent.Tracks (UniversityId)
            WHERE UniversityId IS NOT NULL;

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 3 — References
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.[References]', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.[References]
        (
            Id                  INT IDENTITY(1,1)   NOT NULL,
            -- book | slides | section (tutorials).
            SourceType          NVARCHAR(10)        NOT NULL,
            Title               NVARCHAR(300)       NOT NULL,
            -- The academic year it is for: 2026, 2027 … Part of the reference, and a
            -- different thing from the study year (First, Second …) of the subject.
            AcademicYear        SMALLINT            NULL,
            InstructorName      NVARCHAR(150)       NULL,
            -- Doctor | TA — the student picks between them when there is more than one.
            InstructorRole      NVARCHAR(10)        NULL,
            Status              NVARCHAR(12)        NOT NULL
                CONSTRAINT DF_References_Status DEFAULT (N'Draft'),
            -- The university whose admin created it; NULL for one the Platform admin
            -- owns (including any reference shared between universities).
            OwnerUniversityId   INT                 NULL,
            CreatedByUserId     UNIQUEIDENTIFIER    NULL,
            CreatedAt           DATETIME2(3)        NOT NULL
                CONSTRAINT DF_References_CreatedAt DEFAULT (SYSUTCDATETIME()),
            UpdatedAt           DATETIME2(3)        NOT NULL
                CONSTRAINT DF_References_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            RowVersion          ROWVERSION          NOT NULL,

            CONSTRAINT PK_References PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT FK_References_Universities FOREIGN KEY (OwnerUniversityId)
                REFERENCES LearningContent.Universities (Id),
            CONSTRAINT CK_References_SourceType CHECK (SourceType IN (N'book', N'slides', N'section')),
            CONSTRAINT CK_References_InstructorRole
                CHECK (InstructorRole IS NULL OR InstructorRole IN (N'Doctor', N'TA')),
            CONSTRAINT CK_References_AcademicYear
                CHECK (AcademicYear IS NULL OR AcademicYear BETWEEN 2000 AND 2100),
            CONSTRAINT CK_References_Status CHECK (Status IN (N'Draft', N'Published', N'Archived'))
        );
    END

    IF OBJECT_ID(N'LearningContent.SubjectReferences', N'U') IS NULL
    BEGIN
        -- Which subjects use which references. Many-to-many: a reference shared by two
        -- universities is ONE row in References and one link per subject.
        CREATE TABLE LearningContent.SubjectReferences
        (
            TrackId         INT             NOT NULL,
            ReferenceId     INT             NOT NULL,
            SortOrder       INT             NOT NULL
                CONSTRAINT DF_SubjectReferences_SortOrder DEFAULT (0),
            LinkedAt        DATETIME2(3)    NOT NULL
                CONSTRAINT DF_SubjectReferences_LinkedAt DEFAULT (SYSUTCDATETIME()),

            CONSTRAINT PK_SubjectReferences PRIMARY KEY CLUSTERED (TrackId, ReferenceId),
            CONSTRAINT FK_SubjectReferences_Tracks FOREIGN KEY (TrackId)
                REFERENCES LearningContent.Tracks (Id),
            CONSTRAINT FK_SubjectReferences_References FOREIGN KEY (ReferenceId)
                REFERENCES LearningContent.[References] (Id)
        );

        CREATE INDEX IX_SubjectReferences_ReferenceId ON LearningContent.SubjectReferences (ReferenceId);
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 4 — lessons: which reference, and which state
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.Lessons', N'ReferenceId') IS NULL
        ALTER TABLE LearningContent.Lessons ADD ReferenceId INT NULL;

    IF COL_LENGTH(N'LearningContent.Lessons', N'Status') IS NULL
        ALTER TABLE LearningContent.Lessons ADD Status NVARCHAR(10) NULL;

    IF COL_LENGTH(N'LearningContent.Lessons', N'PublishedAt') IS NULL
        ALTER TABLE LearningContent.Lessons ADD PublishedAt DATETIME2(3) NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    -- Every existing lesson is what its IsPublished already says.
    UPDATE LearningContent.Lessons
       SET Status = CASE WHEN IsPublished = 1 THEN N'Published' ELSE N'Draft' END
     WHERE Status IS NULL;

    UPDATE LearningContent.Lessons
       SET PublishedAt = CreatedAt
     WHERE IsPublished = 1 AND PublishedAt IS NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.columns
               WHERE object_id = OBJECT_ID(N'LearningContent.Lessons')
                 AND name = N'Status' AND is_nullable = 1)
    BEGIN
        ALTER TABLE LearningContent.Lessons ALTER COLUMN Status NVARCHAR(10) NOT NULL;
    END

    IF NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_Lessons_Status')
        ALTER TABLE LearningContent.Lessons
            ADD CONSTRAINT DF_Lessons_Status DEFAULT (N'Draft') FOR Status;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Lessons_Status')
        ALTER TABLE LearningContent.Lessons
            ADD CONSTRAINT CK_Lessons_Status CHECK (Status IN (N'Draft', N'Published', N'Hidden'));

    -- IsPublished is the bit every reader checks; Status is what an admin manages.
    -- They must never disagree, or a "hidden" lesson would still be served.
    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Lessons_StatusMatchesIsPublished')
        ALTER TABLE LearningContent.Lessons
            ADD CONSTRAINT CK_Lessons_StatusMatchesIsPublished
                CHECK ((Status = N'Published' AND IsPublished = 1)
                    OR (Status <> N'Published' AND IsPublished = 0));

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Lessons_References')
        ALTER TABLE LearningContent.Lessons
            ADD CONSTRAINT FK_Lessons_References FOREIGN KEY (ReferenceId)
                REFERENCES LearningContent.[References] (Id);

    -- 'slides' joins the source types; 'lecture' (007) stays valid for existing rows
    -- and is read as slides by the application.
    IF EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Lessons_ChapterSource' AND definition NOT LIKE N'%slides%')
        ALTER TABLE LearningContent.Lessons DROP CONSTRAINT CK_Lessons_ChapterSource;

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Lessons_ChapterSource')
        ALTER TABLE LearningContent.Lessons
            ADD CONSTRAINT CK_Lessons_ChapterSource
                CHECK (ChapterSource IS NULL
                       OR ChapterSource IN (N'book', N'section', N'lecture', N'slides'));

    -- The gate reads a chapter as parallel paths, one per reference.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_Lessons_LevelId_ReferenceId_SortOrder'
                     AND object_id = OBJECT_ID(N'LearningContent.Lessons'))
        CREATE INDEX IX_Lessons_LevelId_ReferenceId_SortOrder
            ON LearningContent.Lessons (LevelId, ReferenceId, SortOrder);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 5 — a chapter with students is archived, never deleted
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.Levels', N'IsArchived') IS NULL
        ALTER TABLE LearningContent.Levels
            ADD IsArchived BIT NOT NULL
                CONSTRAINT DF_Levels_IsArchived DEFAULT (0);

    IF COL_LENGTH(N'LearningContent.Levels', N'ArchivedAt') IS NULL
        ALTER TABLE LearningContent.Levels ADD ArchivedAt DATETIME2(3) NULL;

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 6 — a chapter completed by a reference
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'LearningContent.ChapterCompletions', N'ReferenceId') IS NULL
        ALTER TABLE LearningContent.ChapterCompletions ADD ReferenceId INT NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_ChapterCompletions_CompletedVia' AND definition NOT LIKE N'%reference%')
        ALTER TABLE LearningContent.ChapterCompletions DROP CONSTRAINT CK_ChapterCompletions_CompletedVia;

    -- Mirrors ContentDA.Entities.ChapterCompletionSources. 'reference' means "every
    -- published lesson of one reference in this chapter"; the reference is recorded.
    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ChapterCompletions_CompletedVia')
        ALTER TABLE LearningContent.ChapterCompletions
            ADD CONSTRAINT CK_ChapterCompletions_CompletedVia
                CHECK (CompletedVia IN (N'book', N'section', N'lecture', N'slides',
                                        N'reference', N'quiz', N'placement', N'self'));

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ChapterCompletions_ReferenceMatchesVia')
        ALTER TABLE LearningContent.ChapterCompletions
            ADD CONSTRAINT CK_ChapterCompletions_ReferenceMatchesVia
                CHECK ((CompletedVia = N'reference' AND ReferenceId IS NOT NULL)
                    OR (CompletedVia <> N'reference' AND ReferenceId IS NULL));

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_ChapterCompletions_References')
        ALTER TABLE LearningContent.ChapterCompletions
            ADD CONSTRAINT FK_ChapterCompletions_References FOREIGN KEY (ReferenceId)
                REFERENCES LearningContent.[References] (Id);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 7 — the learner's choices

   LearnerAcademicProfiles holds where the student studies (university → faculty →
   year → department); the existing LearnerEnrollments holds which subject they are
   in, and now which reference they chose for it. Both may change at any time: the
   profile is overwritten, an enrolment's reference is overwritten, and progress —
   kept per lesson and per chapter — is untouched by either. A student who changes
   university keeps every enrolment and every completion under the old one.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'LearningContent.LearnerAcademicProfiles', N'U') IS NULL
    BEGIN
        CREATE TABLE LearningContent.LearnerAcademicProfiles
        (
            -- Cross-module, no FK.
            UserId          UNIQUEIDENTIFIER    NOT NULL,
            UniversityId    INT                 NOT NULL,
            FacultyId       INT                 NOT NULL,
            StudyYearId     INT                 NOT NULL,
            DepartmentId    INT                 NULL,
            UpdatedAt       DATETIME2(3)        NOT NULL
                CONSTRAINT DF_LearnerAcademicProfiles_UpdatedAt DEFAULT (SYSUTCDATETIME()),
            RowVersion      ROWVERSION          NOT NULL,

            CONSTRAINT PK_LearnerAcademicProfiles PRIMARY KEY CLUSTERED (UserId),
            CONSTRAINT FK_LearnerAcademicProfiles_Universities FOREIGN KEY (UniversityId)
                REFERENCES LearningContent.Universities (Id),
            CONSTRAINT FK_LearnerAcademicProfiles_Faculties FOREIGN KEY (FacultyId)
                REFERENCES LearningContent.Faculties (Id),
            CONSTRAINT FK_LearnerAcademicProfiles_StudyYears FOREIGN KEY (StudyYearId)
                REFERENCES LearningContent.StudyYears (Id),
            CONSTRAINT FK_LearnerAcademicProfiles_Departments FOREIGN KEY (DepartmentId)
                REFERENCES LearningContent.Departments (Id)
        );
    END

    IF COL_LENGTH(N'LearningContent.LearnerEnrollments', N'ReferenceId') IS NULL
        ALTER TABLE LearningContent.LearnerEnrollments ADD ReferenceId INT NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_LearnerEnrollments_References')
        ALTER TABLE LearningContent.LearnerEnrollments
            ADD CONSTRAINT FK_LearnerEnrollments_References FOREIGN KEY (ReferenceId)
                REFERENCES LearningContent.[References] (Id);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 8 — verification. Nothing is changed here.
   ========================================================================== */

PRINT N'--- 011 verification ---';

SELECT name FROM sys.tables
WHERE  schema_id = SCHEMA_ID(N'LearningContent')
  AND  name IN (N'Universities', N'Faculties', N'StudyYears', N'Departments',
                N'References', N'SubjectReferences', N'LearnerAcademicProfiles');
-- Expected: all seven.

SELECT Status, IsPublished, COUNT(*) AS Lessons
FROM   LearningContent.Lessons
GROUP  BY Status, IsPublished;
-- Expected: Published/1 and Draft/0 only, matching what IsPublished said before.

SELECT Code, Status, UniversityId FROM LearningContent.Tracks ORDER BY Id;
-- Expected: every existing track Published, UniversityId NULL.

PRINT N'--- 011 done ---';
GO
