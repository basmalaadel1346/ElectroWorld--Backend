using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using TutoringBL.DTOs;
using TutoringDA.Context;
using TutoringDA.Entities;

namespace TutoringBL.Services;

/// <summary>
/// Writes accumulated AI spend to <c>Tutoring.AiSpend</c>, and reads it back as a
/// report.
///
/// The write is a MERGE per key with HOLDLOCK, i.e. an atomic "add to the row, or
/// create it". Two instances flushing the same (day, provider, feature, model) at the
/// same moment both land; neither overwrites the other and neither fails on the unique
/// index.
/// </summary>
public sealed class AiSpendStore
{
    /// <summary>Longest range one report may cover — a quarter, which is what a budget review looks at.</summary>
    public const int MaxReportDays = 92;

    private readonly TutoringDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly TutoringSettings _settings;

    public AiSpendStore(TutoringDbContext db, IDateTimeProvider clock, IOptions<TutoringSettings> settings)
    {
        _db = db;
        _clock = clock;
        _settings = settings.Value;
    }

    public async Task AddAsync(IReadOnlyList<AiSpendIncrement> increments, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        // One transaction for the batch: on failure the worker puts the WHOLE batch back,
        // so rows merged before the failure must roll back too, or they would be counted
        // again on the next flush.
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        foreach (var (key, t) in increments)
        {
            var day = key.Day.ToDateTime(TimeOnly.MinValue);

            await _db.Database.ExecuteSqlInterpolatedAsync($"""
                MERGE Tutoring.AiSpend WITH (HOLDLOCK) AS target
                USING (SELECT CAST({day} AS DATE) AS SpendDate, {key.Provider} AS Provider,
                              {key.Feature} AS Feature, {key.Model} AS Model) AS source
                   ON target.SpendDate = source.SpendDate
                  AND target.Provider  = source.Provider
                  AND target.Feature   = source.Feature
                  AND target.Model     = source.Model
                WHEN MATCHED THEN UPDATE SET
                    Calls            = target.Calls            + {t.Calls},
                    Refusals         = target.Refusals         + {t.Refusals},
                    InputTokens      = target.InputTokens      + {t.InputTokens},
                    OutputTokens     = target.OutputTokens     + {t.OutputTokens},
                    CacheReadTokens  = target.CacheReadTokens  + {t.CacheReadTokens},
                    CacheWriteTokens = target.CacheWriteTokens + {t.CacheWriteTokens},
                    UpdatedAt        = {now}
                WHEN NOT MATCHED THEN INSERT
                    (SpendDate, Provider, Feature, Model, Calls, Refusals,
                     InputTokens, OutputTokens, CacheReadTokens, CacheWriteTokens, UpdatedAt)
                VALUES
                    (source.SpendDate, source.Provider, source.Feature, source.Model, {t.Calls}, {t.Refusals},
                     {t.InputTokens}, {t.OutputTokens}, {t.CacheReadTokens}, {t.CacheWriteTokens}, {now});
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Spend between two UTC days, inclusive. Defaults to the last seven days; a range
    /// longer than <see cref="MaxReportDays"/> or ending before it starts is a caller error.
    /// </summary>
    public async Task<AiSpendReportDto> GetReportAsync(
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_clock.UtcNow);
        var end = to ?? today;
        var start = from ?? end.AddDays(-6);

        if (start > end)
            throw new ArgumentException("تاريخ البداية لازم يكون قبل تاريخ النهاية", nameof(from));

        if (end.DayNumber - start.DayNumber + 1 > MaxReportDays)
            throw new ArgumentException($"أقصى مدة للتقرير {MaxReportDays} يوم", nameof(to));

        var rows = await _db.AiSpend
            .AsNoTracking()
            .Where(r => r.SpendDate >= start && r.SpendDate <= end)
            .OrderByDescending(r => r.SpendDate)
            .ThenBy(r => r.Provider)
            .ThenBy(r => r.Feature)
            .ToListAsync(cancellationToken);

        var mapped = rows.Select(ToRow).ToList();

        return new AiSpendReportDto
        {
            From = start,
            To = end,
            Rows = mapped,
            ByFeature = Summarize(mapped, r => r.Feature),
            ByProvider = Summarize(mapped, r => r.Provider),
            Total = Sum("total", mapped)
        };
    }

    private AiSpendRowDto ToRow(AiSpend row) => new()
    {
        Date = row.SpendDate,
        Provider = row.Provider,
        Feature = row.Feature,
        Model = row.Model,
        Calls = row.Calls,
        Refusals = row.Refusals,
        InputTokens = row.InputTokens,
        OutputTokens = row.OutputTokens,
        CacheReadTokens = row.CacheReadTokens,
        CacheWriteTokens = row.CacheWriteTokens,
        EstimatedCostUsd = EstimateCost(row)
    };

    /// <summary>
    /// The estimate, or null when this model has no configured price. Never a guess:
    /// a cost report that invents a number for an unknown model is worse than one that
    /// says it does not know.
    /// </summary>
    public decimal? EstimateCost(AiSpend row) =>
        EstimateCost(row.Provider, row.Model, row.InputTokens, row.OutputTokens, row.CacheReadTokens, row.CacheWriteTokens);

    /// <summary>
    /// $0 for a provider the platform does not pay for (<c>Tutoring:ZeroCostProviders</c>),
    /// the priced estimate for a model in <c>Tutoring:AiPrices</c>, and null — "unknown",
    /// never a guess — for anything else.
    /// </summary>
    public decimal? EstimateCost(
        string provider, string model, long inputTokens, long outputTokens, long cacheReadTokens, long cacheWriteTokens)
    {
        if (_settings.EffectiveZeroCostProviders.Any(p => string.Equals(p, provider, StringComparison.OrdinalIgnoreCase)))
            return 0m;

        if (!_settings.AiPrices.TryGetValue(model, out var price))
            return null;

        var cost = inputTokens * price.InputPerMillion
                 + outputTokens * price.OutputPerMillion
                 + cacheReadTokens * price.CacheReadPerMillion
                 + cacheWriteTokens * price.CacheWritePerMillion;

        return Math.Round(cost / 1_000_000m, 4, MidpointRounding.AwayFromZero);
    }

    // ================================================================== retention

    /// <summary>
    /// Rolls every daily row older than the retention window into
    /// <c>Tutoring.AiSpendMonthly</c> and deletes it — whole months only, in one
    /// transaction, so a crash half-way leaves either both or neither. Serialised across
    /// instances with an application lock: two concurrent rollups reading the same daily
    /// rows would otherwise count them twice. Returns the number of daily rows rolled up.
    /// </summary>
    public async Task<int> RollUpOldDailyRowsAsync(CancellationToken cancellationToken)
    {
        var months = _settings.EffectiveAiSpendDailyRetentionMonths;

        if (months == 0)
            return 0;

        var today = DateOnly.FromDateTime(_clock.UtcNow);
        var cutoff = new DateOnly(today.Year, today.Month, 1).AddMonths(-months);
        var cutoffDate = cutoff.ToDateTime(TimeOnly.MinValue);
        var now = _clock.UtcNow;

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        await _db.Database.ExecuteSqlRawAsync(
            "EXEC sp_getapplock @Resource = N'Tutoring.AiSpendRollup', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;",
            cancellationToken);

        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            MERGE Tutoring.AiSpendMonthly WITH (HOLDLOCK) AS target
            USING (
                SELECT DATEFROMPARTS(YEAR(SpendDate), MONTH(SpendDate), 1) AS SpendMonth,
                       Provider, Feature, Model,
                       SUM(Calls) AS Calls, SUM(Refusals) AS Refusals,
                       SUM(InputTokens) AS InputTokens, SUM(OutputTokens) AS OutputTokens,
                       SUM(CacheReadTokens) AS CacheReadTokens, SUM(CacheWriteTokens) AS CacheWriteTokens
                  FROM Tutoring.AiSpend
                 WHERE SpendDate < CAST({cutoffDate} AS DATE)
                 GROUP BY DATEFROMPARTS(YEAR(SpendDate), MONTH(SpendDate), 1), Provider, Feature, Model
            ) AS source
               ON target.SpendMonth = source.SpendMonth
              AND target.Provider   = source.Provider
              AND target.Feature    = source.Feature
              AND target.Model      = source.Model
            WHEN MATCHED THEN UPDATE SET
                Calls            = target.Calls            + source.Calls,
                Refusals         = target.Refusals         + source.Refusals,
                InputTokens      = target.InputTokens      + source.InputTokens,
                OutputTokens     = target.OutputTokens     + source.OutputTokens,
                CacheReadTokens  = target.CacheReadTokens  + source.CacheReadTokens,
                CacheWriteTokens = target.CacheWriteTokens + source.CacheWriteTokens,
                UpdatedAt        = {now}
            WHEN NOT MATCHED THEN INSERT
                (SpendMonth, Provider, Feature, Model, Calls, Refusals,
                 InputTokens, OutputTokens, CacheReadTokens, CacheWriteTokens, UpdatedAt)
            VALUES
                (source.SpendMonth, source.Provider, source.Feature, source.Model, source.Calls, source.Refusals,
                 source.InputTokens, source.OutputTokens, source.CacheReadTokens, source.CacheWriteTokens, {now});
            """, cancellationToken);

        var deleted = await _db.AiSpend
            .Where(r => r.SpendDate < cutoff)
            .ExecuteDeleteAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    /// <summary>Longest range of the monthly report: five years.</summary>
    public const int MaxReportMonths = 60;

    /// <summary>
    /// Spend per month between two months, inclusive (default: the last twelve). Months
    /// already rolled up come from <c>AiSpendMonthly</c>; recent ones are summed from the
    /// daily rows on the fly — the report is the same either way.
    /// </summary>
    public async Task<AiSpendMonthlyReportDto> GetMonthlyReportAsync(
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_clock.UtcNow);
        var end = FirstOfMonth(to ?? today);
        var start = FirstOfMonth(from ?? end.AddMonths(-11));

        if (start > end)
            throw new ArgumentException("شهر البداية لازم يكون قبل شهر النهاية", nameof(from));

        if ((end.Year - start.Year) * 12 + end.Month - start.Month + 1 > MaxReportMonths)
            throw new ArgumentException($"أقصى مدة للتقرير الشهري {MaxReportMonths} شهر", nameof(to));

        var endExclusive = end.AddMonths(1);

        var rolled = await _db.AiSpendMonthly.AsNoTracking()
            .Where(r => r.SpendMonth >= start && r.SpendMonth <= end)
            .Select(r => new { Month = r.SpendMonth, r.Provider, r.Feature, r.Model, r.Calls, r.Refusals,
                               r.InputTokens, r.OutputTokens, r.CacheReadTokens, r.CacheWriteTokens })
            .ToListAsync(cancellationToken);

        var daily = await _db.AiSpend.AsNoTracking()
            .Where(r => r.SpendDate >= start && r.SpendDate < endExclusive)
            .Select(r => new { r.SpendDate, r.Provider, r.Feature, r.Model, r.Calls, r.Refusals,
                               r.InputTokens, r.OutputTokens, r.CacheReadTokens, r.CacheWriteTokens })
            .ToListAsync(cancellationToken);

        var rows = rolled
            .Select(r => (r.Month, r.Provider, r.Feature, r.Model, r.Calls, r.Refusals, r.InputTokens, r.OutputTokens, r.CacheReadTokens, r.CacheWriteTokens))
            .Concat(daily.Select(r => (FirstOfMonth(r.SpendDate), r.Provider, r.Feature, r.Model, r.Calls, r.Refusals, r.InputTokens, r.OutputTokens, r.CacheReadTokens, r.CacheWriteTokens)))
            .GroupBy(r => (r.Item1, r.Provider, r.Feature, r.Model))
            .Select(g =>
            {
                var (month, provider, feature, model) = g.Key;
                long input = g.Sum(x => x.InputTokens), output = g.Sum(x => x.OutputTokens),
                     read = g.Sum(x => x.CacheReadTokens), write = g.Sum(x => x.CacheWriteTokens);

                return new AiSpendMonthRowDto
                {
                    Month = month,
                    Provider = provider,
                    Feature = feature,
                    Model = model,
                    Calls = g.Sum(x => x.Calls),
                    Refusals = g.Sum(x => x.Refusals),
                    InputTokens = input,
                    OutputTokens = output,
                    CacheReadTokens = read,
                    CacheWriteTokens = write,
                    EstimatedCostUsd = EstimateCost(provider, model, input, output, read, write)
                };
            })
            .OrderByDescending(r => r.Month).ThenBy(r => r.Provider).ThenBy(r => r.Feature)
            .ToList();

        var asRows = rows.Select(r => new AiSpendRowDto
        {
            Date = r.Month, Provider = r.Provider, Feature = r.Feature, Model = r.Model, Calls = r.Calls,
            Refusals = r.Refusals, InputTokens = r.InputTokens, OutputTokens = r.OutputTokens,
            CacheReadTokens = r.CacheReadTokens, CacheWriteTokens = r.CacheWriteTokens, EstimatedCostUsd = r.EstimatedCostUsd
        }).ToList();

        var months = _settings.EffectiveAiSpendDailyRetentionMonths;

        return new AiSpendMonthlyReportDto
        {
            From = start,
            To = end,
            DailyRowsKeptFrom = months == 0 ? null : new DateOnly(today.Year, today.Month, 1).AddMonths(-months),
            Rows = rows,
            ByMonth = Summarize(asRows, r => r.Date.ToString("yyyy-MM")),
            ByProvider = Summarize(asRows, r => r.Provider),
            Total = Sum("total", asRows)
        };
    }

    private static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    private static List<AiSpendSummaryDto> Summarize(List<AiSpendRowDto> rows, Func<AiSpendRowDto, string> key) =>
        rows.GroupBy(key)
            .Select(g => Sum(g.Key, g.ToList()))
            .OrderByDescending(s => s.EstimatedCostUsd ?? 0)
            .ThenByDescending(s => s.Calls)
            .ToList();

    private static AiSpendSummaryDto Sum(string key, List<AiSpendRowDto> rows) => new()
    {
        Key = key,
        Calls = rows.Sum(r => r.Calls),
        Refusals = rows.Sum(r => r.Refusals),
        InputTokens = rows.Sum(r => r.InputTokens),
        OutputTokens = rows.Sum(r => r.OutputTokens),
        CacheReadTokens = rows.Sum(r => r.CacheReadTokens),
        CacheWriteTokens = rows.Sum(r => r.CacheWriteTokens),
        EstimatedCostUsd = rows.Any(r => r.EstimatedCostUsd is not null)
            ? rows.Sum(r => r.EstimatedCostUsd ?? 0)
            : null,
        UnpricedCalls = rows.Where(r => r.EstimatedCostUsd is null).Sum(r => r.Calls)
    };
}
