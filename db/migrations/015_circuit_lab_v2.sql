/* ============================================================================
   Migration 015 — circuit lab v2: a managed catalogue, one row per fault, and
   the codes nobody knows
   ----------------------------------------------------------------------------
   Migration 008 gave the circuit lab a memory (Tutoring.CircuitAttempts). Using
   it showed four gaps, which this script closes. All in the Tutoring schema.

   1. Tutoring.CircuitErrorTypes — the catalogue, as data
      The catalogue of circuit faults was a hard-coded C# list
      (Shared.Tutoring.CircuitErrorCatalogue). Adding a fault the simulator had
      started to report needed a backend release, and until then learners got no
      hint for it. It is now a table the Platform admin manages, SEEDED HERE WITH
      THE 14 ORIGINAL ENTRIES WORD FOR WORD (a test compares them with the C#
      list, which remains as the seed and the fallback). Two new facts per fault:
        * Concept  — the idea it exercises ("polarity"). The server's vocabulary
                     for what a circuit was about: the app's free-text concept is
                     checked against it before it reaches a prompt.
        * Severity — Low | Medium | High. Weighs the fault in the relevance score
                     that decides whether today's mission goes back to the lab.

   2. Tutoring.CircuitAttemptErrors — one row per fault
      CircuitAttempts.ErrorCodes was a comma-separated NVARCHAR(900). Enough for
      "what went wrong last time"; useless for "which fault was fixed", "did the
      hint work" or "what goes wrong most", each of which needs a row per fault.
      Each row records whether the fault was resolved, when, and by whom:
        Learner  — the app reported it fixed (POST …/circuit-attempts/{id}/outcome)
        Inferred — a later attempt by the same learner on the same concept, within
                   Tutoring:CircuitResolutionWindowHours, no longer had it.
      UserId and CreatedAt are copied from the attempt so the analytics queries
      (date range × code × learner) seek on this table's own indexes.
      CircuitAttempts also gains ClientVersion (the app's or simulator's build).

   3. Tutoring.UnknownCircuitCodes — what the simulator sends that we don't know
      Unknown codes were dropped with an Information log line nobody reads. Now
      one row per (normalized code, client version) counts them, with first and
      last seen, for the admin to act on.

   4. Data conversion of the existing rows
      Every CircuitAttempts.ErrorCodes list is split into CircuitAttemptErrors in
      its reported order (lower-cased, each code once per attempt). Codes the
      catalogue does not know — impossible through the API, possible by hand —
      are counted into UnknownCircuitCodes instead of being lost. The inference
      rule is then applied to the converted rows with its default window (48 h),
      so history starts out with the resolutions the application would have
      recorded. Finally CK_CircuitAttempts_ErrorCodes and the ErrorCodes column
      are DROPPED: one source of truth, and the EF model no longer maps it.
      The conversion is dynamic SQL guarded on the column still existing, so a
      re-run (when it is gone) skips it rather than failing to compile.

   Order and safety
   * Each part is ONE transaction (XACT_ABORT ON): a failure rolls that part back.
   * Every step is guarded, so the script is safe to re-run. The seed inserts
     only codes that are missing: a re-run never overwrites an admin's edit.
   * Run with `sqlcmd -b` (or stop on the first error in SSMS).
   * This script contains NO DDL for any other module. The new foreign keys stay
     inside the Tutoring schema; CircuitAttempts.UserId → Users.Users.Id remains a
     plain column, the cross-module convention.

   Deploy WITH the application code of this change, not before it: part 4 drops
   the column the previous code writes.
   ========================================================================== */

USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* GATE — the circuit attempts table from 008 must exist. */
IF OBJECT_ID(N'Tutoring.CircuitAttempts') IS NULL
    THROW 51501, N'015: Tutoring.CircuitAttempts is required (run 008 first).', 1;
GO


/* ============================================================================
   Part 1 — Tutoring.CircuitErrorTypes, seeded
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Tutoring.CircuitErrorTypes', N'U') IS NULL
    BEGIN
        CREATE TABLE Tutoring.CircuitErrorTypes
        (
            -- The identifier the simulator sends, in the shape
            -- CircuitErrorCatalogue.Normalize produces: [a-z0-9_], no edge underscores.
            Code                NVARCHAR(40)        NOT NULL,
            -- What the model is told the fault is. English: it is prompt text.
            ModelDescription    NVARCHAR(500)       NOT NULL,
            -- What the app may show a child.
            LabelAr             NVARCHAR(200)       NOT NULL,
            LabelEn             NVARCHAR(200)       NOT NULL,
            -- The idea the fault exercises ("polarity").
            Concept             NVARCHAR(100)       NOT NULL,
            Severity            NVARCHAR(10)        NOT NULL,
            -- 0 hides it from the simulator's list and from hints. A code attempts
            -- reference is deactivated, never deleted (FK below).
            IsActive            BIT                 NOT NULL
                CONSTRAINT DF_CircuitErrorTypes_IsActive DEFAULT (1),
            CreatedAt           DATETIME2(3)        NOT NULL
                CONSTRAINT DF_CircuitErrorTypes_CreatedAt DEFAULT (SYSUTCDATETIME()),
            UpdatedAt           DATETIME2(3)        NOT NULL
                CONSTRAINT DF_CircuitErrorTypes_UpdatedAt DEFAULT (SYSUTCDATETIME()),

            CONSTRAINT PK_CircuitErrorTypes PRIMARY KEY CLUSTERED (Code),
            CONSTRAINT CK_CircuitErrorTypes_Severity CHECK (Severity IN (N'Low', N'Medium', N'High')),
            -- BIN2 so [a-z] means exactly the lower-case letters, whatever the database
            -- collation; a case-insensitive range would let 'Open_Circuit' in.
            CONSTRAINT CK_CircuitErrorTypes_Code CHECK (
                LEN(Code) > 0
                AND Code COLLATE Latin1_General_BIN2 NOT LIKE N'%[^a-z0-9_]%'
                AND LEFT(Code, 1) <> N'_' AND RIGHT(Code, 1) <> N'_')
        );
    END

    -- The 14 original entries, exactly as Shared/Tutoring/CircuitErrorCatalogue.cs has
    -- them. Missing codes only, so a re-run keeps whatever an admin has changed since.
    INSERT INTO Tutoring.CircuitErrorTypes (Code, ModelDescription, LabelAr, LabelEn, Concept, Severity)
    SELECT s.Code, s.ModelDescription, s.LabelAr, s.LabelEn, s.Concept, s.Severity
    FROM (VALUES
        (N'open_circuit',
         N'The circuit is not a closed loop, so no current can flow.',
         N'الدائرة مفتوحة، التيار مش لاقي طريق يكمّل فيه',
         N'The circuit isn''t closed, so current can''t flow.',
         N'closed loop', N'Medium'),
        (N'short_circuit',
         N'Current takes a path with almost no resistance and bypasses the load.',
         N'فيه قصر في الدائرة: التيار بياخد طريق مختصر من غير ما يعدّي على الحِمل',
         N'There''s a short circuit: current skips the load.',
         N'short circuit', N'High'),
        (N'reversed_polarity',
         N'A polarised part (LED, diode, electrolytic capacitor, battery) is connected the wrong way round.',
         N'فيه قطعة متوصّلة بالعكس (الموجب مكان السالب)',
         N'A part is connected the wrong way round.',
         N'polarity', N'Medium'),
        (N'missing_resistor',
         N'An LED or similar part has no current-limiting resistor in series.',
         N'اللمبة (LED) محتاجة مقاومة معاها عشان ما تتحرقش',
         N'The LED needs a resistor in series.',
         N'current limiting', N'High'),
        (N'missing_power_source',
         N'There is no battery or power source in the circuit.',
         N'الدائرة مافيهاش بطارية أو مصدر كهربا',
         N'The circuit has no power source.',
         N'power source', N'Low'),
        (N'unconnected_terminal',
         N'A component has a terminal or pin that is not connected to anything.',
         N'فيه طرف في قطعة مش متوصّل بحاجة',
         N'A component has a loose terminal.',
         N'connections', N'Low'),
        (N'switch_open',
         N'The switch is in the off position, so the loop is broken there.',
         N'المفتاح مقفول (مفصول)، فالدائرة مقطوعة عنده',
         N'The switch is off.',
         N'switches', N'Low'),
        (N'overcurrent',
         N'More current flows through a part than it can safely carry.',
         N'التيار اللي بيعدّي في قطعة أكبر من اللي تستحمله',
         N'Too much current through a part.',
         N'current', N'High'),
        (N'overvoltage',
         N'A part receives a higher voltage than it is rated for.',
         N'قطعة واخدة جهد (فولت) أعلى من المسموح ليها',
         N'A part gets too much voltage.',
         N'voltage', N'High'),
        (N'wrong_component',
         N'A different component was used where the design needs another one.',
         N'القطعة دي مش هي المطلوبة في المكان ده',
         N'The wrong component is in this place.',
         N'components', N'Medium'),
        (N'wrong_resistor_value',
         N'A resistor''s value is far from what the circuit needs.',
         N'قيمة المقاومة بعيدة عن المطلوب',
         N'The resistor value is off.',
         N'resistance', N'Medium'),
        (N'series_parallel_mismatch',
         N'Parts that should be in series are in parallel, or the reverse.',
         N'قطع متوصّلة توالي وهي المفروض توازي، أو العكس',
         N'Series and parallel are mixed up.',
         N'series and parallel', N'Medium'),
        (N'battery_empty',
         N'The simulated battery is flat, so it supplies no voltage.',
         N'البطارية فاضية في المحاكاة',
         N'The battery is empty.',
         N'power source', N'Low'),
        (N'ground_missing',
         N'The circuit has no common ground or return path to the source''s negative.',
         N'مافيش رجوع للسالب (الأرضي) في الدائرة',
         N'There''s no return path to negative.',
         N'ground', N'Medium')
    ) AS s (Code, ModelDescription, LabelAr, LabelEn, Concept, Severity)
    WHERE NOT EXISTS (SELECT 1 FROM Tutoring.CircuitErrorTypes t WHERE t.Code = s.Code);

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 2 — Tutoring.CircuitAttemptErrors, and CircuitAttempts.ClientVersion
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'Tutoring.CircuitAttempts', N'ClientVersion') IS NULL
        -- The app's or simulator's build, when the request said. Optional.
        ALTER TABLE Tutoring.CircuitAttempts ADD ClientVersion NVARCHAR(50) NULL;

    IF OBJECT_ID(N'Tutoring.CircuitAttemptErrors', N'U') IS NULL
    BEGIN
        CREATE TABLE Tutoring.CircuitAttemptErrors
        (
            Id                  BIGINT IDENTITY(1,1)    NOT NULL,
            CircuitAttemptId    BIGINT                  NOT NULL,
            -- Copied from the attempt; never changes (see header, part 2).
            UserId              UNIQUEIDENTIFIER        NOT NULL,
            Code                NVARCHAR(40)            NOT NULL,
            -- 1-based order in which the simulator reported it.
            Position            SMALLINT                NOT NULL,
            Resolved            BIT                     NOT NULL
                CONSTRAINT DF_CircuitAttemptErrors_Resolved DEFAULT (0),
            ResolvedAt          DATETIME2(3)            NULL,
            -- Learner | Inferred.
            ResolvedBy          NVARCHAR(10)            NULL,
            -- Whether hints were produced for this attempt: what "did the hint work"
            -- is measured against.
            HintGiven           BIT                     NOT NULL
                CONSTRAINT DF_CircuitAttemptErrors_HintGiven DEFAULT (0),
            -- Copied from the attempt.
            CreatedAt           DATETIME2(3)            NOT NULL,

            CONSTRAINT PK_CircuitAttemptErrors PRIMARY KEY CLUSTERED (Id),
            CONSTRAINT UQ_CircuitAttemptErrors_Attempt_Code UNIQUE (CircuitAttemptId, Code),
            CONSTRAINT FK_CircuitAttemptErrors_CircuitAttempts FOREIGN KEY (CircuitAttemptId)
                REFERENCES Tutoring.CircuitAttempts (Id) ON DELETE CASCADE,
            -- No cascade: a referenced catalogue entry cannot be deleted, only deactivated.
            CONSTRAINT FK_CircuitAttemptErrors_CircuitErrorTypes FOREIGN KEY (Code)
                REFERENCES Tutoring.CircuitErrorTypes (Code),
            CONSTRAINT CK_CircuitAttemptErrors_Position CHECK (Position >= 1),
            CONSTRAINT CK_CircuitAttemptErrors_ResolvedBy
                CHECK (ResolvedBy IS NULL OR ResolvedBy IN (N'Learner', N'Inferred')),
            CONSTRAINT CK_CircuitAttemptErrors_Resolution CHECK (
                (Resolved = 0 AND ResolvedAt IS NULL AND ResolvedBy IS NULL)
             OR (Resolved = 1 AND ResolvedAt IS NOT NULL AND ResolvedBy IS NOT NULL))
        );

        -- A learner's recent history: scoring, "seen before", inference.
        CREATE INDEX IX_CircuitAttemptErrors_UserId_CreatedAt
            ON Tutoring.CircuitAttemptErrors (UserId, CreatedAt) INCLUDE (Code, Resolved);

        -- Per-code analytics, the admin's code filter, "is this code referenced?".
        CREATE INDEX IX_CircuitAttemptErrors_Code_CreatedAt
            ON Tutoring.CircuitAttemptErrors (Code, CreatedAt) INCLUDE (UserId, Resolved);

        -- Date-range analytics across all learners and codes.
        CREATE INDEX IX_CircuitAttemptErrors_CreatedAt
            ON Tutoring.CircuitAttemptErrors (CreatedAt) INCLUDE (Code, UserId, Resolved, HintGiven);
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 3 — Tutoring.UnknownCircuitCodes
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF OBJECT_ID(N'Tutoring.UnknownCircuitCodes', N'U') IS NULL
    BEGIN
        CREATE TABLE Tutoring.UnknownCircuitCodes
        (
            Id              BIGINT IDENTITY(1,1)    NOT NULL,
            -- NORMALIZED ([a-z0-9_], ≤ 40). The raw value is client text and is never stored.
            Code            NVARCHAR(40)            NOT NULL,
            -- '' when the request carried no version: NOT NULL so the unique key and
            -- the MERGE match on plain equality.
            ClientVersion   NVARCHAR(50)            NOT NULL
                CONSTRAINT DF_UnknownCircuitCodes_ClientVersion DEFAULT (N''),
            FirstSeenAt     DATETIME2(3)            NOT NULL,
            LastSeenAt      DATETIME2(3)            NOT NULL,
            SeenCount       BIGINT                  NOT NULL
                CONSTRAINT DF_UnknownCircuitCodes_SeenCount DEFAULT (1),

            CONSTRAINT PK_UnknownCircuitCodes PRIMARY KEY CLUSTERED (Id),
            -- One running count per key; the application MERGEs WITH (HOLDLOCK) into it.
            CONSTRAINT UQ_UnknownCircuitCodes_Code_ClientVersion UNIQUE (Code, ClientVersion),
            CONSTRAINT CK_UnknownCircuitCodes_SeenCount CHECK (SeenCount >= 1)
        );

        -- The admin list (most recently seen first) and the retention purge.
        CREATE INDEX IX_UnknownCircuitCodes_LastSeenAt
            ON Tutoring.UnknownCircuitCodes (LastSeenAt);
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Part 4 — convert CircuitAttempts.ErrorCodes, then drop it

   Dynamic SQL, because once the column is gone a static reference to it would
   fail to COMPILE on a re-run even inside the IF. Only attempts that have no
   CircuitAttemptErrors yet are converted.
   ========================================================================== */

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'Tutoring.CircuitAttempts', N'ErrorCodes') IS NOT NULL
    BEGIN
        EXEC sys.sp_executesql N'
            -- Peel one code off the front per step: the step number IS the reported
            -- position, which STRING_SPLIT would not guarantee. 20 codes per attempt in
            -- practice; the recursion limit covers the worst a 900-character list allows.
            ;WITH Split AS
            (
                SELECT a.Id AS AttemptId,
                       CAST(1 AS INT) AS Position,
                       CAST(LTRIM(RTRIM(LEFT(a.ErrorCodes, CHARINDEX(N'','', a.ErrorCodes + N'','') - 1))) AS NVARCHAR(900)) AS Code,
                       CAST(SUBSTRING(a.ErrorCodes, CHARINDEX(N'','', a.ErrorCodes + N'','') + 1, 900) AS NVARCHAR(900)) AS Rest
                FROM Tutoring.CircuitAttempts a
                WHERE a.ErrorCodes IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM Tutoring.CircuitAttemptErrors e WHERE e.CircuitAttemptId = a.Id)
                UNION ALL
                SELECT s.AttemptId,
                       s.Position + 1,
                       CAST(LTRIM(RTRIM(LEFT(s.Rest, CHARINDEX(N'','', s.Rest + N'','') - 1))) AS NVARCHAR(900)),
                       CAST(SUBSTRING(s.Rest, CHARINDEX(N'','', s.Rest + N'','') + 1, 900) AS NVARCHAR(900))
                FROM Split s
                WHERE LEN(s.Rest) > 0
            )
            SELECT AttemptId, Position, LOWER(Code) AS Code
            INTO #Codes
            FROM Split
            WHERE LEN(Code) > 0
            OPTION (MAXRECURSION 500);

            -- Each code once per attempt, at its first position; positions renumbered 1..n.
            SELECT c.AttemptId, c.Code,
                   ROW_NUMBER() OVER (PARTITION BY c.AttemptId ORDER BY MIN(c.Position)) AS Position
            INTO #Distinct
            FROM #Codes c
            GROUP BY c.AttemptId, c.Code;

            INSERT INTO Tutoring.CircuitAttemptErrors
                (CircuitAttemptId, UserId, Code, Position, Resolved, HintGiven, CreatedAt)
            SELECT d.AttemptId, a.UserId, t.Code,
                   CAST(ROW_NUMBER() OVER (PARTITION BY d.AttemptId ORDER BY d.Position) AS SMALLINT),
                   0, a.HintsGiven, a.CreatedAt
            FROM #Distinct d
            JOIN Tutoring.CircuitAttempts a ON a.Id = d.AttemptId
            JOIN Tutoring.CircuitErrorTypes t ON t.Code = LEFT(d.Code, 40);

            -- Codes the catalogue does not know are counted, not lost. Normalized the way
            -- the application normalizes: the rare legacy value that is not already an
            -- identifier is skipped rather than stored as client text.
            MERGE Tutoring.UnknownCircuitCodes WITH (HOLDLOCK) AS target
            USING (
                SELECT LEFT(d.Code, 40) AS Code, N'''' AS ClientVersion,
                       MIN(a.CreatedAt) AS FirstSeenAt, MAX(a.CreatedAt) AS LastSeenAt,
                       COUNT_BIG(*) AS SeenCount
                FROM #Distinct d
                JOIN Tutoring.CircuitAttempts a ON a.Id = d.AttemptId
                WHERE NOT EXISTS (SELECT 1 FROM Tutoring.CircuitErrorTypes t WHERE t.Code = LEFT(d.Code, 40))
                  AND d.Code COLLATE Latin1_General_BIN2 NOT LIKE N''%[^a-z0-9_]%''
                GROUP BY LEFT(d.Code, 40)
            ) AS source
               ON target.Code = source.Code AND target.ClientVersion = source.ClientVersion
            WHEN MATCHED THEN UPDATE SET
                SeenCount   = target.SeenCount + source.SeenCount,
                FirstSeenAt = CASE WHEN source.FirstSeenAt < target.FirstSeenAt THEN source.FirstSeenAt ELSE target.FirstSeenAt END,
                LastSeenAt  = CASE WHEN source.LastSeenAt  > target.LastSeenAt  THEN source.LastSeenAt  ELSE target.LastSeenAt  END
            WHEN NOT MATCHED THEN INSERT (Code, ClientVersion, FirstSeenAt, LastSeenAt, SeenCount)
                VALUES (source.Code, source.ClientVersion, source.FirstSeenAt, source.LastSeenAt, source.SeenCount);

            -- The inference rule, on the converted rows only, with its default window
            -- (Tutoring:CircuitResolutionWindowHours = 48): a later attempt by the same
            -- learner on the same concept that no longer reports the code resolved it.
            UPDATE e
               SET Resolved = 1, ResolvedBy = N''Inferred'', ResolvedAt = x.ResolvedAt
            FROM Tutoring.CircuitAttemptErrors e
            JOIN Tutoring.CircuitAttempts a ON a.Id = e.CircuitAttemptId
            CROSS APPLY (
                SELECT MIN(b.CreatedAt) AS ResolvedAt
                FROM Tutoring.CircuitAttempts b
                WHERE b.UserId = a.UserId
                  AND b.Concept = a.Concept
                  AND (b.CreatedAt > a.CreatedAt OR (b.CreatedAt = a.CreatedAt AND b.Id > a.Id))
                  AND b.CreatedAt <= DATEADD(HOUR, 48, a.CreatedAt)
                  AND EXISTS (SELECT 1 FROM Tutoring.CircuitAttemptErrors be WHERE be.CircuitAttemptId = b.Id)
                  AND NOT EXISTS (SELECT 1 FROM Tutoring.CircuitAttemptErrors be
                                  WHERE be.CircuitAttemptId = b.Id AND be.Code = e.Code)
            ) x
            WHERE e.Resolved = 0
              AND x.ResolvedAt IS NOT NULL
              AND e.CircuitAttemptId IN (SELECT AttemptId FROM #Distinct);

            DROP TABLE #Distinct;
            DROP TABLE #Codes;';

        IF OBJECT_ID(N'Tutoring.CK_CircuitAttempts_ErrorCodes', N'C') IS NOT NULL
            ALTER TABLE Tutoring.CircuitAttempts DROP CONSTRAINT CK_CircuitAttempts_ErrorCodes;

        EXEC sys.sp_executesql N'ALTER TABLE Tutoring.CircuitAttempts DROP COLUMN ErrorCodes;';
    END

COMMIT TRANSACTION;
GO


/* ============================================================================
   Verification — prints what should now be true. Nothing is changed here.
   ========================================================================== */

PRINT N'--- 015 verification ---';

SELECT name FROM sys.tables
WHERE  schema_id = SCHEMA_ID(N'Tutoring')
  AND  name IN (N'CircuitErrorTypes', N'CircuitAttemptErrors', N'UnknownCircuitCodes');
-- Expected: all three.

SELECT COUNT(*) AS SeededCodes FROM Tutoring.CircuitErrorTypes;
-- Expected: 14 on a fresh run (more once an admin has added codes).

SELECT COL_LENGTH(N'Tutoring.CircuitAttempts', N'ErrorCodes') AS ErrorCodesColumn;
-- Expected: NULL (dropped).

SELECT COUNT(*) AS AttemptsWithoutErrors
FROM   Tutoring.CircuitAttempts a
WHERE  NOT EXISTS (SELECT 1 FROM Tutoring.CircuitAttemptErrors e WHERE e.CircuitAttemptId = a.Id);
-- Expected: 0, unless a legacy row held only codes the catalogue does not know
-- (those are counted in Tutoring.UnknownCircuitCodes).

PRINT N'--- 015 done ---';
GO
