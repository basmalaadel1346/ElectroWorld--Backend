using AssessmentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AssessmentDA.Configurations;

public class UserPlacementStageConfiguration : IEntityTypeConfiguration<UserPlacementStage>
{
    public void Configure(EntityTypeBuilder<UserPlacementStage> entity)
    {
        entity.ToTable("UserPlacementStages", "Assessment", tb =>
        {
            tb.HasCheckConstraint("CK_UserPlacementStages_StageNumber", "[StageNumber] > 0");
            tb.HasCheckConstraint("CK_UserPlacementStages_QuestionsAsked", "[QuestionsAsked] > 0");
            tb.HasCheckConstraint("CK_UserPlacementStages_LevelRank", "[LevelRank] >= 0");
            tb.HasCheckConstraint("CK_UserPlacementStages_ScorePercentage",
                "[ScorePercentage] IS NULL OR [ScorePercentage] BETWEEN 0 AND 100");

            // Mastered IS NULL is what marks the stage still awaiting an answer, so a
            // graded stage must carry its whole result and an ungraded one none of it.
            tb.HasCheckConstraint("CK_UserPlacementStages_GradedIsComplete",
                "([Mastered] IS NULL AND [CorrectAnswers] IS NULL AND [EarnedPoints] IS NULL "
              + "AND [ScorePercentage] IS NULL AND [GradedAt] IS NULL) "
              + "OR ([Mastered] IS NOT NULL AND [CorrectAnswers] IS NOT NULL AND [EarnedPoints] IS NOT NULL "
              + "AND [ScorePercentage] IS NOT NULL AND [GradedAt] IS NOT NULL)");
        });

        entity.HasKey(e => e.Id);

        // One stage per number, and one stage per level: the bisection never asks
        // about a level twice, and a repeated "answer this stage" cannot insert a
        // second copy.
        entity.HasIndex(e => new { e.QuizAttemptId, e.StageNumber },
                "UQ_UserPlacementStages_AttemptId_StageNumber")
            .IsUnique();
        entity.HasIndex(e => new { e.QuizAttemptId, e.LevelId },
                "UQ_UserPlacementStages_AttemptId_LevelId")
            .IsUnique();

        entity.Property(e => e.ScorePercentage).HasColumnType("decimal(5, 2)");
        entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
        entity.Property(e => e.GradedAt).HasPrecision(3);

        // Cascade: the stages of a deleted attempt have nothing left to describe.
        entity.HasOne(d => d.QuizAttempt).WithMany()
            .HasForeignKey(d => d.QuizAttemptId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_UserPlacementStages_QuizAttempts");

        // LevelId: loose reference to LearningContent.Levels. No physical FK by design.
    }
}
