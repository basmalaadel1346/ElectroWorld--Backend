using Microsoft.EntityFrameworkCore;
using UsersDA.Entities;

namespace UsersDA.Context;


public partial class UsersDbContext
{
    public virtual DbSet<UniversityAdminAssignment> UniversityAdminAssignments { get; set; } = null!;

    public virtual DbSet<AccountTypeChange> AccountTypeChanges { get; set; } = null!;

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users", "Users", tb =>
            {
                tb.HasCheckConstraint("CK_Users_AccountType",
                    "[AccountType] IS NULL OR [AccountType] IN ('Child', 'UniversityStudent')");
                tb.HasCheckConstraint("CK_Users_Role", "[Role] IN ('Parent', 'Child', 'Admin', 'UniversityAdmin')");
            });

            entity.Property(e => e.AccountType).HasMaxLength(20);
            entity.Property(e => e.AccountTypeChosenAt).HasPrecision(3);

            // 013: the Platform admin's user list, newest first.
            entity.HasIndex(e => e.CreatedAt, "IX_Users_CreatedAt").IsDescending();
        });

        modelBuilder.Entity<AccountTypeChange>(entity =>
        {
            entity.ToTable("AccountTypeChanges", "Users", tb =>
            {
                tb.HasCheckConstraint("CK_AccountTypeChanges_PreviousType",
                    "[PreviousType] IS NULL OR [PreviousType] IN ('Child', 'UniversityStudent')");
                tb.HasCheckConstraint("CK_AccountTypeChanges_NewType", "[NewType] IN ('Child', 'UniversityStudent')");
                tb.HasCheckConstraint("CK_AccountTypeChanges_Source", "[Source] IN ('SelfChoice', 'AdminOverride')");
                tb.HasCheckConstraint("CK_AccountTypeChanges_Reason",
                    "[Source] <> 'AdminOverride' OR ([Reason] IS NOT NULL AND LEN([Reason]) > 0)");
                tb.HasCheckConstraint("CK_AccountTypeChanges_SelfChoice",
                    "[Source] <> 'SelfChoice' OR ([PreviousType] IS NULL AND [ChangedByUserId] = [UserId])");
            });

            entity.HasKey(e => e.Id).HasName("PK_AccountTypeChanges");

            entity.HasIndex(e => new { e.UserId, e.ChangedAt }, "IX_AccountTypeChanges_UserId_ChangedAt")
                .IsDescending(false, true);

            entity.Property(e => e.PreviousType).HasMaxLength(20);
            entity.Property(e => e.NewType).HasMaxLength(20);
            entity.Property(e => e.Source).HasMaxLength(20);
            entity.Property(e => e.Reason).HasMaxLength(500);
            entity.Property(e => e.ChangedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

            // No navigation either way: the history is read by user id, never loaded with the user.
            entity.HasOne<User>().WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_AccountTypeChanges_Users");
        });

        modelBuilder.Entity<UniversityAdminAssignment>(entity =>
        {
            entity.ToTable("UniversityAdminAssignments", "Users");

            entity.HasKey(e => new { e.UserId, e.UniversityId });

            entity.HasIndex(e => e.UniversityId, "IX_UniversityAdminAssignments_UniversityId");

            entity.Property(e => e.AssignedAt).HasPrecision(3).HasDefaultValueSql("(sysutcdatetime())");

            entity.HasOne(e => e.User).WithMany(u => u.UniversityAdminAssignments)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_UniversityAdminAssignments_Users");
        });
    }
}
