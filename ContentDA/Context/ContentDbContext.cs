using System;
using System.Collections.Generic;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;

namespace ContentDA.Context;

public partial class ContentDbContext : DbContext
{
    public ContentDbContext()
    {
    }

    public ContentDbContext(DbContextOptions<ContentDbContext> options)
        : base(options)
    {
    }

    public virtual DbSet<ContentType> ContentTypes { get; set; }

    public virtual DbSet<Lesson> Lessons { get; set; }

    public virtual DbSet<LessonContent> LessonContents { get; set; }

    public virtual DbSet<Level> Levels { get; set; }

    public virtual DbSet<LearningProgress> LearningProgresses { get; set; }

    public virtual DbSet<Track> Tracks { get; set; }

    public virtual DbSet<LearnerEnrollment> LearnerEnrollments { get; set; }

    public virtual DbSet<ChapterCompletion> ChapterCompletions { get; set; }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // الكونكشن سترينج الحقيقي بييجي من appsettings.json عن طريق الـ DI (شوف ContentModule).
        // السطر ده بيفضل بس Fallback لو حد شغّل الـ DbContext مباشرة من غير DI.
        if (!optionsBuilder.IsConfigured)
        {
            optionsBuilder.UseSqlServer("Server=.;Database=VoltDB;Trusted_Connection=True;TrustServerCertificate=True");
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ContentType>(entity =>
        {
            entity.ToTable("ContentTypes", "LearningContent");

            entity.HasIndex(e => e.Name, "UQ_ContentTypes_Name").IsUnique();

            entity.Property(e => e.Name).HasMaxLength(50);
        });

        modelBuilder.Entity<Lesson>(entity =>
        {
            entity.ToTable("Lessons", "LearningContent");

            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(getutcdate())");
            entity.Property(e => e.Description).HasMaxLength(1000);
            entity.Property(e => e.Title).HasMaxLength(200);
            entity.Property(e => e.LessonType).HasMaxLength(30).HasDefaultValue("lesson");
            entity.Property(e => e.ChapterSource).HasMaxLength(20);

            // الترتيب داخل المصدر هو الترتيب اللي البوابة بتفتح بيه الدروس على مسارات
            // الشابتر، فالفهرس على نفس الشكل.
            entity.HasIndex(e => new { e.LevelId, e.ChapterSource, e.SortOrder }, "IX_Lessons_LevelId_ChapterSource_SortOrder");

            entity.HasOne(d => d.Level).WithMany(p => p.Lessons)
                .HasForeignKey(d => d.LevelId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Lessons_Levels");
        });

        modelBuilder.Entity<LessonContent>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PK_ContentItems");

            entity.ToTable("LessonContents", "LearningContent");

            entity.Property(e => e.MediaUrl).HasMaxLength(500);

            // "Which lesson shows this file?" — asked on every protected image request
            // (ProtectedMediaController), so it must be one seek. Migration 018.
            entity.HasIndex(e => e.MediaUrl, "IX_LessonContents_MediaUrl")
                .IncludeProperties(e => e.LessonId)
                .HasFilter("[MediaUrl] IS NOT NULL");

            entity.HasOne(d => d.ContentType).WithMany(p => p.LessonContents)
                .HasForeignKey(d => d.ContentTypeId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_LessonContents_ContentTypes");

            entity.HasOne(d => d.Lesson).WithMany(p => p.LessonContents)
                .HasForeignKey(d => d.LessonId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_LessonContents_Lessons");
        });

        modelBuilder.Entity<Level>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PK__Levels__3214EC07D9877EB1");

            entity.ToTable("Levels", "LearningContent");

            entity.Property(e => e.Description).HasMaxLength(1000);
            entity.Property(e => e.Title).HasMaxLength(200);

            entity.HasIndex(e => e.TrackId, "IX_Levels_TrackId");

            // Restrict: a track with levels cannot be deleted. Deleting a curriculum
            // out from under the learners enrolled in it is never the right default.
            entity.HasOne(d => d.Track).WithMany(p => p.Levels)
                .HasForeignKey(d => d.TrackId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Levels_Tracks");
        });

        modelBuilder.Entity<Track>(entity =>
        {
            entity.ToTable("Tracks", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_Tracks_LearnerType",
                    "[LearnerType] IN ('Child', 'UniversityStudent')");
            });

            entity.HasIndex(e => e.Code, "UQ_Tracks_Code").IsUnique();
            entity.HasIndex(e => new { e.LearnerType, e.SortOrder }, "IX_Tracks_LearnerType_SortOrder");

            entity.Property(e => e.Code).HasMaxLength(40);
            entity.Property(e => e.LearnerType).HasMaxLength(20);
            entity.Property(e => e.Title).HasMaxLength(200);
            entity.Property(e => e.Description).HasMaxLength(1000);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.UsesChapters).HasDefaultValue(false);
            entity.Property(e => e.AllowsSelfDeclaredSkip).HasDefaultValue(false);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(sysutcdatetime())");
        });

        modelBuilder.Entity<LearnerEnrollment>(entity =>
        {
            entity.ToTable("LearnerEnrollments", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_LearnerEnrollments_LearnerType",
                    "[LearnerType] IN ('Child', 'UniversityStudent')");
            });

            entity.HasIndex(e => new { e.UserId, e.TrackId }, "UQ_LearnerEnrollments_UserId_TrackId")
                .IsUnique();

            // Exactly one track a learner is currently "in", however many they are
            // enrolled in. Filtered, so past enrolments never block a new current one.
            entity.HasIndex(e => e.UserId, "UQ_LearnerEnrollments_OneCurrentPerUser")
                .IsUnique()
                .HasFilter("([IsCurrent]=(1))");

            entity.Property(e => e.LearnerType).HasMaxLength(20);
            entity.Property(e => e.IsCurrent).HasDefaultValue(true);
            entity.Property(e => e.EnrolledAt).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.RowVersion).IsRowVersion();

            entity.HasOne(d => d.Track).WithMany(p => p.Enrollments)
                .HasForeignKey(d => d.TrackId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_LearnerEnrollments_Tracks");
        });

        modelBuilder.Entity<ChapterCompletion>(entity =>
        {
            entity.ToTable("ChapterCompletions", "LearningContent", tb =>
            {
                // Widened by 011 ('slides', 'reference'); see ContentDbContext.University.cs.
                tb.HasCheckConstraint("CK_ChapterCompletions_CompletedVia",
                    "[CompletedVia] IN ('book', 'section', 'lecture', 'slides', 'reference', 'quiz', 'placement', 'self')");

                // "self" لازم يكون IsSelfDeclared = 1، وأي طريقة تانية لازم تكون 0. من غير
                // الشرط ده ممكن صف يقول "اجتاز الاختبار" و"قال بنفسه" في نفس الوقت، وتقرير
                // التقدم غير الموثّق يبقى كذب.
                tb.HasCheckConstraint("CK_ChapterCompletions_SelfDeclaredMatchesSource",
                    "([CompletedVia] = 'self' AND [IsSelfDeclared] = 1) OR ([CompletedVia] <> 'self' AND [IsSelfDeclared] = 0)");
            });

            // شابتر واحد، إكمال واحد - مهما كان المصدر اللي خلّصه. ده بالظبط اللي بيخلّي
            // المصدرين التانيين قابلين للتخطي بعد ما المتعلم يخلّص أي واحد منهم.
            entity.HasIndex(e => new { e.UserId, e.LevelId }, "UQ_ChapterCompletions_UserId_LevelId")
                .IsUnique();

            entity.Property(e => e.CompletedVia).HasMaxLength(20);
            entity.Property(e => e.IsSelfDeclared).HasDefaultValue(false);
            entity.Property(e => e.CompletedAt).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.RowVersion).IsRowVersion();

            entity.HasOne(d => d.Level).WithMany(p => p.ChapterCompletions)
                .HasForeignKey(d => d.LevelId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ChapterCompletions_Levels");
        });

        modelBuilder.Entity<LearningProgress>(entity =>
        {
            entity.ToTable("LearningProgress", "LearningContent");

            entity.HasIndex(e => new { e.UserId, e.LessonId }, "UQ_LearningProgress_UserId_LessonId").IsUnique();

            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("(getutcdate())");

            entity.HasOne(d => d.Lesson).WithMany(p => p.LearningProgresses)
                .HasForeignKey(d => d.LessonId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_LearningProgress_Lesson");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
