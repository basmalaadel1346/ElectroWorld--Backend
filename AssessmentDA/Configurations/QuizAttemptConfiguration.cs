using AssessmentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AssessmentDA.Configurations;

public class QuizAttemptConfiguration : IEntityTypeConfiguration<QuizAttempt>
{
    public void Configure(EntityTypeBuilder<QuizAttempt> entity)
    {
        entity.ToTable("QuizAttempts", "Assessment", tb =>
        {
            tb.HasCheckConstraint("CK_QuizAttempts_CorrectVsAnswered",
                "[CorrectAnswersCount] >= 0 AND [CorrectAnswersCount] <= [QuestionsAnsweredCount]");
            tb.HasCheckConstraint("CK_QuizAttempts_ScorePercentage",
                "[ScorePercentage] BETWEEN 0 AND 100");
            tb.HasCheckConstraint("CK_QuizAttempts_Status",
                "[Status] IN ('InProgress', 'Completed', 'Abandoned')");
            tb.HasCheckConstraint("CK_QuizAttempts_CompletedAfterStarted",
                "[CompletedAt] IS NULL OR [CompletedAt] >= [StartedAt]");
            tb.HasCheckConstraint("CK_QuizAttempts_TotalQuestionsPositive",
                "[TotalQuestionsAtAttempt] > 0");
            tb.HasCheckConstraint("CK_QuizAttempts_AnsweredVsTotal",
                "[QuestionsAnsweredCount] <= [TotalQuestionsAtAttempt]");
            tb.HasCheckConstraint("CK_QuizAttempts_CompletedRequiresAllAnswered",
                "[Status] <> 'Completed' OR ([QuestionsAnsweredCount] = [TotalQuestionsAtAttempt] AND [CompletedAt] IS NOT NULL)");
            tb.HasCheckConstraint("CK_QuizAttempts_NotSelfReferencing",
               "[PreviousAttemptId] IS NULL OR [PreviousAttemptId] <> [Id]");
            tb.HasCheckConstraint("CK_QuizAttempts_XpMultiplier",
                "[XpMultiplier] >= 1");
        });

        entity.HasIndex(e => e.QuizId, "IX_QuizAttempts_QuizId");
        entity.HasIndex(e => new { e.UserId, e.QuizId, e.StartedAt }, "IX_QuizAttempts_UserId_QuizId_StartedAt");

        // Serves the abandoned-attempt sweep (Status = 'InProgress' AND
        // StartedAt <= cutoff). Filtered, so it only ever holds live attempts and
        // stays tiny. Created by db/migrations/006.
        entity.HasIndex(e => e.StartedAt, "IX_QuizAttempts_InProgress_StartedAt")
            .HasFilter("([Status]=N'InProgress')");

        entity.Property(e => e.ScorePercentage).HasColumnType("decimal(5, 2)");
        entity.Property(e => e.Status)
            .HasMaxLength(20)
            .HasDefaultValue("InProgress");
        entity.Property(e => e.StartedAt)
            .HasPrecision(3)
            .HasDefaultValueSql("(sysutcdatetime())");
        entity.Property(e => e.CompletedAt).HasPrecision(3);

        // Computed, persisted columns — SQL Server owns these values.
        entity.Property(e => e.WrongAnswersCount)
            .HasComputedColumnSql("([QuestionsAnsweredCount]-[CorrectAnswersCount])", stored: true);
        entity.Property(e => e.DurationSeconds)
            .HasComputedColumnSql("(datediff(second,[StartedAt],[CompletedAt]))", stored: true);

        // DB: no ON DELETE clause (NO ACTION) — a Quiz with attempts
        // attached cannot be deleted. Protects historical attempt data.
        entity.HasOne(d => d.Quiz).WithMany(p => p.QuizAttempts)
            .HasForeignKey(d => d.QuizId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_QuizAttempts_Quizzes");

        // UserId: loosely coupled reference to the Identity module (JWT
        // claim). No physical FK by design.
        // Configurations/QuizAttemptConfiguration.cs — additions inside Configure(...)

        // FILTERED: a plain UNIQUE key would allow only ONE row with a NULL
        // PreviousAttemptId — that is, one first attempt in the whole database.
        // The rule is only "an attempt may be retried once". See db/migrations/010.
        entity.HasIndex(e => e.PreviousAttemptId, "UQ_QuizAttempts_PreviousAttemptId")
            .IsUnique()
            .HasFilter("([PreviousAttemptId] IS NOT NULL)");

        // One LIVE attempt per learner per quiz. This is what makes a
        // double-tapped "Start" harmless: the second insert loses here and the
        // service serves the first attempt instead of orphaning one InProgress.
        // Filtered on InProgress, so finished and abandoned attempts never
        // collide with a new one.
        entity.HasIndex(e => new { e.UserId, e.QuizId }, "UQ_QuizAttempts_OneInProgressPerUserQuiz")
            .IsUnique()
            .HasFilter("([Status]=N'InProgress')");

        entity.HasOne(d => d.PreviousAttempt)
            .WithOne(d => d.NextAttempt)
            .HasForeignKey<QuizAttempt>(d => d.PreviousAttemptId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_QuizAttempts_PreviousAttempt");

        
    }
}