using AssessmentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AssessmentDA.Configurations;

public class QuizConfiguration : IEntityTypeConfiguration<Quiz>
{
    public void Configure(EntityTypeBuilder<Quiz> entity)
    {
        entity.ToTable("Quizzes", "Assessment", tb =>
        {
            tb.HasCheckConstraint("CK_Quizzes_QuizType",
                "[QuizType] IN ('LevelAssessment', 'LessonQuiz', 'LessonReview', 'Standalone', 'Placement', 'LevelSkip')");
            tb.HasCheckConstraint("CK_Quizzes_TypeMatchesReference",
                "(([QuizType] IN ('LevelAssessment','LevelSkip') AND [LevelId] IS NOT NULL AND [LessonId] IS NULL) " +
                "OR ([QuizType] IN ('LessonQuiz','LessonReview') AND [LessonId] IS NOT NULL AND [LevelId] IS NULL) " +
                "OR ([QuizType] IN ('Standalone','Placement') AND [LevelId] IS NULL AND [LessonId] IS NULL))");
        });

        entity.HasIndex(e => e.IsActive, "IX_Quizzes_IsActive");
        entity.HasIndex(e => e.LessonId, "IX_Quizzes_LessonId");
        entity.HasIndex(e => e.LevelId, "IX_Quizzes_LevelId");
        entity.HasIndex(e => e.QuizType, "IX_Quizzes_QuizType");

        // At most one active placement quiz, and one active quiz per lesson —
        // otherwise which quiz a child gets would be a guess. Created by
        // db/migrations/007 (gated on existing duplicates).
        entity.HasIndex(e => e.QuizType, "UQ_Quizzes_OneActivePlacement")
            .IsUnique()
            .HasFilter("([QuizType]=N'Placement' AND [IsActive]=(1))");
        entity.HasIndex(e => e.LessonId, "UQ_Quizzes_OneActiveLessonQuizPerLesson")
            .IsUnique()
            .HasFilter("([QuizType]=N'LessonQuiz' AND [IsActive]=(1))");
        entity.HasIndex(e => e.LevelId, "UQ_Quizzes_OneActiveLevelSkipPerLevel")
            .IsUnique()
            .HasFilter("([QuizType]=N'LevelSkip' AND [IsActive]=(1))");

        // An imported quiz's idempotency key: at most one quiz per import and lesson,
        // so a retried import step can find what an earlier run already created.
        // Created by db/migrations/014.
        entity.HasIndex(e => e.ImportKey, "UQ_Quizzes_ImportKey")
            .IsUnique()
            .HasFilter("([ImportKey] IS NOT NULL)");

        entity.Property(e => e.Title).HasMaxLength(300);
        entity.Property(e => e.ImportKey).HasMaxLength(100);
        entity.Property(e => e.QuizType)
            .HasMaxLength(30)
            .HasDefaultValue("Standalone");
        // A new quiz is a DRAFT: authoring and publishing are separate steps, so an
        // admin can prepare the next placement test or lesson quiz while the
        // current one is still running (db/migrations/003).
        entity.Property(e => e.IsActive).HasDefaultValue(false);
        entity.Property(e => e.CreatedAt)
            .HasPrecision(3)
            .HasDefaultValueSql("(sysutcdatetime())");
        entity.Property(e => e.UpdatedAt).HasPrecision(3);

        // LevelId / LessonId: intentionally no relationship configured.
        // Both are loosely-coupled references into the Content module —
        // no physical FK exists in the database by design; integrity is
        // enforced at the application layer.
    }
}