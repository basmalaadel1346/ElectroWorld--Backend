using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;

namespace ContentDA.Context;

/// <summary>Content import (migration 012).</summary>
public partial class ContentDbContext
{
    public virtual DbSet<ImportJob> ImportJobs { get; set; } = null!;

    public virtual DbSet<ImportFile> ImportFiles { get; set; } = null!;

    public virtual DbSet<ImportPage> ImportPages { get; set; } = null!;

    public virtual DbSet<ImportChapter> ImportChapters { get; set; } = null!;

    public virtual DbSet<ImportQuestion> ImportQuestions { get; set; } = null!;

    internal static void ConfigureImport(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportJob>(entity =>
        {
            entity.ToTable("ImportJobs", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_ImportJobs_Status",
                    "[Status] IN ('Fetching', 'Queued', 'Processing', 'ReadyForReview', 'Approved', 'Failed', 'Cancelled')");
                tb.HasCheckConstraint("CK_ImportJobs_SourceKind", "[SourceKind] IN ('pdf', 'zip', 'folder', 'drive')");
                tb.HasCheckConstraint("CK_ImportJobs_UpdateMode", "[UpdateMode] IS NULL OR [UpdateMode] IN ('AddDrafts', 'Overwrite')");
            });

            entity.HasIndex(e => e.DriveSourceId, "IX_ImportJobs_DriveSourceId");
            entity.Property(e => e.UpdateMode).HasMaxLength(12);
            entity.Property(e => e.QuizCreationError).HasMaxLength(400);
            entity.Property(e => e.QuizCreationFailedAt).HasPrecision(3);

            entity.HasOne<DriveSource>().WithMany()
                .HasForeignKey(e => e.DriveSourceId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ImportJobs_DriveSources");

            entity.HasIndex(e => new { e.Status, e.CreatedAt }, "IX_ImportJobs_Status_CreatedAt");

            entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e => e.SourceKind).HasMaxLength(10);
            entity.Property(e => e.OriginalName).HasMaxLength(300);
            entity.Property(e => e.LessonPages).HasDefaultValue(4);
            entity.Property(e => e.ExtractImages).HasDefaultValue(true);
            entity.Property(e => e.Error).HasMaxLength(1000);
            entity.Property(e => e.RightsAcknowledgedAt).HasPrecision(3);
            entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.ProcessingStartedAt).HasPrecision(3);
            entity.Property(e => e.CompletedAt).HasPrecision(3);
            entity.Property(e => e.ApprovedAt).HasPrecision(3);
            entity.Property(e => e.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<ImportFile>(entity =>
        {
            entity.ToTable("ImportFiles", "LearningContent");

            entity.Property(e => e.RelativePath).HasMaxLength(500);
            entity.Property(e => e.StoredPath).HasMaxLength(500);
            entity.Property(e => e.Sha256).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            entity.Property(e => e.MediaType).HasMaxLength(50);
            entity.Property(e => e.SubjectTitle).HasMaxLength(200);
            entity.Property(e => e.SourceType).HasMaxLength(10);
            entity.Property(e => e.ReferenceTitle).HasMaxLength(300);
            entity.Property(e => e.InstructorName).HasMaxLength(150);
            entity.Property(e => e.InstructorRole).HasMaxLength(10);
            entity.Property(e => e.ChapterSplitMethod).HasMaxLength(20);
            entity.Property(e => e.Status).HasMaxLength(12);
            entity.Property(e => e.Error).HasMaxLength(500);
            entity.Property(e => e.DriveFileId).HasMaxLength(128);
            entity.Property(e => e.DriveRevision).HasMaxLength(128);
            entity.Property(e => e.DriveMimeType).HasMaxLength(120);
            entity.Property(e => e.ChangeKind).HasMaxLength(10);

            entity.HasIndex(e => e.DriveFileId, "IX_ImportFiles_DriveFileId").HasFilter("[DriveFileId] IS NOT NULL");

            entity.HasOne(e => e.Job).WithMany(j => j.Files)
                .HasForeignKey(e => e.ImportJobId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_ImportFiles_ImportJobs");
        });

        modelBuilder.Entity<ImportPage>(entity =>
        {
            entity.ToTable("ImportPages", "LearningContent");

            entity.HasIndex(e => new { e.ImportFileId, e.PageNumber }, "UQ_ImportPages_File_Page").IsUnique();

            entity.Property(e => e.TextSource).HasMaxLength(10).HasDefaultValue(ImportTextSources.Text);
            entity.Property(e => e.OcrProvider).HasMaxLength(20);

            entity.HasOne<ImportFile>().WithMany(f => f.Pages)
                .HasForeignKey(e => e.ImportFileId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_ImportPages_ImportFiles");
        });

        modelBuilder.Entity<ImportChapter>(entity =>
        {
            entity.ToTable("ImportChapters", "LearningContent");

            entity.Property(e => e.Title).HasMaxLength(200);

            entity.HasOne(e => e.File).WithMany(f => f.Chapters)
                .HasForeignKey(e => e.ImportFileId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_ImportChapters_ImportFiles");
        });

        modelBuilder.Entity<ImportQuestion>(entity =>
        {
            entity.ToTable("ImportQuestions", "LearningContent");

            entity.Property(e => e.Number).HasMaxLength(10);
            entity.Property(e => e.Kind).HasMaxLength(20);
            entity.Property(e => e.Text).HasMaxLength(2000);
            entity.Property(e => e.AnswerSource).HasMaxLength(10);
            entity.Property(e => e.Status).HasMaxLength(12);
            entity.Property(e => e.Origin).HasMaxLength(12).HasDefaultValue(ImportQuestionOrigins.Printed);

            entity.HasIndex(e => e.TargetLessonId, "IX_ImportQuestions_TargetLessonId").HasFilter("[TargetLessonId] IS NOT NULL");

            entity.HasOne(e => e.File).WithMany(f => f.Questions)
                .HasForeignKey(e => e.ImportFileId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_ImportQuestions_ImportFiles");
        });

        modelBuilder.Entity<Lesson>(entity =>
            entity.HasOne<ImportFile>().WithMany()
                .HasForeignKey(e => e.SourceFileId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Lessons_ImportFiles"));

        modelBuilder.Entity<LessonContent>(entity =>
            entity.HasOne<ImportFile>().WithMany()
                .HasForeignKey(e => e.SourceFileId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_LessonContents_ImportFiles"));

        ConfigureDrive(modelBuilder);
    }
}
