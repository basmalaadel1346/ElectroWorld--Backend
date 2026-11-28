using AssessmentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AssessmentDA.Configurations;

public class UserPlacementConfiguration : IEntityTypeConfiguration<UserPlacement>
{
    public void Configure(EntityTypeBuilder<UserPlacement> entity)
    {
        entity.ToTable("UserPlacements", "Assessment", tb =>
        {
            tb.HasCheckConstraint("CK_UserPlacements_ScorePercentage", "[ScorePercentage] BETWEEN 0 AND 100");
            tb.HasCheckConstraint("CK_UserPlacements_PassPercentage", "[PassPercentage] BETWEEN 1 AND 100");
        });

        // One placement per learner PER TRACK — a university student takes Circuits 1
        // and Logic 1 independently and is placed separately in each, so the old
        // one-per-learner rule would have made the second course unplaceable. A
        // second concurrent submit for the same track still loses here.
        entity.HasIndex(e => new { e.UserId, e.TrackId }, "UQ_UserPlacements_UserId_TrackId").IsUnique();
        entity.HasIndex(e => e.QuizAttemptId, "UQ_UserPlacements_QuizAttemptId").IsUnique();

        entity.Property(e => e.ScorePercentage).HasColumnType("decimal(5, 2)");
        entity.Property(e => e.PlacedAt)
            .HasPrecision(3)
            .HasDefaultValueSql("(sysutcdatetime())");

        // DB: no ON DELETE clause (NO ACTION) — the attempt that justifies a
        // placement cannot be deleted out from under it.
        entity.HasOne(d => d.QuizAttempt).WithOne()
            .HasForeignKey<UserPlacement>(d => d.QuizAttemptId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_UserPlacements_QuizAttempts");

        // UserId / PlacedLevelId / TrackId: loosely coupled references to the Users and
        // Content modules. No physical FK by design.
    }
}
