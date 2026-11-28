/* ============================================================================
   05 — the Tutoring schema
   ----------------------------------------------------------------------------
   Creates the Tutoring schema from nothing: 9 tables with their keys,
   defaults, checks and foreign keys, their indexes, and the reference rows the
   application needs.

   Run 00_CreateDatabase.sql first, then 01 … 05 in order. Tables: AiSpend,
   AiSpendMonthly, AiUsageCounters, CircuitAttempts, CircuitErrorTypes,
   CircuitAttemptErrors, TutorConversations, TutorConversationTurns,
   UnknownCircuitCodes.

   Plain CREATE statements only: every key, default, check and foreign key
   is declared inside its CREATE TABLE, tables are created in foreign-key
   order, and nothing is ALTERed.

   Generated from db/test/000_baseline_users_learningcontent.sql +
   db/migrations 000 … 018_known_limits.sql.
   Do not edit by hand: change the schema with a new migration, then
   regenerate (db/schema/README.md). An integration test compares a database
   built from these scripts with one built by the migrations.
   ============================================================================ */

USE [VoltDB];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
GO

-- Built for an EMPTY database. An existing VoltDB is upgraded with db/migrations instead.
IF EXISTS (SELECT 1 FROM sys.tables WHERE SCHEMA_NAME(schema_id) IN (N'Tutoring'))
BEGIN
    RAISERROR(N'VoltDB already has tables in Tutoring. These scripts build an empty database from scratch; upgrade an existing one with db/migrations. Nothing was changed.', 16, 1);
    SET NOEXEC ON;
END
GO

/* ==========================================================================
   Tutoring
   ========================================================================== */

IF SCHEMA_ID(N'Tutoring') IS NULL EXEC(N'CREATE SCHEMA [Tutoring]');
GO

CREATE TABLE [Tutoring].[AiSpend] (
    [Id]               bigint IDENTITY(1,1) NOT NULL,
    [SpendDate]        date NOT NULL,
    [Provider]         nvarchar(20) NOT NULL,
    [Feature]          nvarchar(40) NOT NULL,
    [Model]            nvarchar(80) NOT NULL,
    [Calls]            bigint NOT NULL CONSTRAINT [DF_AiSpend_Calls] DEFAULT ((0)),
    [Refusals]         bigint NOT NULL CONSTRAINT [DF_AiSpend_Refusals] DEFAULT ((0)),
    [InputTokens]      bigint NOT NULL CONSTRAINT [DF_AiSpend_InputTokens] DEFAULT ((0)),
    [OutputTokens]     bigint NOT NULL CONSTRAINT [DF_AiSpend_OutputTokens] DEFAULT ((0)),
    [CacheReadTokens]  bigint NOT NULL CONSTRAINT [DF_AiSpend_CacheReadTokens] DEFAULT ((0)),
    [CacheWriteTokens] bigint NOT NULL CONSTRAINT [DF_AiSpend_CacheWriteTokens] DEFAULT ((0)),
    [UpdatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_AiSpend_UpdatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_AiSpend] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_AiSpend_Day_Provider_Feature_Model] UNIQUE NONCLUSTERED ([SpendDate], [Provider], [Feature], [Model]),
    CONSTRAINT [CK_AiSpend_NonNegative] CHECK ([Calls]>=(0) AND [Refusals]>=(0) AND [InputTokens]>=(0) AND [OutputTokens]>=(0) AND [CacheReadTokens]>=(0) AND [CacheWriteTokens]>=(0)),
    CONSTRAINT [CK_AiSpend_Provider] CHECK ([Provider]=N'UserKey' OR [Provider]=N'Gemini' OR [Provider]=N'Direct' OR [Provider]=N'FastApi')
);
GO

CREATE TABLE [Tutoring].[AiSpendMonthly] (
    [Id]               bigint IDENTITY(1,1) NOT NULL,
    [SpendMonth]       date NOT NULL,
    [Provider]         nvarchar(20) NOT NULL,
    [Feature]          nvarchar(40) NOT NULL,
    [Model]            nvarchar(80) NOT NULL,
    [Calls]            bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_Calls] DEFAULT ((0)),
    [Refusals]         bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_Refusals] DEFAULT ((0)),
    [InputTokens]      bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_InputTokens] DEFAULT ((0)),
    [OutputTokens]     bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_OutputTokens] DEFAULT ((0)),
    [CacheReadTokens]  bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_CacheReadTokens] DEFAULT ((0)),
    [CacheWriteTokens] bigint NOT NULL CONSTRAINT [DF_AiSpendMonthly_CacheWriteTokens] DEFAULT ((0)),
    [UpdatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_AiSpendMonthly_UpdatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_AiSpendMonthly] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_AiSpendMonthly_FirstOfMonth] CHECK (datepart(day,[SpendMonth])=(1)),
    CONSTRAINT [CK_AiSpendMonthly_NonNegative] CHECK ([Calls]>=(0) AND [Refusals]>=(0) AND [InputTokens]>=(0) AND [OutputTokens]>=(0) AND [CacheReadTokens]>=(0) AND [CacheWriteTokens]>=(0)),
    CONSTRAINT [CK_AiSpendMonthly_Provider] CHECK ([Provider]=N'UserKey' OR [Provider]=N'Gemini' OR [Provider]=N'Direct' OR [Provider]=N'FastApi')
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_AiSpendMonthly_Month_Provider_Feature_Model] ON [Tutoring].[AiSpendMonthly] ([SpendMonth], [Provider], [Feature], [Model]);
GO

CREATE TABLE [Tutoring].[AiUsageCounters] (
    [Id]                    bigint IDENTITY(1,1) NOT NULL,
    [UserId]                uniqueidentifier NOT NULL,
    [Feature]               nvarchar(30) NOT NULL,
    [MinuteWindowStartedAt] datetime2(3) NOT NULL,
    [MinuteCalls]           smallint NOT NULL CONSTRAINT [DF_AiUsageCounters_MinuteCalls] DEFAULT ((0)),
    [DayWindowStartedAt]    datetime2(3) NOT NULL,
    [DayCalls]              int NOT NULL CONSTRAINT [DF_AiUsageCounters_DayCalls] DEFAULT ((0)),
    [TotalCalls]            bigint NOT NULL CONSTRAINT [DF_AiUsageCounters_TotalCalls] DEFAULT ((0)),
    [RefusalsToday]         int NOT NULL CONSTRAINT [DF_AiUsageCounters_RefusalsToday] DEFAULT ((0)),
    [UpdatedAt]             datetime2(3) NOT NULL CONSTRAINT [DF_AiUsageCounters_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]            rowversion NOT NULL,
    CONSTRAINT [PK_AiUsageCounters] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_AiUsageCounters_UserId_Feature] UNIQUE NONCLUSTERED ([UserId], [Feature]),
    CONSTRAINT [CK_AiUsageCounters_DayCalls] CHECK ([DayCalls]>=(0)),
    CONSTRAINT [CK_AiUsageCounters_MinuteCalls] CHECK ([MinuteCalls]>=(0)),
    CONSTRAINT [CK_AiUsageCounters_RefusalsToday] CHECK ([RefusalsToday]>=(0)),
    CONSTRAINT [CK_AiUsageCounters_TotalCalls] CHECK ([TotalCalls]>=(0))
);
GO

CREATE TABLE [Tutoring].[CircuitAttempts] (
    [Id]            bigint IDENTITY(1,1) NOT NULL,
    [UserId]        uniqueidentifier NOT NULL,
    [Concept]       nvarchar(100) NOT NULL,
    [HintsGiven]    bit NOT NULL CONSTRAINT [DF_CircuitAttempts_HintsGiven] DEFAULT ((0)),
    [CreatedAt]     datetime2(3) NOT NULL CONSTRAINT [DF_CircuitAttempts_CreatedAt] DEFAULT (sysutcdatetime()),
    [ClientVersion] nvarchar(50) NULL,
    CONSTRAINT [PK_CircuitAttempts] PRIMARY KEY CLUSTERED ([Id])
);
GO

CREATE NONCLUSTERED INDEX [IX_CircuitAttempts_CreatedAt] ON [Tutoring].[CircuitAttempts] ([CreatedAt]);
CREATE NONCLUSTERED INDEX [IX_CircuitAttempts_UserId_CreatedAt] ON [Tutoring].[CircuitAttempts] ([UserId], [CreatedAt]);
GO

CREATE TABLE [Tutoring].[CircuitErrorTypes] (
    [Code]             nvarchar(40) NOT NULL,
    [ModelDescription] nvarchar(500) NOT NULL,
    [LabelAr]          nvarchar(200) NOT NULL,
    [LabelEn]          nvarchar(200) NOT NULL,
    [Concept]          nvarchar(100) NOT NULL,
    [Severity]         nvarchar(10) NOT NULL,
    [IsActive]         bit NOT NULL CONSTRAINT [DF_CircuitErrorTypes_IsActive] DEFAULT ((1)),
    [CreatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_CircuitErrorTypes_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_CircuitErrorTypes_UpdatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_CircuitErrorTypes] PRIMARY KEY CLUSTERED ([Code]),
    CONSTRAINT [CK_CircuitErrorTypes_Code] CHECK (len([Code])>(0) AND NOT ([Code]) collate Latin1_General_BIN2 like N'%[^a-z0-9_]%' AND left([Code],(1))<>N'_' AND right([Code],(1))<>N'_'),
    CONSTRAINT [CK_CircuitErrorTypes_Severity] CHECK ([Severity]=N'High' OR [Severity]=N'Medium' OR [Severity]=N'Low')
);
GO

CREATE TABLE [Tutoring].[CircuitAttemptErrors] (
    [Id]               bigint IDENTITY(1,1) NOT NULL,
    [CircuitAttemptId] bigint NOT NULL,
    [UserId]           uniqueidentifier NOT NULL,
    [Code]             nvarchar(40) NOT NULL,
    [Position]         smallint NOT NULL,
    [Resolved]         bit NOT NULL CONSTRAINT [DF_CircuitAttemptErrors_Resolved] DEFAULT ((0)),
    [ResolvedAt]       datetime2(3) NULL,
    [ResolvedBy]       nvarchar(10) NULL,
    [HintGiven]        bit NOT NULL CONSTRAINT [DF_CircuitAttemptErrors_HintGiven] DEFAULT ((0)),
    [CreatedAt]        datetime2(3) NOT NULL,
    CONSTRAINT [PK_CircuitAttemptErrors] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_CircuitAttemptErrors_Attempt_Code] UNIQUE NONCLUSTERED ([CircuitAttemptId], [Code]),
    CONSTRAINT [FK_CircuitAttemptErrors_CircuitAttempts] FOREIGN KEY ([CircuitAttemptId]) REFERENCES [Tutoring].[CircuitAttempts] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_CircuitAttemptErrors_CircuitErrorTypes] FOREIGN KEY ([Code]) REFERENCES [Tutoring].[CircuitErrorTypes] ([Code]),
    CONSTRAINT [CK_CircuitAttemptErrors_Position] CHECK ([Position]>=(1)),
    CONSTRAINT [CK_CircuitAttemptErrors_Resolution] CHECK ([Resolved]=(0) AND [ResolvedAt] IS NULL AND [ResolvedBy] IS NULL OR [Resolved]=(1) AND [ResolvedAt] IS NOT NULL AND [ResolvedBy] IS NOT NULL),
    CONSTRAINT [CK_CircuitAttemptErrors_ResolvedBy] CHECK ([ResolvedBy] IS NULL OR ([ResolvedBy]=N'Inferred' OR [ResolvedBy]=N'Learner'))
);
GO

CREATE NONCLUSTERED INDEX [IX_CircuitAttemptErrors_Code_CreatedAt] ON [Tutoring].[CircuitAttemptErrors] ([Code], [CreatedAt]) INCLUDE ([UserId], [Resolved]);
CREATE NONCLUSTERED INDEX [IX_CircuitAttemptErrors_CreatedAt] ON [Tutoring].[CircuitAttemptErrors] ([CreatedAt]) INCLUDE ([Code], [UserId], [Resolved], [HintGiven]);
CREATE NONCLUSTERED INDEX [IX_CircuitAttemptErrors_UserId_CreatedAt] ON [Tutoring].[CircuitAttemptErrors] ([UserId], [CreatedAt]) INCLUDE ([Code], [Resolved]);
GO

CREATE TABLE [Tutoring].[TutorConversations] (
    [Id]                bigint IDENTITY(1,1) NOT NULL,
    [UserId]            uniqueidentifier NOT NULL,
    [LessonId]          int NULL,
    [LessonTitle]       nvarchar(200) NOT NULL,
    [Topic]             nvarchar(100) NOT NULL,
    [LearningObjective] nvarchar(500) NULL,
    [LanguageCode]      nvarchar(5) NOT NULL,
    [LearningLevel]     tinyint NOT NULL,
    [Status]            nvarchar(20) NOT NULL CONSTRAINT [DF_TutorConversations_Status] DEFAULT ('Active'),
    [TurnsTaken]        smallint NOT NULL CONSTRAINT [DF_TutorConversations_TurnsTaken] DEFAULT ((0)),
    [ConceptUnderstood] bit NOT NULL CONSTRAINT [DF_TutorConversations_ConceptUnderstood] DEFAULT ((0)),
    [PendingQuestion]   nvarchar(1000) NULL,
    [LastFeedback]      nvarchar(2000) NULL,
    [StartedAt]         datetime2(3) NOT NULL CONSTRAINT [DF_TutorConversations_StartedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]         datetime2(3) NOT NULL CONSTRAINT [DF_TutorConversations_UpdatedAt] DEFAULT (sysutcdatetime()),
    [CompletedAt]       datetime2(3) NULL,
    [RowVersion]        rowversion NOT NULL,
    CONSTRAINT [PK_TutorConversations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_TutorConversations_CompletedMatchesStatus] CHECK ([Status]='Active' AND [CompletedAt] IS NULL OR [Status]<>'Active' AND [CompletedAt] IS NOT NULL),
    CONSTRAINT [CK_TutorConversations_LearningLevel] CHECK ([LearningLevel]=(2) OR [LearningLevel]=(1)),
    CONSTRAINT [CK_TutorConversations_Status] CHECK ([Status]='Abandoned' OR [Status]='Finished' OR [Status]='Active'),
    CONSTRAINT [CK_TutorConversations_TurnsTaken] CHECK ([TurnsTaken]>=(0))
);
GO

CREATE NONCLUSTERED INDEX [IX_TutorConversations_CompletedAt] ON [Tutoring].[TutorConversations] ([CompletedAt]) INCLUDE ([Status]) WHERE ([CompletedAt] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_TutorConversations_UserId_StartedAt] ON [Tutoring].[TutorConversations] ([UserId], [StartedAt]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_TutorConversations_OneActivePerUser] ON [Tutoring].[TutorConversations] ([UserId]) WHERE ([Status]=N'Active');
GO

CREATE TABLE [Tutoring].[TutorConversationTurns] (
    [Id]                  bigint IDENTITY(1,1) NOT NULL,
    [TutorConversationId] bigint NOT NULL,
    [TurnNumber]          smallint NOT NULL,
    [AiQuestion]          nvarchar(1000) NULL,
    [ChildAnswer]         nvarchar(2000) NULL,
    [Feedback]            nvarchar(2000) NULL,
    [AnswerEvaluation]    nvarchar(20) NULL,
    [NextAction]          nvarchar(20) NULL,
    [NextQuestion]        nvarchar(1000) NULL,
    [ConceptUnderstood]   bit NOT NULL CONSTRAINT [DF_TutorConversationTurns_ConceptUnderstood] DEFAULT ((0)),
    [Confidence]          decimal(3, 2) NULL,
    [FallbackRequired]    bit NOT NULL CONSTRAINT [DF_TutorConversationTurns_FallbackRequired] DEFAULT ((0)),
    [CreatedAt]           datetime2(3) NOT NULL CONSTRAINT [DF_TutorConversationTurns_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_TutorConversationTurns] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_TutorConversationTurns_ConversationId_TurnNumber] UNIQUE NONCLUSTERED ([TutorConversationId], [TurnNumber]),
    CONSTRAINT [FK_TutorConversationTurns_TutorConversations] FOREIGN KEY ([TutorConversationId]) REFERENCES [Tutoring].[TutorConversations] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_TutorConversationTurns_Confidence] CHECK ([Confidence] IS NULL OR [Confidence]>=(0) AND [Confidence]<=(1)),
    CONSTRAINT [CK_TutorConversationTurns_TurnNumber] CHECK ([TurnNumber]>(0))
);
GO

CREATE TABLE [Tutoring].[UnknownCircuitCodes] (
    [Id]            bigint IDENTITY(1,1) NOT NULL,
    [Code]          nvarchar(40) NOT NULL,
    [ClientVersion] nvarchar(50) NOT NULL CONSTRAINT [DF_UnknownCircuitCodes_ClientVersion] DEFAULT (N''),
    [FirstSeenAt]   datetime2(3) NOT NULL,
    [LastSeenAt]    datetime2(3) NOT NULL,
    [SeenCount]     bigint NOT NULL CONSTRAINT [DF_UnknownCircuitCodes_SeenCount] DEFAULT ((1)),
    CONSTRAINT [PK_UnknownCircuitCodes] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_UnknownCircuitCodes_Code_ClientVersion] UNIQUE NONCLUSTERED ([Code], [ClientVersion]),
    CONSTRAINT [CK_UnknownCircuitCodes_SeenCount] CHECK ([SeenCount]>=(1))
);
GO

CREATE NONCLUSTERED INDEX [IX_UnknownCircuitCodes_LastSeenAt] ON [Tutoring].[UnknownCircuitCodes] ([LastSeenAt]);
GO

-- Reference rows for Tutoring.
INSERT INTO [Tutoring].[CircuitErrorTypes] ([Code], [ModelDescription], [LabelAr], [LabelEn], [Concept], [Severity], [IsActive])
VALUES
    (N'battery_empty', N'The simulated battery is flat, so it supplies no voltage.', N'البطارية فاضية في المحاكاة', N'The battery is empty.', N'power source', N'Low', 1),
    (N'ground_missing', N'The circuit has no common ground or return path to the source''s negative.', N'مافيش رجوع للسالب (الأرضي) في الدائرة', N'There''s no return path to negative.', N'ground', N'Medium', 1),
    (N'missing_power_source', N'There is no battery or power source in the circuit.', N'الدائرة مافيهاش بطارية أو مصدر كهربا', N'The circuit has no power source.', N'power source', N'Low', 1),
    (N'missing_resistor', N'An LED or similar part has no current-limiting resistor in series.', N'اللمبة (LED) محتاجة مقاومة معاها عشان ما تتحرقش', N'The LED needs a resistor in series.', N'current limiting', N'High', 1),
    (N'open_circuit', N'The circuit is not a closed loop, so no current can flow.', N'الدائرة مفتوحة، التيار مش لاقي طريق يكمّل فيه', N'The circuit isn''t closed, so current can''t flow.', N'closed loop', N'Medium', 1),
    (N'overcurrent', N'More current flows through a part than it can safely carry.', N'التيار اللي بيعدّي في قطعة أكبر من اللي تستحمله', N'Too much current through a part.', N'current', N'High', 1),
    (N'overvoltage', N'A part receives a higher voltage than it is rated for.', N'قطعة واخدة جهد (فولت) أعلى من المسموح ليها', N'A part gets too much voltage.', N'voltage', N'High', 1),
    (N'reversed_polarity', N'A polarised part (LED, diode, electrolytic capacitor, battery) is connected the wrong way round.', N'فيه قطعة متوصّلة بالعكس (الموجب مكان السالب)', N'A part is connected the wrong way round.', N'polarity', N'Medium', 1),
    (N'series_parallel_mismatch', N'Parts that should be in series are in parallel, or the reverse.', N'قطع متوصّلة توالي وهي المفروض توازي، أو العكس', N'Series and parallel are mixed up.', N'series and parallel', N'Medium', 1),
    (N'short_circuit', N'Current takes a path with almost no resistance and bypasses the load.', N'فيه قصر في الدائرة: التيار بياخد طريق مختصر من غير ما يعدّي على الحِمل', N'There''s a short circuit: current skips the load.', N'short circuit', N'High', 1),
    (N'switch_open', N'The switch is in the off position, so the loop is broken there.', N'المفتاح مقفول (مفصول)، فالدائرة مقطوعة عنده', N'The switch is off.', N'switches', N'Low', 1),
    (N'unconnected_terminal', N'A component has a terminal or pin that is not connected to anything.', N'فيه طرف في قطعة مش متوصّل بحاجة', N'A component has a loose terminal.', N'connections', N'Low', 1),
    (N'wrong_component', N'A different component was used where the design needs another one.', N'القطعة دي مش هي المطلوبة في المكان ده', N'The wrong component is in this place.', N'components', N'Medium', 1),
    (N'wrong_resistor_value', N'A resistor''s value is far from what the circuit needs.', N'قيمة المقاومة بعيدة عن المطلوب', N'The resistor value is off.', N'resistance', N'Medium', 1);
GO

SET NOEXEC OFF;
GO
