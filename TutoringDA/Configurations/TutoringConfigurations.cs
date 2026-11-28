using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TutoringDA.Entities;

namespace TutoringDA.Configurations;

public class TutorConversationConfiguration : IEntityTypeConfiguration<TutorConversation>
{
    public void Configure(EntityTypeBuilder<TutorConversation> entity)
    {
        entity.ToTable("TutorConversations", "Tutoring", tb =>
        {
            tb.HasCheckConstraint("CK_TutorConversations_Status",
                "[Status] IN ('Active', 'Finished', 'Abandoned')");
            tb.HasCheckConstraint("CK_TutorConversations_LearningLevel",
                "[LearningLevel] IN (1, 2)");
            tb.HasCheckConstraint("CK_TutorConversations_TurnsTaken", "[TurnsTaken] >= 0");

            // A finished dialogue has an end; an active one does not.
            tb.HasCheckConstraint("CK_TutorConversations_CompletedMatchesStatus",
                "([Status] = 'Active' AND [CompletedAt] IS NULL) "
              + "OR ([Status] <> 'Active' AND [CompletedAt] IS NOT NULL)");
        });

        entity.HasKey(e => e.Id);

        entity.Property(e => e.LessonTitle).HasMaxLength(200);
        entity.Property(e => e.Topic).HasMaxLength(100);
        entity.Property(e => e.LearningObjective).HasMaxLength(500);
        entity.Property(e => e.LanguageCode).HasMaxLength(5);
        entity.Property(e => e.Status).HasMaxLength(20).HasDefaultValue("Active");
        entity.Property(e => e.PendingQuestion).HasMaxLength(1000);
        entity.Property(e => e.LastFeedback).HasMaxLength(2000);
        entity.Property(e => e.StartedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
        entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
        entity.Property(e => e.CompletedAt).HasPrecision(3);
        entity.Property(e => e.RowVersion).IsRowVersion();

        // One open dialogue per learner. Filtered on Active, so finished and
        // abandoned threads never block a new one.
        entity.HasIndex(e => e.UserId, "UQ_TutorConversations_OneActivePerUser")
            .IsUnique()
            .HasFilter("([Status]=N'Active')");

        entity.HasIndex(e => new { e.UserId, e.StartedAt }, "IX_TutorConversations_UserId_StartedAt");

        // The transcript purge's seek (migration 008). CompletedAt IS NOT NULL is exactly
        // "not Active", so active dialogues — never purged — stay out of it.
        entity.HasIndex(e => e.CompletedAt, "IX_TutorConversations_CompletedAt")
            .IncludeProperties(e => e.Status)
            .HasFilter("([CompletedAt] IS NOT NULL)");
    }
}

public class TutorConversationTurnConfiguration : IEntityTypeConfiguration<TutorConversationTurn>
{
    public void Configure(EntityTypeBuilder<TutorConversationTurn> entity)
    {
        entity.ToTable("TutorConversationTurns", "Tutoring", tb =>
            tb.HasCheckConstraint("CK_TutorConversationTurns_TurnNumber", "[TurnNumber] > 0"));

        entity.HasKey(e => e.Id);

        entity.Property(e => e.AiQuestion).HasMaxLength(1000);
        entity.Property(e => e.ChildAnswer).HasMaxLength(2000);
        entity.Property(e => e.Feedback).HasMaxLength(2000);
        entity.Property(e => e.AnswerEvaluation).HasMaxLength(20);
        entity.Property(e => e.NextAction).HasMaxLength(20);
        entity.Property(e => e.NextQuestion).HasMaxLength(1000);
        entity.Property(e => e.Confidence).HasPrecision(3, 2);
        entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

        // What makes a double-tapped "Send" harmless: the second insert of the same
        // turn number loses here, and the service reports the turn that was saved.
        entity.HasIndex(e => new { e.TutorConversationId, e.TurnNumber },
                "UQ_TutorConversationTurns_ConversationId_TurnNumber")
            .IsUnique();

        entity.HasOne(e => e.TutorConversation).WithMany(c => c.Turns)
            .HasForeignKey(e => e.TutorConversationId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_TutorConversationTurns_TutorConversations");
    }
}

public class AiUsageCounterConfiguration : IEntityTypeConfiguration<AiUsageCounter>
{
    public void Configure(EntityTypeBuilder<AiUsageCounter> entity)
    {
        entity.ToTable("AiUsageCounters", "Tutoring", tb =>
        {
            tb.HasCheckConstraint("CK_AiUsageCounters_MinuteCalls", "[MinuteCalls] >= 0");
            tb.HasCheckConstraint("CK_AiUsageCounters_DayCalls", "[DayCalls] >= 0");
            tb.HasCheckConstraint("CK_AiUsageCounters_TotalCalls", "[TotalCalls] >= 0");
            tb.HasCheckConstraint("CK_AiUsageCounters_RefusalsToday", "[RefusalsToday] >= 0");
        });

        entity.HasKey(e => e.Id);

        entity.Property(e => e.Feature).HasMaxLength(30);
        entity.Property(e => e.MinuteWindowStartedAt).HasPrecision(3);
        entity.Property(e => e.DayWindowStartedAt).HasPrecision(3);
        entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
        entity.Property(e => e.RowVersion).IsRowVersion();

        // One budget row per learner per feature; the windows roll over in place.
        entity.HasIndex(e => new { e.UserId, e.Feature }, "UQ_AiUsageCounters_UserId_Feature")
            .IsUnique();
    }
}

public class AiSpendConfiguration : IEntityTypeConfiguration<AiSpend>
{
    public void Configure(EntityTypeBuilder<AiSpend> entity)
    {
        entity.ToTable("AiSpend", "Tutoring", tb =>
        {
            tb.HasCheckConstraint("CK_AiSpend_Provider", "[Provider] IN ('FastApi', 'Direct', 'Gemini', 'UserKey')");
            tb.HasCheckConstraint("CK_AiSpend_NonNegative",
                "[Calls] >= 0 AND [Refusals] >= 0 AND [InputTokens] >= 0 AND [OutputTokens] >= 0 "
              + "AND [CacheReadTokens] >= 0 AND [CacheWriteTokens] >= 0");
        });

        entity.HasKey(e => e.Id);

        entity.Property(e => e.Provider).HasMaxLength(20);
        entity.Property(e => e.Feature).HasMaxLength(40);
        entity.Property(e => e.Model).HasMaxLength(80);
        entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

        // One running total per (day, provider, feature, model). The flush MERGEs into
        // it, so two instances flushing the same key both land instead of colliding.
        entity.HasIndex(e => new { e.SpendDate, e.Provider, e.Feature, e.Model }, "UQ_AiSpend_Day_Provider_Feature_Model")
            .IsUnique();
    }
}

public class AiSpendMonthlyConfiguration : IEntityTypeConfiguration<AiSpendMonthly>
{
    public void Configure(EntityTypeBuilder<AiSpendMonthly> entity)
    {
        entity.ToTable("AiSpendMonthly", "Tutoring", tb =>
        {
            tb.HasCheckConstraint("CK_AiSpendMonthly_Provider", "[Provider] IN ('FastApi', 'Direct', 'Gemini', 'UserKey')");
            tb.HasCheckConstraint("CK_AiSpendMonthly_FirstOfMonth", "DAY([SpendMonth]) = 1");
            tb.HasCheckConstraint("CK_AiSpendMonthly_NonNegative",
                "[Calls] >= 0 AND [Refusals] >= 0 AND [InputTokens] >= 0 AND [OutputTokens] >= 0 "
              + "AND [CacheReadTokens] >= 0 AND [CacheWriteTokens] >= 0");
        });

        entity.HasKey(e => e.Id);

        entity.Property(e => e.Provider).HasMaxLength(20);
        entity.Property(e => e.Feature).HasMaxLength(40);
        entity.Property(e => e.Model).HasMaxLength(80);
        entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

        entity.HasIndex(e => new { e.SpendMonth, e.Provider, e.Feature, e.Model }, "UQ_AiSpendMonthly_Month_Provider_Feature_Model")
            .IsUnique();
    }
}

public class CircuitAttemptConfiguration : IEntityTypeConfiguration<CircuitAttempt>
{
    public void Configure(EntityTypeBuilder<CircuitAttempt> entity)
    {
        // ErrorCodes (and CK_CircuitAttempts_ErrorCodes) were dropped by migration 015 once
        // their contents had been copied into CircuitAttemptErrors.
        entity.ToTable("CircuitAttempts", "Tutoring");

        entity.HasKey(e => e.Id);

        entity.Property(e => e.Concept).HasMaxLength(100);
        entity.Property(e => e.ClientVersion).HasMaxLength(50);
        entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

        // "This learner's recent attempts", and the admin's per-learner filter.
        entity.HasIndex(e => new { e.UserId, e.CreatedAt }, "IX_CircuitAttempts_UserId_CreatedAt");

        // The retention purge (oldest first) and the admin's date-range filter.
        entity.HasIndex(e => e.CreatedAt, "IX_CircuitAttempts_CreatedAt");
    }
}

public class CircuitAttemptErrorConfiguration : IEntityTypeConfiguration<CircuitAttemptError>
{
    public void Configure(EntityTypeBuilder<CircuitAttemptError> entity)
    {
        entity.ToTable("CircuitAttemptErrors", "Tutoring", tb =>
        {
            tb.HasCheckConstraint("CK_CircuitAttemptErrors_Position", "[Position] >= 1");
            tb.HasCheckConstraint("CK_CircuitAttemptErrors_ResolvedBy",
                "[ResolvedBy] IS NULL OR [ResolvedBy] IN (N'Learner', N'Inferred')");
            // Resolved, ResolvedAt and ResolvedBy move together: no "resolved by nobody".
            tb.HasCheckConstraint("CK_CircuitAttemptErrors_Resolution",
                "([Resolved] = 0 AND [ResolvedAt] IS NULL AND [ResolvedBy] IS NULL) "
              + "OR ([Resolved] = 1 AND [ResolvedAt] IS NOT NULL AND [ResolvedBy] IS NOT NULL)");
        });

        entity.HasKey(e => e.Id);

        entity.Property(e => e.Code).HasMaxLength(40);
        entity.Property(e => e.ResolvedBy).HasMaxLength(10);
        entity.Property(e => e.ResolvedAt).HasPrecision(3);
        entity.Property(e => e.CreatedAt).HasPrecision(3);

        // Each code once per attempt; also the FK's index.
        entity.HasIndex(e => new { e.CircuitAttemptId, e.Code }, "UQ_CircuitAttemptErrors_Attempt_Code")
            .IsUnique();

        // A learner's recent history: scoring, "seen before", inference.
        entity.HasIndex(e => new { e.UserId, e.CreatedAt }, "IX_CircuitAttemptErrors_UserId_CreatedAt")
            .IncludeProperties(e => new { e.Code, e.Resolved });

        // Per-code analytics and the admin's code filter; also "is this code referenced?".
        entity.HasIndex(e => new { e.Code, e.CreatedAt }, "IX_CircuitAttemptErrors_Code_CreatedAt")
            .IncludeProperties(e => new { e.UserId, e.Resolved });

        // Date-range analytics across all learners and codes.
        entity.HasIndex(e => e.CreatedAt, "IX_CircuitAttemptErrors_CreatedAt")
            .IncludeProperties(e => new { e.Code, e.UserId, e.Resolved, e.HintGiven });

        entity.HasOne(e => e.CircuitAttempt).WithMany(a => a.Errors)
            .HasForeignKey(e => e.CircuitAttemptId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_CircuitAttemptErrors_CircuitAttempts");

        // Restrict: a referenced code is deactivated, never deleted (the admin service checks
        // first; this is the backstop).
        entity.HasOne<CircuitErrorType>().WithMany()
            .HasForeignKey(e => e.Code)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_CircuitAttemptErrors_CircuitErrorTypes");
    }
}

public class CircuitErrorTypeConfiguration : IEntityTypeConfiguration<CircuitErrorType>
{
    public void Configure(EntityTypeBuilder<CircuitErrorType> entity)
    {
        entity.ToTable("CircuitErrorTypes", "Tutoring", tb =>
        {
            tb.HasCheckConstraint("CK_CircuitErrorTypes_Severity", "[Severity] IN (N'Low', N'Medium', N'High')");
            // The shape CircuitErrorCatalogue.Normalize produces, so every stored code is
            // reachable from a request.
            tb.HasCheckConstraint("CK_CircuitErrorTypes_Code",
                "LEN([Code]) > 0 AND [Code] COLLATE Latin1_General_BIN2 NOT LIKE N'%[^a-z0-9_]%' "
              + "AND LEFT([Code], 1) <> N'_' AND RIGHT([Code], 1) <> N'_'");
        });

        entity.HasKey(e => e.Code);

        entity.Property(e => e.Code).HasMaxLength(40);
        entity.Property(e => e.ModelDescription).HasMaxLength(500);
        entity.Property(e => e.LabelAr).HasMaxLength(200);
        entity.Property(e => e.LabelEn).HasMaxLength(200);
        entity.Property(e => e.Concept).HasMaxLength(100);
        entity.Property(e => e.Severity).HasMaxLength(10);
        // DF_CircuitErrorTypes_IsActive exists in the database, but is deliberately NOT
        // declared here: EF would then omit IsActive = false (the CLR default) from an
        // INSERT and the database would store true.
        entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
        entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
    }
}

public class UnknownCircuitCodeConfiguration : IEntityTypeConfiguration<UnknownCircuitCode>
{
    public void Configure(EntityTypeBuilder<UnknownCircuitCode> entity)
    {
        entity.ToTable("UnknownCircuitCodes", "Tutoring", tb =>
            tb.HasCheckConstraint("CK_UnknownCircuitCodes_SeenCount", "[SeenCount] >= 1"));

        entity.HasKey(e => e.Id);

        entity.Property(e => e.Code).HasMaxLength(40);
        entity.Property(e => e.ClientVersion).HasMaxLength(50);
        entity.Property(e => e.FirstSeenAt).HasPrecision(3);
        entity.Property(e => e.LastSeenAt).HasPrecision(3);

        // One running count per (code, client version); the upsert MERGEs into it.
        entity.HasIndex(e => new { e.Code, e.ClientVersion }, "UQ_UnknownCircuitCodes_Code_ClientVersion")
            .IsUnique();

        // The admin list (most recently seen first) and the retention purge.
        entity.HasIndex(e => e.LastSeenAt, "IX_UnknownCircuitCodes_LastSeenAt");
    }
}
