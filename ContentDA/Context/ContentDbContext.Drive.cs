using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;

namespace ContentDA.Context;

/// <summary>Google Drive folders and resumable uploads (migration 017).</summary>
public partial class ContentDbContext
{
    public virtual DbSet<DriveSource> DriveSources { get; set; } = null!;

    public virtual DbSet<DriveSourceFile> DriveSourceFiles { get; set; } = null!;

    public virtual DbSet<ImportUpload> ImportUploads { get; set; } = null!;

    internal static void ConfigureDrive(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DriveSource>(entity =>
        {
            entity.ToTable("DriveSources", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_DriveSources_UpdateMode", "[UpdateMode] IN ('AddDrafts', 'Overwrite')");
                tb.HasCheckConstraint("CK_DriveSources_SyncMode", "[SyncMode] IN ('Manual', 'Automatic')");
                tb.HasCheckConstraint("CK_DriveSources_Status", "[Status] IN ('Active', 'Disconnected', 'Error')");
                tb.HasCheckConstraint("CK_DriveSources_AutomaticNeedsRights", "[SyncMode] = 'Manual' OR [StandingRightsAt] IS NOT NULL");
                tb.HasCheckConstraint("CK_DriveSources_Target", "[UniversityId] IS NOT NULL OR [TrackId] IS NOT NULL");
                tb.HasCheckConstraint("CK_DriveSources_PendingChanges", "[PendingChanges] >= 0");
            });

            entity.HasIndex(e => e.UniversityId, "IX_DriveSources_UniversityId");
            entity.HasIndex(e => new { e.Status, e.SyncMode }, "IX_DriveSources_Status_SyncMode");
            entity.HasIndex(e => e.FolderId, "UQ_DriveSources_FolderId_Active").IsUnique().HasFilter("[Status] <> N'Disconnected'");

            entity.Property(e => e.FolderId).HasMaxLength(128);
            entity.Property(e => e.FolderName).HasMaxLength(300);
            entity.Property(e => e.OwnerEmail).HasMaxLength(256);
            entity.Property(e => e.UpdateMode).HasMaxLength(12).HasDefaultValue(DriveUpdateModes.AddDrafts);
            entity.Property(e => e.SyncMode).HasMaxLength(12).HasDefaultValue(DriveSyncModes.Manual);
            entity.Property(e => e.Status).HasMaxLength(12).HasDefaultValue(DriveSourceStatuses.Active);
            entity.Property(e => e.LastError).HasMaxLength(400);
            entity.Property(e => e.StandingRightsAt).HasPrecision(3);
            entity.Property(e => e.LastCheckedAt).HasPrecision(3);
            entity.Property(e => e.LastSyncedAt).HasPrecision(3);
            entity.Property(e => e.LastNotifiedAt).HasPrecision(3);
            entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<DriveSourceFile>(entity =>
        {
            entity.ToTable("DriveSourceFiles", "LearningContent");

            entity.HasIndex(e => new { e.DriveSourceId, e.DriveFileId }, "UQ_DriveSourceFiles_Source_File").IsUnique();

            entity.Property(e => e.DriveFileId).HasMaxLength(128);
            entity.Property(e => e.RelativePath).HasMaxLength(500);
            entity.Property(e => e.MimeType).HasMaxLength(120);
            entity.Property(e => e.Revision).HasMaxLength(128);
            entity.Property(e => e.ImportedAt).HasPrecision(3);
            entity.Property(e => e.SeenAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.RemovedAt).HasPrecision(3);

            entity.HasOne(e => e.Source).WithMany(s => s.Files)
                .HasForeignKey(e => e.DriveSourceId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_DriveSourceFiles_DriveSources");
        });

        modelBuilder.Entity<ImportUpload>(entity =>
        {
            entity.ToTable("ImportUploads", "LearningContent", tb =>
            {
                tb.HasCheckConstraint("CK_ImportUploads_Status", "[Status] IN ('Open', 'Complete', 'Expired')");
                tb.HasCheckConstraint("CK_ImportUploads_Bytes", "[TotalBytes] > 0 AND [ReceivedBytes] >= 0 AND [ReceivedBytes] <= [TotalBytes]");
            });

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.HasIndex(e => new { e.CreatedByUserId, e.Status }, "IX_ImportUploads_Owner_Status");
            entity.HasIndex(e => new { e.Status, e.ExpiresAt }, "IX_ImportUploads_Status_ExpiresAt");

            entity.Property(e => e.FileName).HasMaxLength(300);
            entity.Property(e => e.Status).HasMaxLength(12).HasDefaultValue(ImportUploadStatuses.Open);
            entity.Property(e => e.StoredPath).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.UpdatedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.ExpiresAt).HasPrecision(3);
        });
    }
}
