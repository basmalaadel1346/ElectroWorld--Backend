using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;

namespace ContentDA.Context;

/// <summary>
/// The university structure (migration 011): universities, faculties, years,
/// departments, references, and the learner's academic choices — plus the columns 011
/// added to tables configured in the main file. Kept in its own file so the
/// database-first configuration above stays as it was generated.
/// </summary>
public partial class ContentDbContext
{
    public virtual DbSet<University> Universities { get; set; } = null!;

    public virtual DbSet<Faculty> Faculties { get; set; } = null!;

    public virtual DbSet<StudyYear> StudyYears { get; set; } = null!;

    public virtual DbSet<Department> Departments { get; set; } = null!;

    public virtual DbSet<Reference> References { get; set; } = null!;

    public virtual DbSet<SubjectReference> SubjectReferences { get; set; } = null!;

    public virtual DbSet<LearnerAcademicProfile> LearnerAcademicProfiles { get; set; } = null!;

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<University>(entity =>
        {
            entity.ToTable("Universities", "LearningContent", tb =>
                tb.HasCheckConstraint("CK_Universities_Status", "[Status] IN ('Active', 'Suspended', 'Archived')"));

            entity.HasIndex(e => e.Code, "UQ_Universities_Code").IsUnique();

            entity.Property(e => e.Code).HasMaxLength(40);
            entity.Property(e => e.Name).HasMaxLength(200);
            entity.Property(e => e.NameEn).HasMaxLength(200);
            entity.Property(e => e.Status).HasMaxLength(12).HasDefaultValue(UniversityStatuses.Active);
            entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<Faculty>(entity =>
        {
            entity.ToTable("Faculties", "LearningContent", tb =>
                tb.HasCheckConstraint("CK_Faculties_Status", "[Status] IN ('Active', 'Archived')"));

            entity.HasIndex(e => new { e.UniversityId, e.Name }, "UQ_Faculties_UniversityId_Name").IsUnique();

            entity.Property(e => e.Name).HasMaxLength(200);
            entity.Property(e => e.NameEn).HasMaxLength(200);
            entity.Property(e => e.Status).HasMaxLength(12).HasDefaultValue(StructureStatuses.Active);
            entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

            entity.HasOne(e => e.University).WithMany(u => u.Faculties)
                .HasForeignKey(e => e.UniversityId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Faculties_Universities");
        });

        modelBuilder.Entity<StudyYear>(entity =>
        {
            entity.ToTable("StudyYears", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_StudyYears_Kind",
                    "[Kind] IN ('Preparatory', 'First', 'Second', 'Third', 'Fourth', 'Fifth', 'Sixth', 'Seventh')");
                tb.HasCheckConstraint("CK_StudyYears_Status", "[Status] IN ('Active', 'Archived')");
            });

            entity.HasIndex(e => new { e.FacultyId, e.Kind }, "UQ_StudyYears_FacultyId_Kind").IsUnique();

            entity.Property(e => e.Kind).HasMaxLength(12);
            entity.Property(e => e.Name).HasMaxLength(100);
            entity.Property(e => e.Status).HasMaxLength(12).HasDefaultValue(StructureStatuses.Active);
            entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

            entity.HasOne(e => e.Faculty).WithMany(f => f.Years)
                .HasForeignKey(e => e.FacultyId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_StudyYears_Faculties");
        });

        modelBuilder.Entity<Department>(entity =>
        {
            entity.ToTable("Departments", "LearningContent", tb =>
                tb.HasCheckConstraint("CK_Departments_Status", "[Status] IN ('Active', 'Archived')"));

            entity.HasIndex(e => new { e.StudyYearId, e.Name }, "UQ_Departments_StudyYearId_Name").IsUnique();

            entity.Property(e => e.Name).HasMaxLength(200);
            entity.Property(e => e.NameEn).HasMaxLength(200);
            entity.Property(e => e.Status).HasMaxLength(12).HasDefaultValue(StructureStatuses.Active);
            entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

            entity.HasOne(e => e.StudyYear).WithMany(y => y.Departments)
                .HasForeignKey(e => e.StudyYearId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Departments_StudyYears");
        });

        modelBuilder.Entity<Reference>(entity =>
        {
            entity.ToTable("References", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_References_SourceType", "[SourceType] IN ('book', 'slides', 'section')");
                tb.HasCheckConstraint("CK_References_InstructorRole",
                    "[InstructorRole] IS NULL OR [InstructorRole] IN ('Doctor', 'TA')");
                tb.HasCheckConstraint("CK_References_AcademicYear",
                    "[AcademicYear] IS NULL OR [AcademicYear] BETWEEN 2000 AND 2100");
                tb.HasCheckConstraint("CK_References_Status", "[Status] IN ('Draft', 'Published', 'Archived')");
            });

            entity.Property(e => e.SourceType).HasMaxLength(10);
            entity.Property(e => e.Title).HasMaxLength(300);
            entity.Property(e => e.InstructorName).HasMaxLength(150);
            entity.Property(e => e.InstructorRole).HasMaxLength(10);
            entity.Property(e => e.Status).HasMaxLength(12).HasDefaultValue(ContentStatuses.Draft);
            entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.RowVersion).IsRowVersion();

            entity.HasOne<University>().WithMany()
                .HasForeignKey(e => e.OwnerUniversityId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_References_Universities");
        });

        modelBuilder.Entity<SubjectReference>(entity =>
        {
            entity.ToTable("SubjectReferences", "LearningContent");

            entity.HasKey(e => new { e.TrackId, e.ReferenceId });

            entity.HasIndex(e => e.ReferenceId, "IX_SubjectReferences_ReferenceId");

            entity.Property(e => e.LinkedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

            entity.HasOne(e => e.Track).WithMany(t => t.References)
                .HasForeignKey(e => e.TrackId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_SubjectReferences_Tracks");

            entity.HasOne(e => e.Reference).WithMany(r => r.Subjects)
                .HasForeignKey(e => e.ReferenceId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_SubjectReferences_References");
        });

        modelBuilder.Entity<LearnerAcademicProfile>(entity =>
        {
            entity.ToTable("LearnerAcademicProfiles", "LearningContent");

            entity.HasKey(e => e.UserId);

            entity.Property(e => e.UserId).ValueGeneratedNever();
            entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.RowVersion).IsRowVersion();

            entity.HasOne(e => e.University).WithMany().HasForeignKey(e => e.UniversityId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_LearnerAcademicProfiles_Universities");
            entity.HasOne(e => e.Faculty).WithMany().HasForeignKey(e => e.FacultyId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_LearnerAcademicProfiles_Faculties");
            entity.HasOne(e => e.StudyYear).WithMany().HasForeignKey(e => e.StudyYearId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_LearnerAcademicProfiles_StudyYears");
            entity.HasOne(e => e.Department).WithMany().HasForeignKey(e => e.DepartmentId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_LearnerAcademicProfiles_Departments");
        });

        // ---- columns 011 added to tables configured in the main file ----

        modelBuilder.Entity<Track>(entity =>
        {
            entity.ToTable("Tracks", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_Tracks_Status", "[Status] IN ('Draft', 'Published', 'Archived')");
                tb.HasCheckConstraint("CK_Tracks_Placement",
                    "([UniversityId] IS NULL AND [StudyYearId] IS NULL AND [DepartmentId] IS NULL) "
                  + "OR ([UniversityId] IS NOT NULL AND [StudyYearId] IS NOT NULL)");
            });

            entity.Property(e => e.Status).HasMaxLength(12).HasDefaultValue(ContentStatuses.Published);

            entity.HasIndex(e => new { e.StudyYearId, e.DepartmentId, e.Title }, "UQ_Tracks_Subject")
                .IsUnique()
                .HasFilter("([StudyYearId] IS NOT NULL)");

            entity.HasOne(e => e.University).WithMany().HasForeignKey(e => e.UniversityId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Tracks_Universities");
            entity.HasOne(e => e.StudyYear).WithMany().HasForeignKey(e => e.StudyYearId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Tracks_StudyYears");
            entity.HasOne(e => e.Department).WithMany().HasForeignKey(e => e.DepartmentId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Tracks_Departments");
        });

        modelBuilder.Entity<Lesson>(entity =>
        {
            entity.ToTable("Lessons", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_Lessons_Status", "[Status] IN ('Draft', 'Published', 'Hidden')");
                tb.HasCheckConstraint("CK_Lessons_StatusMatchesIsPublished",
                    "([Status] = 'Published' AND [IsPublished] = 1) OR ([Status] <> 'Published' AND [IsPublished] = 0)");
                tb.HasCheckConstraint("CK_Lessons_ChapterSource",
                    "[ChapterSource] IS NULL OR [ChapterSource] IN ('book', 'section', 'lecture', 'slides')");
            });

            entity.Property(e => e.Status).HasMaxLength(10).HasDefaultValue(LessonStates.Draft);
            entity.Property(e => e.PublishedAt).HasPrecision(3);

            entity.HasIndex(e => new { e.LevelId, e.ReferenceId, e.SortOrder }, "IX_Lessons_LevelId_ReferenceId_SortOrder");

            entity.HasOne(e => e.Reference).WithMany(r => r.Lessons)
                .HasForeignKey(e => e.ReferenceId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Lessons_References");
        });

        modelBuilder.Entity<Level>(entity =>
        {
            entity.Property(e => e.IsArchived).HasDefaultValue(false);
            entity.Property(e => e.ArchivedAt).HasPrecision(3);
        });

        modelBuilder.Entity<ChapterCompletion>(entity =>
        {
            entity.ToTable("ChapterCompletions", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_ChapterCompletions_CompletedVia",
                    "[CompletedVia] IN ('book', 'section', 'lecture', 'slides', 'reference', 'quiz', 'placement', 'self')");
                tb.HasCheckConstraint("CK_ChapterCompletions_ReferenceMatchesVia",
                    "([CompletedVia] = 'reference' AND [ReferenceId] IS NOT NULL) "
                  + "OR ([CompletedVia] <> 'reference' AND [ReferenceId] IS NULL)");
            });

            entity.HasOne<Reference>().WithMany()
                .HasForeignKey(e => e.ReferenceId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ChapterCompletions_References");
        });

        modelBuilder.Entity<LearnerEnrollment>(entity =>
        {
            entity.HasOne(e => e.Reference).WithMany()
                .HasForeignKey(e => e.ReferenceId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_LearnerEnrollments_References");
        });

        ConfigureImport(modelBuilder);
    }
}
