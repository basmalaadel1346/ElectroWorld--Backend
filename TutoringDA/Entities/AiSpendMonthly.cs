namespace TutoringDA.Entities;

/// <summary>
/// AI spend rolled up per (month, provider, feature, model) — the long-term history of
/// <see cref="AiSpend"/>. Daily rows older than <c>Tutoring:AiSpendDailyRetentionMonths</c>
/// are summed into here and deleted, so the daily table stays small without losing
/// "what did AI cost us in March last year". See migration 016.
/// </summary>
public class AiSpendMonthly
{
    public long Id { get; set; }

    /// <summary>The first day of the month.</summary>
    public DateOnly SpendMonth { get; set; }

    public string Provider { get; set; } = null!;

    public string Feature { get; set; } = null!;

    public string Model { get; set; } = null!;

    public long Calls { get; set; }

    public long Refusals { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long CacheReadTokens { get; set; }

    public long CacheWriteTokens { get; set; }

    public DateTime UpdatedAt { get; set; }
}
