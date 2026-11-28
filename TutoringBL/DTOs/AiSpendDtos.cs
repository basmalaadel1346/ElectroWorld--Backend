namespace TutoringBL.DTOs;

/// <summary>
/// GET /api/tutoring/admin/ai-spend — what the AI cost over a date range.
///
/// Tokens are exact (they come from the provider's own usage report on every direct
/// call). The dollar figures are an ESTIMATE from <c>Tutoring:AiPrices</c>, which an
/// operator must keep in step with the provider's price list; a model with no price
/// configured shows its tokens and no cost rather than a guessed one.
/// </summary>
public class AiSpendReportDto
{
    public DateOnly From { get; set; }

    public DateOnly To { get; set; }

    /// <summary>Always "USD".</summary>
    public string Currency { get; set; } = "USD";

    /// <summary>One row per (day, provider, feature, model), newest day first.</summary>
    public List<AiSpendRowDto> Rows { get; set; } = new();

    /// <summary>The same rows summed per feature, most expensive first.</summary>
    public List<AiSpendSummaryDto> ByFeature { get; set; } = new();

    /// <summary>Summed per provider — the traffic split between the two paths.</summary>
    public List<AiSpendSummaryDto> ByProvider { get; set; } = new();

    /// <summary>The whole range. Null cost when no row in it had a configured price.</summary>
    public AiSpendSummaryDto Total { get; set; } = new();
}

public class AiSpendRowDto
{
    public DateOnly Date { get; set; }

    /// <summary>FastApi | Direct.</summary>
    public string Provider { get; set; } = null!;

    public string Feature { get; set; } = null!;

    public string Model { get; set; } = null!;

    public long Calls { get; set; }

    public long Refusals { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long CacheReadTokens { get; set; }

    public long CacheWriteTokens { get; set; }

    /// <summary>
    /// Estimated USD. Absent when the model has no configured price. The free paths
    /// (FastApi, the Gemini models) are priced at exactly 0, and learners' own keys
    /// (UserKey) are always 0 — the learner pays their provider.
    /// </summary>
    public decimal? EstimatedCostUsd { get; set; }
}

public class AiSpendSummaryDto
{
    /// <summary>The feature or provider name; "total" for the grand total.</summary>
    public string Key { get; set; } = null!;

    public long Calls { get; set; }

    public long Refusals { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long CacheReadTokens { get; set; }

    public long CacheWriteTokens { get; set; }

    /// <summary>
    /// The cost of the PRICED calls in this group. Null only when none of them has a
    /// price; when some do and some do not, <see cref="UnpricedCalls"/> says how much of
    /// the group this figure leaves out.
    /// </summary>
    public decimal? EstimatedCostUsd { get; set; }

    /// <summary>Calls whose model has no configured price — 0 means the cost is complete.</summary>
    public long UnpricedCalls { get; set; }
}

/// <summary>GET /api/tutoring/admin/ai-spend/monthly — the long-term history, one row per month.</summary>
public class AiSpendMonthlyReportDto
{
    /// <summary>First month in the report (yyyy-MM-01).</summary>
    public DateOnly From { get; set; }

    /// <summary>Last month in the report (yyyy-MM-01).</summary>
    public DateOnly To { get; set; }

    public string Currency { get; set; } = "USD";

    /// <summary>Months older than this were rolled up from daily rows; newer ones are summed from them live.</summary>
    public DateOnly? DailyRowsKeptFrom { get; set; }

    public List<AiSpendMonthRowDto> Rows { get; set; } = new();

    public List<AiSpendSummaryDto> ByMonth { get; set; } = new();

    public List<AiSpendSummaryDto> ByProvider { get; set; } = new();

    public AiSpendSummaryDto Total { get; set; } = new();
}

public class AiSpendMonthRowDto
{
    /// <summary>yyyy-MM-01.</summary>
    public DateOnly Month { get; set; }

    public string Provider { get; set; } = null!;

    public string Feature { get; set; } = null!;

    public string Model { get; set; } = null!;

    public long Calls { get; set; }

    public long Refusals { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long CacheReadTokens { get; set; }

    public long CacheWriteTokens { get; set; }

    public decimal? EstimatedCostUsd { get; set; }
}
