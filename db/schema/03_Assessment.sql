/* ============================================================================
   03 — the Assessment schema
   ----------------------------------------------------------------------------
   Creates the Assessment schema from nothing: 19 tables with their keys,
   defaults, checks and foreign keys, their indexes, and the reference rows the
   application needs.

   Run 00_CreateDatabase.sql first, then 01 … 05 in order. Tables: Categories,
   Languages, CategoryTranslations, Quizzes, QuizAttempts, QuizTranslations,
   Topics, Questions, QuestionOptions, QuestionOptionTranslations,
   QuestionTranslations, QuizAttemptQuestions, QuizAttemptEssayAnswers,
   QuizAttemptMistakes, QuestionHints, TopicTranslations, UserPlacementStages,
   UserPlacements, UserTopicStats.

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
IF EXISTS (SELECT 1 FROM sys.tables WHERE SCHEMA_NAME(schema_id) IN (N'Assessment'))
BEGIN
    RAISERROR(N'VoltDB already has tables in Assessment. These scripts build an empty database from scratch; upgrade an existing one with db/migrations. Nothing was changed.', 16, 1);
    SET NOEXEC ON;
END
GO

/* ==========================================================================
   Assessment
   ========================================================================== */

IF SCHEMA_ID(N'Assessment') IS NULL EXEC(N'CREATE SCHEMA [Assessment]');
GO

CREATE TABLE [Assessment].[Categories] (
    [Id]        tinyint NOT NULL,
    [Name]      nvarchar(100) NOT NULL,
    [SortOrder] smallint NOT NULL CONSTRAINT [DF_Categories_SortOrder] DEFAULT ((0)),
    [IsActive]  bit NOT NULL CONSTRAINT [DF_Categories_IsActive] DEFAULT ((1)),
    CONSTRAINT [PK_Categories] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Categories_Name] UNIQUE NONCLUSTERED ([Name])
);
GO

CREATE TABLE [Assessment].[Languages] (
    [Code]     nvarchar(5) NOT NULL,
    [Name]     nvarchar(50) NOT NULL,
    [IsActive] bit NOT NULL CONSTRAINT [DF_Languages_IsActive] DEFAULT ((1)),
    CONSTRAINT [PK_Languages] PRIMARY KEY CLUSTERED ([Code]),
    CONSTRAINT [UQ_Languages_Name] UNIQUE NONCLUSTERED ([Name])
);
GO

CREATE TABLE [Assessment].[CategoryTranslations] (
    [Id]           int IDENTITY(1,1) NOT NULL,
    [CategoryId]   tinyint NOT NULL,
    [LanguageCode] nvarchar(5) NOT NULL,
    [Name]         nvarchar(100) NOT NULL,
    CONSTRAINT [PK_CategoryTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_CategoryTranslations_CategoryId_Language] UNIQUE NONCLUSTERED ([CategoryId], [LanguageCode]),
    CONSTRAINT [FK_CategoryTranslations_Categories] FOREIGN KEY ([CategoryId]) REFERENCES [Assessment].[Categories] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_CategoryTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code])
);
GO

CREATE TABLE [Assessment].[Quizzes] (
    [Id]          int IDENTITY(1,1) NOT NULL,
    [Title]       nvarchar(300) NOT NULL,
    [Description] nvarchar(max) NULL,
    [QuizType]    nvarchar(30) NOT NULL CONSTRAINT [DF_Quizzes_QuizType] DEFAULT ('Standalone'),
    [LevelId]     int NULL,
    [LessonId]    int NULL,
    [IsActive]    bit NOT NULL CONSTRAINT [DF_Quizzes_IsActive] DEFAULT ((0)),
    [CreatedAt]   datetime2(3) NOT NULL CONSTRAINT [DF_Quizzes_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]   datetime2(3) NULL,
    [ImportKey]   nvarchar(100) NULL,
    CONSTRAINT [PK_Quizzes] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_Quizzes_QuizType] CHECK ([QuizType]='LevelSkip' OR [QuizType]='Placement' OR [QuizType]='Standalone' OR [QuizType]='LessonReview' OR [QuizType]='LessonQuiz' OR [QuizType]='LevelAssessment'),
    CONSTRAINT [CK_Quizzes_TypeMatchesReference] CHECK (([QuizType]='LevelSkip' OR [QuizType]='LevelAssessment') AND [LevelId] IS NOT NULL AND [LessonId] IS NULL OR ([QuizType]='LessonReview' OR [QuizType]='LessonQuiz') AND [LessonId] IS NOT NULL AND [LevelId] IS NULL OR ([QuizType]='Placement' OR [QuizType]='Standalone') AND [LevelId] IS NULL AND [LessonId] IS NULL)
);
GO

CREATE NONCLUSTERED INDEX [IX_Quizzes_IsActive] ON [Assessment].[Quizzes] ([IsActive]);
CREATE NONCLUSTERED INDEX [IX_Quizzes_LessonId] ON [Assessment].[Quizzes] ([LessonId]);
CREATE NONCLUSTERED INDEX [IX_Quizzes_LevelId] ON [Assessment].[Quizzes] ([LevelId]);
CREATE NONCLUSTERED INDEX [IX_Quizzes_QuizType] ON [Assessment].[Quizzes] ([QuizType]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Quizzes_ImportKey] ON [Assessment].[Quizzes] ([ImportKey]) WHERE ([ImportKey] IS NOT NULL);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Quizzes_OneActiveLessonQuizPerLesson] ON [Assessment].[Quizzes] ([LessonId]) WHERE ([QuizType]=N'LessonQuiz' AND [IsActive]=(1));
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Quizzes_OneActiveLevelSkipPerLevel] ON [Assessment].[Quizzes] ([LevelId]) WHERE ([QuizType]=N'LevelSkip' AND [IsActive]=(1));
CREATE UNIQUE NONCLUSTERED INDEX [UQ_Quizzes_OneActivePlacement] ON [Assessment].[Quizzes] ([QuizType]) WHERE ([QuizType]=N'Placement' AND [IsActive]=(1));
GO

CREATE TABLE [Assessment].[QuizAttempts] (
    [Id]                      bigint IDENTITY(1,1) NOT NULL,
    [QuizId]                  int NOT NULL,
    [UserId]                  uniqueidentifier NOT NULL,
    [QuestionsAnsweredCount]  smallint NOT NULL,
    [TotalQuestionsAtAttempt] smallint NOT NULL,
    [CorrectAnswersCount]     smallint NOT NULL,
    [WrongAnswersCount]       AS ([QuestionsAnsweredCount]-[CorrectAnswersCount]) PERSISTED,
    [ScorePercentage]         decimal(5, 2) NOT NULL,
    [Status]                  nvarchar(20) NOT NULL CONSTRAINT [DF_QuizAttempts_Status] DEFAULT ('InProgress'),
    [StartedAt]               datetime2(3) NOT NULL CONSTRAINT [DF_QuizAttempts_StartedAt] DEFAULT (sysutcdatetime()),
    [CompletedAt]             datetime2(3) NULL,
    [DurationSeconds]         AS (datediff(second,[StartedAt],[CompletedAt])) PERSISTED,
    [PreviousAttemptId]       bigint NULL,
    [RowVersion]              rowversion NOT NULL,
    CONSTRAINT [PK_QuizAttempts] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_QuizAttempts_PreviousAttempt] FOREIGN KEY ([PreviousAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]),
    CONSTRAINT [FK_QuizAttempts_Quizzes] FOREIGN KEY ([QuizId]) REFERENCES [Assessment].[Quizzes] ([Id]),
    CONSTRAINT [CK_QuizAttempts_AnsweredVsTotal] CHECK ([QuestionsAnsweredCount]<=[TotalQuestionsAtAttempt]),
    CONSTRAINT [CK_QuizAttempts_CompletedAfterStarted] CHECK ([CompletedAt] IS NULL OR [CompletedAt]>=[StartedAt]),
    CONSTRAINT [CK_QuizAttempts_CompletedRequiresAllAnswered] CHECK ([Status]<>'Completed' OR [QuestionsAnsweredCount]=[TotalQuestionsAtAttempt] AND [CompletedAt] IS NOT NULL),
    CONSTRAINT [CK_QuizAttempts_CorrectVsAnswered] CHECK ([CorrectAnswersCount]>=(0) AND [CorrectAnswersCount]<=[QuestionsAnsweredCount]),
    CONSTRAINT [CK_QuizAttempts_NotSelfReferencing] CHECK ([PreviousAttemptId] IS NULL OR [PreviousAttemptId]<>[Id]),
    CONSTRAINT [CK_QuizAttempts_ScorePercentage] CHECK ([ScorePercentage]>=(0) AND [ScorePercentage]<=(100)),
    CONSTRAINT [CK_QuizAttempts_Status] CHECK ([Status]='Abandoned' OR [Status]='Completed' OR [Status]='InProgress'),
    CONSTRAINT [CK_QuizAttempts_TotalQuestionsPositive] CHECK ([TotalQuestionsAtAttempt]>(0))
);
GO

CREATE NONCLUSTERED INDEX [IX_QuizAttempts_InProgress_StartedAt] ON [Assessment].[QuizAttempts] ([StartedAt]) WHERE ([Status]=N'InProgress');
CREATE NONCLUSTERED INDEX [IX_QuizAttempts_QuizId] ON [Assessment].[QuizAttempts] ([QuizId]);
CREATE NONCLUSTERED INDEX [IX_QuizAttempts_UserId_QuizId_StartedAt] ON [Assessment].[QuizAttempts] ([UserId], [QuizId], [StartedAt]);
CREATE UNIQUE NONCLUSTERED INDEX [UQ_QuizAttempts_OneInProgressPerUserQuiz] ON [Assessment].[QuizAttempts] ([UserId], [QuizId]) WHERE ([Status]=N'InProgress');
CREATE UNIQUE NONCLUSTERED INDEX [UQ_QuizAttempts_PreviousAttemptId] ON [Assessment].[QuizAttempts] ([PreviousAttemptId]) WHERE ([PreviousAttemptId] IS NOT NULL);
GO

CREATE TABLE [Assessment].[QuizTranslations] (
    [Id]           int IDENTITY(1,1) NOT NULL,
    [QuizId]       int NOT NULL,
    [LanguageCode] nvarchar(5) NOT NULL,
    [Title]        nvarchar(300) NOT NULL,
    [Description]  nvarchar(max) NULL,
    CONSTRAINT [PK_QuizTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuizTranslations_QuizId_Language] UNIQUE NONCLUSTERED ([QuizId], [LanguageCode]),
    CONSTRAINT [FK_QuizTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuizTranslations_Quizzes] FOREIGN KEY ([QuizId]) REFERENCES [Assessment].[Quizzes] ([Id]) ON DELETE CASCADE
);
GO

CREATE TABLE [Assessment].[Topics] (
    [Id]            int IDENTITY(1,1) NOT NULL,
    [Name]          nvarchar(200) NOT NULL,
    [Description]   nvarchar(max) NULL,
    [CategoryId]    tinyint NOT NULL,
    [LearningLevel] nvarchar(20) NOT NULL,
    [IsActive]      bit NOT NULL CONSTRAINT [DF_Topics_IsActive] DEFAULT ((1)),
    [CreatedAt]     datetime2(3) NOT NULL CONSTRAINT [DF_Topics_CreatedAt] DEFAULT (sysutcdatetime()),
    [UpdatedAt]     datetime2(3) NULL,
    CONSTRAINT [PK_Topics] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Topics_Name] UNIQUE NONCLUSTERED ([Name]),
    CONSTRAINT [FK_Topics_Categories] FOREIGN KEY ([CategoryId]) REFERENCES [Assessment].[Categories] ([Id]),
    CONSTRAINT [CK_Topics_LearningLevel] CHECK ([LearningLevel]='Advanced' OR [LearningLevel]='Intermediate' OR [LearningLevel]='Beginner')
);
GO

CREATE NONCLUSTERED INDEX [IX_Topics_CategoryId] ON [Assessment].[Topics] ([CategoryId]);
CREATE NONCLUSTERED INDEX [IX_Topics_LearningLevel] ON [Assessment].[Topics] ([LearningLevel]);
GO

CREATE TABLE [Assessment].[Questions] (
    [Id]               int IDENTITY(1,1) NOT NULL,
    [QuizId]           int NOT NULL,
    [TopicId]          int NULL,
    [QuestionText]     nvarchar(max) NOT NULL,
    [QuestionType]     nvarchar(30) NOT NULL CONSTRAINT [DF_Questions_QuestionType] DEFAULT ('MultipleChoice'),
    [ImageUrl]         nvarchar(500) NULL,
    [ImageDescription] nvarchar(1000) NULL,
    [EssayKeywords]    nvarchar(1000) NULL,
    [Difficulty]       nvarchar(20) NOT NULL CONSTRAINT [DF_Questions_Difficulty] DEFAULT ('Medium'),
    [DisplayOrder]     smallint NOT NULL CONSTRAINT [DF_Questions_DisplayOrder] DEFAULT ((0)),
    [Points]           tinyint NOT NULL CONSTRAINT [DF_Questions_Points] DEFAULT ((1)),
    [IsActive]         bit NOT NULL CONSTRAINT [DF_Questions_IsActive] DEFAULT ((0)),
    [CreatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_Questions_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_Questions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Questions_QuizId_DisplayOrder] UNIQUE NONCLUSTERED ([QuizId], [DisplayOrder]),
    CONSTRAINT [FK_Questions_Quizzes] FOREIGN KEY ([QuizId]) REFERENCES [Assessment].[Quizzes] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_Questions_Topics] FOREIGN KEY ([TopicId]) REFERENCES [Assessment].[Topics] ([Id]),
    CONSTRAINT [CK_Questions_Difficulty] CHECK ([Difficulty]='Advanced' OR [Difficulty]='Hard' OR [Difficulty]='Medium' OR [Difficulty]='Easy'),
    CONSTRAINT [CK_Questions_EssayKeywordsOnlyForEssay] CHECK ([EssayKeywords] IS NULL OR [QuestionType]='Essay'),
    CONSTRAINT [CK_Questions_ImageHasDescription] CHECK ([ImageUrl] IS NULL OR [ImageDescription] IS NOT NULL AND ltrim(rtrim([ImageDescription]))<>N''),
    CONSTRAINT [CK_Questions_Points] CHECK ([Points]>(0)),
    CONSTRAINT [CK_Questions_QuestionType] CHECK ([QuestionType]='Essay' OR [QuestionType]='TrueFalse' OR [QuestionType]='MultipleChoice')
);
GO

CREATE NONCLUSTERED INDEX [IX_Questions_Difficulty] ON [Assessment].[Questions] ([Difficulty]);
CREATE NONCLUSTERED INDEX [IX_Questions_QuestionType] ON [Assessment].[Questions] ([QuestionType]);
CREATE NONCLUSTERED INDEX [IX_Questions_TopicId] ON [Assessment].[Questions] ([TopicId]);
GO

CREATE TABLE [Assessment].[QuestionOptions] (
    [Id]               int IDENTITY(1,1) NOT NULL,
    [QuestionId]       int NOT NULL,
    [OptionText]       nvarchar(max) NULL,
    [ImageUrl]         nvarchar(500) NULL,
    [ImageDescription] nvarchar(1000) NULL,
    [IsCorrect]        bit NOT NULL CONSTRAINT [DF_QuestionOptions_IsCorrect] DEFAULT ((0)),
    [DisplayOrder]     smallint NOT NULL CONSTRAINT [DF_QuestionOptions_DisplayOrder] DEFAULT ((0)),
    [CreatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_QuestionOptions_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_QuestionOptions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuestionOptions_QuestionId_DisplayOrder] UNIQUE NONCLUSTERED ([QuestionId], [DisplayOrder]),
    CONSTRAINT [UQ_QuestionOptions_QuestionId_Id] UNIQUE NONCLUSTERED ([QuestionId], [Id]),
    CONSTRAINT [FK_QuestionOptions_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_QuestionOptions_ImageHasDescription] CHECK ([ImageUrl] IS NULL OR [ImageDescription] IS NOT NULL AND ltrim(rtrim([ImageDescription]))<>N''),
    CONSTRAINT [CK_QuestionOptions_TextOrImage] CHECK ([OptionText] IS NOT NULL OR [ImageUrl] IS NOT NULL)
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_QuestionOptions_OneCorrectPerQuestion] ON [Assessment].[QuestionOptions] ([QuestionId]) WHERE ([IsCorrect]=(1));
GO

CREATE TABLE [Assessment].[QuestionOptionTranslations] (
    [Id]               int IDENTITY(1,1) NOT NULL,
    [QuestionOptionId] int NOT NULL,
    [LanguageCode]     nvarchar(5) NOT NULL,
    [OptionText]       nvarchar(max) NULL,
    CONSTRAINT [PK_QuestionOptionTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuestionOptionTranslations_OptionId_Language] UNIQUE NONCLUSTERED ([QuestionOptionId], [LanguageCode]),
    CONSTRAINT [FK_QuestionOptionTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuestionOptionTranslations_QuestionOptions] FOREIGN KEY ([QuestionOptionId]) REFERENCES [Assessment].[QuestionOptions] ([Id]) ON DELETE CASCADE
);
GO

CREATE TABLE [Assessment].[QuestionTranslations] (
    [Id]           int IDENTITY(1,1) NOT NULL,
    [QuestionId]   int NOT NULL,
    [LanguageCode] nvarchar(5) NOT NULL,
    [QuestionText] nvarchar(max) NOT NULL,
    CONSTRAINT [PK_QuestionTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuestionTranslations_QuestionId_Language] UNIQUE NONCLUSTERED ([QuestionId], [LanguageCode]),
    CONSTRAINT [FK_QuestionTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuestionTranslations_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]) ON DELETE CASCADE
);
GO

CREATE TABLE [Assessment].[QuizAttemptQuestions] (
    [Id]              bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]   bigint NOT NULL,
    [QuestionId]      int NOT NULL,
    [TopicId]         int NULL,
    [Difficulty]      nvarchar(20) NOT NULL,
    [CorrectOptionId] int NULL,
    [QuestionType]    nvarchar(30) NOT NULL CONSTRAINT [DF_QuizAttemptQuestions_QuestionType] DEFAULT ('MultipleChoice'),
    [Points]          tinyint NOT NULL CONSTRAINT [DF_QuizAttemptQuestions_Points] DEFAULT ((1)),
    [CreatedAt]       datetime2(3) NOT NULL CONSTRAINT [DF_QuizAttemptQuestions_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_QuizAttemptQuestions] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuizAttemptQuestions_AttemptId_QuestionId] UNIQUE NONCLUSTERED ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptQuestions_QuestionId_CorrectOptionId] FOREIGN KEY ([QuestionId], [CorrectOptionId]) REFERENCES [Assessment].[QuestionOptions] ([QuestionId], [Id]),
    CONSTRAINT [FK_QuizAttemptQuestions_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]),
    CONSTRAINT [FK_QuizAttemptQuestions_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_QuizAttemptQuestions_Topics] FOREIGN KEY ([TopicId]) REFERENCES [Assessment].[Topics] ([Id]),
    CONSTRAINT [CK_QuizAttemptQuestions_Difficulty] CHECK ([Difficulty]='Advanced' OR [Difficulty]='Hard' OR [Difficulty]='Medium' OR [Difficulty]='Easy'),
    CONSTRAINT [CK_QuizAttemptQuestions_EssayHasNoKey] CHECK ([QuestionType]='Essay' AND [CorrectOptionId] IS NULL OR [QuestionType]<>'Essay' AND [CorrectOptionId] IS NOT NULL),
    CONSTRAINT [CK_QuizAttemptQuestions_Points] CHECK ([Points]>(0)),
    CONSTRAINT [CK_QuizAttemptQuestions_QuestionType] CHECK ([QuestionType]='Essay' OR [QuestionType]='TrueFalse' OR [QuestionType]='MultipleChoice')
);
GO

CREATE NONCLUSTERED INDEX [IX_QuizAttemptQuestions_QuestionId] ON [Assessment].[QuizAttemptQuestions] ([QuestionId]);
GO

CREATE TABLE [Assessment].[QuizAttemptEssayAnswers] (
    [Id]                   bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]        bigint NOT NULL,
    [QuestionId]           int NOT NULL,
    [AnswerText]           nvarchar(max) NOT NULL,
    [Status]               nvarchar(20) NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_Status] DEFAULT ('Pending'),
    [AwardedPoints]        tinyint NULL,
    [Feedback]             nvarchar(max) NULL,
    [GradedBy]             nvarchar(20) NULL,
    [GradedAt]             datetime2(3) NULL,
    [CreatedAt]            datetime2(3) NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_CreatedAt] DEFAULT (sysutcdatetime()),
    [LanguageCode]         nvarchar(5) NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_LanguageCode] DEFAULT (N'ar'),
    [MaxPoints]            tinyint NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_MaxPoints] DEFAULT ((1)),
    [AiOutcome]            nvarchar(20) NULL,
    [AiEvaluationAttempts] tinyint NOT NULL CONSTRAINT [DF_QuizAttemptEssayAnswers_AiEvaluationAttempts] DEFAULT ((0)),
    [AiLastAttemptAt]      datetime2(3) NULL,
    [AiClaimId]            uniqueidentifier NULL,
    [AiConfidence]         decimal(3, 2) NULL,
    CONSTRAINT [PK_QuizAttemptEssayAnswers] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuizAttemptEssayAnswers_AttemptId_QuestionId] UNIQUE NONCLUSTERED ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptEssayAnswers_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuizAttemptEssayAnswers_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]),
    CONSTRAINT [FK_QuizAttemptEssayAnswers_QuizAttemptQuestions] FOREIGN KEY ([QuizAttemptId], [QuestionId]) REFERENCES [Assessment].[QuizAttemptQuestions] ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptEssayAnswers_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_QuizAttemptEssayAnswers_AiConfidence] CHECK ([AiConfidence] IS NULL OR [AiConfidence]>=(0) AND [AiConfidence]<=(1)),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_AiOutcome] CHECK ([AiOutcome] IS NULL OR ([AiOutcome]='TimedOut' OR [AiOutcome]='Fallback' OR [AiOutcome]='Failed' OR [AiOutcome]='Declined' OR [AiOutcome]='Accepted')),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_AwardedWithinMax] CHECK ([AwardedPoints] IS NULL OR [AwardedPoints]<=[MaxPoints]),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_GradedBy] CHECK ([GradedBy] IS NULL OR ([GradedBy]='Keywords' OR [GradedBy]='Ai')),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_GradedIsComplete] CHECK ([Status]='Graded' AND [AwardedPoints] IS NOT NULL AND [GradedAt] IS NOT NULL AND [GradedBy] IS NOT NULL OR [Status]<>'Graded' AND [AwardedPoints] IS NULL AND [GradedAt] IS NULL AND [GradedBy] IS NULL),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_OutcomeMatchesStatus] CHECK ([Status]='Pending' AND [AiOutcome] IS NULL OR [Status]='Graded' AND ([AiOutcome]='Fallback' OR [AiOutcome]='Accepted') OR [Status]='NotGraded' AND ([AiOutcome]='TimedOut' OR [AiOutcome]='Failed' OR [AiOutcome]='Declined')),
    CONSTRAINT [CK_QuizAttemptEssayAnswers_Status] CHECK ([Status]='NotGraded' OR [Status]='Graded' OR [Status]='Pending')
);
GO

CREATE NONCLUSTERED INDEX [IX_QuizAttemptEssayAnswers_AiDue] ON [Assessment].[QuizAttemptEssayAnswers] ([CreatedAt]) INCLUDE ([AiLastAttemptAt], [AiEvaluationAttempts]) WHERE ([Status]=N'Pending' AND [AiOutcome] IS NULL);
CREATE NONCLUSTERED INDEX [IX_QuizAttemptEssayAnswers_QuestionId] ON [Assessment].[QuizAttemptEssayAnswers] ([QuestionId]);
CREATE NONCLUSTERED INDEX [IX_QuizAttemptEssayAnswers_Status] ON [Assessment].[QuizAttemptEssayAnswers] ([Status]) WHERE ([Status]=N'Pending');
GO

CREATE TABLE [Assessment].[QuizAttemptMistakes] (
    [Id]               bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]    bigint NOT NULL,
    [QuestionId]       int NOT NULL,
    [SelectedOptionId] int NOT NULL,
    [CreatedAt]        datetime2(3) NOT NULL CONSTRAINT [DF_QuizAttemptMistakes_CreatedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_QuizAttemptMistakes] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuizAttemptMistakes_AttemptId_QuestionId] UNIQUE NONCLUSTERED ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptMistakes_QuestionId_SelectedOptionId] FOREIGN KEY ([QuestionId], [SelectedOptionId]) REFERENCES [Assessment].[QuestionOptions] ([QuestionId], [Id]),
    CONSTRAINT [FK_QuizAttemptMistakes_Questions] FOREIGN KEY ([QuestionId]) REFERENCES [Assessment].[Questions] ([Id]),
    CONSTRAINT [FK_QuizAttemptMistakes_QuizAttemptQuestions] FOREIGN KEY ([QuizAttemptId], [QuestionId]) REFERENCES [Assessment].[QuizAttemptQuestions] ([QuizAttemptId], [QuestionId]),
    CONSTRAINT [FK_QuizAttemptMistakes_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE CASCADE
);
GO

CREATE NONCLUSTERED INDEX [IX_QuizAttemptMistakes_QuestionId] ON [Assessment].[QuizAttemptMistakes] ([QuestionId]);
GO

CREATE TABLE [Assessment].[QuestionHints] (
    [Id]                   bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]        bigint NOT NULL,
    [QuestionId]           int NOT NULL,
    [QuizAttemptMistakeId] bigint NULL,
    [HintText]             nvarchar(max) NOT NULL,
    [HintSequence]         tinyint NOT NULL,
    [AttemptNumber]        tinyint NULL,
    [LanguageCode]         nvarchar(5) NOT NULL CONSTRAINT [DF_QuestionHints_LanguageCode] DEFAULT (N'ar'),
    [GeneratedAt]          datetime2(3) NOT NULL CONSTRAINT [DF_QuestionHints_GeneratedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_QuestionHints] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_QuestionHints_AttemptId_QuestionId_Language_Sequence] UNIQUE NONCLUSTERED ([QuizAttemptId], [QuestionId], [LanguageCode], [HintSequence]),
    CONSTRAINT [FK_QuestionHints_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_QuestionHints_QuizAttemptMistakes] FOREIGN KEY ([QuizAttemptMistakeId]) REFERENCES [Assessment].[QuizAttemptMistakes] ([Id]),
    CONSTRAINT [FK_QuestionHints_QuizAttemptQuestions] FOREIGN KEY ([QuizAttemptId], [QuestionId]) REFERENCES [Assessment].[QuizAttemptQuestions] ([QuizAttemptId], [QuestionId]) ON DELETE CASCADE,
    CONSTRAINT [CK_QuestionHints_AttemptNumber] CHECK ([AttemptNumber] IS NULL OR [AttemptNumber]>=(1) AND [AttemptNumber]<=(5)),
    CONSTRAINT [CK_QuestionHints_HintSequence] CHECK ([HintSequence]>(0))
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_QuestionHints_AttemptId_QuestionId_AttemptNumber] ON [Assessment].[QuestionHints] ([QuizAttemptId], [QuestionId], [AttemptNumber]) WHERE ([AttemptNumber] IS NOT NULL);
GO

CREATE TABLE [Assessment].[TopicTranslations] (
    [Id]           int IDENTITY(1,1) NOT NULL,
    [TopicId]      int NOT NULL,
    [LanguageCode] nvarchar(5) NOT NULL,
    [Name]         nvarchar(200) NOT NULL,
    [Description]  nvarchar(max) NULL,
    CONSTRAINT [PK_TopicTranslations] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_TopicTranslations_TopicId_Language] UNIQUE NONCLUSTERED ([TopicId], [LanguageCode]),
    CONSTRAINT [FK_TopicTranslations_Languages] FOREIGN KEY ([LanguageCode]) REFERENCES [Assessment].[Languages] ([Code]),
    CONSTRAINT [FK_TopicTranslations_Topics] FOREIGN KEY ([TopicId]) REFERENCES [Assessment].[Topics] ([Id]) ON DELETE CASCADE
);
GO

CREATE TABLE [Assessment].[UserPlacementStages] (
    [Id]              bigint IDENTITY(1,1) NOT NULL,
    [QuizAttemptId]   bigint NOT NULL,
    [StageNumber]     smallint NOT NULL,
    [LevelId]         int NOT NULL,
    [LevelRank]       smallint NOT NULL,
    [QuestionsAsked]  smallint NOT NULL,
    [CorrectAnswers]  smallint NULL,
    [TotalPoints]     smallint NOT NULL,
    [EarnedPoints]    smallint NULL,
    [ScorePercentage] decimal(5, 2) NULL,
    [Mastered]        bit NULL,
    [CreatedAt]       datetime2(3) NOT NULL CONSTRAINT [DF_UserPlacementStages_CreatedAt] DEFAULT (sysutcdatetime()),
    [GradedAt]        datetime2(3) NULL,
    CONSTRAINT [PK_UserPlacementStages] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_UserPlacementStages_AttemptId_LevelId] UNIQUE NONCLUSTERED ([QuizAttemptId], [LevelId]),
    CONSTRAINT [UQ_UserPlacementStages_AttemptId_StageNumber] UNIQUE NONCLUSTERED ([QuizAttemptId], [StageNumber]),
    CONSTRAINT [FK_UserPlacementStages_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [CK_UserPlacementStages_GradedIsComplete] CHECK ([Mastered] IS NULL AND [CorrectAnswers] IS NULL AND [EarnedPoints] IS NULL AND [ScorePercentage] IS NULL AND [GradedAt] IS NULL OR [Mastered] IS NOT NULL AND [CorrectAnswers] IS NOT NULL AND [EarnedPoints] IS NOT NULL AND [ScorePercentage] IS NOT NULL AND [GradedAt] IS NOT NULL),
    CONSTRAINT [CK_UserPlacementStages_LevelRank] CHECK ([LevelRank]>=(0)),
    CONSTRAINT [CK_UserPlacementStages_QuestionsAsked] CHECK ([QuestionsAsked]>(0)),
    CONSTRAINT [CK_UserPlacementStages_ScorePercentage] CHECK ([ScorePercentage] IS NULL OR [ScorePercentage]>=(0) AND [ScorePercentage]<=(100)),
    CONSTRAINT [CK_UserPlacementStages_StageNumber] CHECK ([StageNumber]>(0))
);
GO

CREATE TABLE [Assessment].[UserPlacements] (
    [Id]                     bigint IDENTITY(1,1) NOT NULL,
    [UserId]                 uniqueidentifier NOT NULL,
    [QuizAttemptId]          bigint NOT NULL,
    [PlacedLevelId]          int NOT NULL,
    [ScorePercentage]        decimal(5, 2) NOT NULL,
    [PassPercentage]         tinyint NOT NULL,
    [PlacedAt]               datetime2(3) NOT NULL CONSTRAINT [DF_UserPlacements_PlacedAt] DEFAULT (sysutcdatetime()),
    [TrackId]                int NULL,
    [QuestionsAsked]         smallint NOT NULL CONSTRAINT [DF_UserPlacements_QuestionsAsked] DEFAULT ((0)),
    [StoppedAtQuestionLimit] bit NOT NULL CONSTRAINT [DF_UserPlacements_StoppedAtQuestionLimit] DEFAULT ((0)),
    CONSTRAINT [PK_UserPlacements] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_UserPlacements_QuizAttemptId] UNIQUE NONCLUSTERED ([QuizAttemptId]),
    CONSTRAINT [FK_UserPlacements_QuizAttempts] FOREIGN KEY ([QuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]),
    CONSTRAINT [CK_UserPlacements_PassPercentage] CHECK ([PassPercentage]>=(1) AND [PassPercentage]<=(100)),
    CONSTRAINT [CK_UserPlacements_ScorePercentage] CHECK ([ScorePercentage]>=(0) AND [ScorePercentage]<=(100))
);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UQ_UserPlacements_UserId_TrackId] ON [Assessment].[UserPlacements] ([UserId], [TrackId]);
GO

CREATE TABLE [Assessment].[UserTopicStats] (
    [Id]                     bigint IDENTITY(1,1) NOT NULL,
    [UserId]                 uniqueidentifier NOT NULL,
    [TopicId]                int NOT NULL,
    [Difficulty]             nvarchar(20) NOT NULL,
    [QuestionsAnsweredCount] int NOT NULL CONSTRAINT [DF_UserTopicStats_QAC] DEFAULT ((0)),
    [CorrectCount]           int NOT NULL CONSTRAINT [DF_UserTopicStats_CC] DEFAULT ((0)),
    [WrongCount]             AS ([QuestionsAnsweredCount]-[CorrectCount]) PERSISTED,
    [HintsUsedCount]         int NOT NULL CONSTRAINT [DF_UserTopicStats_HUC] DEFAULT ((0)),
    [LastQuizAttemptId]      bigint NULL,
    [LastPracticedAt]        datetime2(3) NULL,
    [UpdatedAt]              datetime2(3) NOT NULL CONSTRAINT [DF_UserTopicStats_UpdatedAt] DEFAULT (sysutcdatetime()),
    [RowVersion]             rowversion NOT NULL,
    CONSTRAINT [PK_UserTopicStats] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_UserTopicStats_UserId_TopicId_Difficulty] UNIQUE NONCLUSTERED ([UserId], [TopicId], [Difficulty]),
    CONSTRAINT [FK_UserTopicStats_QuizAttempts] FOREIGN KEY ([LastQuizAttemptId]) REFERENCES [Assessment].[QuizAttempts] ([Id]) ON DELETE SET NULL,
    CONSTRAINT [FK_UserTopicStats_Topics] FOREIGN KEY ([TopicId]) REFERENCES [Assessment].[Topics] ([Id]),
    CONSTRAINT [CK_UserTopicStats_CorrectCountNonNegative] CHECK ([CorrectCount]>=(0)),
    CONSTRAINT [CK_UserTopicStats_CorrectVsAnswered] CHECK ([CorrectCount]<=[QuestionsAnsweredCount]),
    CONSTRAINT [CK_UserTopicStats_Difficulty] CHECK ([Difficulty]='Advanced' OR [Difficulty]='Hard' OR [Difficulty]='Medium' OR [Difficulty]='Easy'),
    CONSTRAINT [CK_UserTopicStats_HintsUsedNonNegative] CHECK ([HintsUsedCount]>=(0)),
    CONSTRAINT [CK_UserTopicStats_QuestionsAnsweredNonNegative] CHECK ([QuestionsAnsweredCount]>=(0))
);
GO

CREATE NONCLUSTERED INDEX [IX_UserTopicStats_TopicId] ON [Assessment].[UserTopicStats] ([TopicId]);
GO

-- Reference rows for Assessment.
INSERT INTO [Assessment].[Languages] ([Code], [Name], [IsActive])
VALUES
    (N'ar', N'Arabic', 1),
    (N'en', N'English', 1);
GO

SET NOEXEC OFF;
GO
