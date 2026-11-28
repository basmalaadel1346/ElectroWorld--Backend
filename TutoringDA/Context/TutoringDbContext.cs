using Microsoft.EntityFrameworkCore;
using TutoringDA.Entities;

namespace TutoringDA.Context;

public class TutoringDbContext : DbContext
{
    public TutoringDbContext(DbContextOptions<TutoringDbContext> options) : base(options)
    {
    }

    public virtual DbSet<TutorConversation> TutorConversations { get; set; } = null!;

    public virtual DbSet<TutorConversationTurn> TutorConversationTurns { get; set; } = null!;

    public virtual DbSet<AiUsageCounter> AiUsageCounters { get; set; } = null!;

    public virtual DbSet<AiSpend> AiSpend { get; set; } = null!;

    public virtual DbSet<AiSpendMonthly> AiSpendMonthly { get; set; } = null!;

    public virtual DbSet<CircuitAttempt> CircuitAttempts { get; set; } = null!;

    public virtual DbSet<CircuitAttemptError> CircuitAttemptErrors { get; set; } = null!;

    public virtual DbSet<CircuitErrorType> CircuitErrorTypes { get; set; } = null!;

    public virtual DbSet<UnknownCircuitCode> UnknownCircuitCodes { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TutoringDbContext).Assembly);
}
