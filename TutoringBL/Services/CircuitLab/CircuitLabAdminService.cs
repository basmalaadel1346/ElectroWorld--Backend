using Microsoft.EntityFrameworkCore;
using Shared.Common.Abstractions;
using Shared.Common.Results;
using Shared.Tutoring;
using TutoringBL.DTOs;
using TutoringDA.Context;

namespace TutoringBL.Services.CircuitLab;

/// <summary>
/// The Platform admin's window on the circuit lab: the attempts themselves, the codes the
/// simulator sends that the catalogue does not know, and what goes wrong over time.
///
/// Before this there was no view at all — the only way to learn that half the class kept
/// reversing LEDs, or that a new simulator build was sending a code nobody had catalogued,
/// was a database query. Every read is AsNoTracking, bounded by paging or a date range, and
/// runs on the indexes migration 015 created for it.
/// </summary>
public sealed class CircuitLabAdminService
{
    /// <summary>Longest range one analytics request may cover — a quarter, like the AI spend report.</summary>
    public const int MaxAnalyticsDays = 92;

    /// <summary>The default range when none is given: the last 30 days.</summary>
    public const int DefaultAnalyticsDays = 30;

    private const int MaxPageSize = 100;

    private readonly TutoringDbContext _db;
    private readonly IDateTimeProvider _clock;

    public CircuitLabAdminService(TutoringDbContext db, IDateTimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    // ---------------------------------------------------------------- attempts

    public async Task<Result<CircuitAttemptPageDto>> ListAttemptsAsync(
        CircuitAttemptFilterDto filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);

        if (filter.From is { } f && filter.To is { } t && f > t)
            return Result<CircuitAttemptPageDto>.Failure("تاريخ البداية بعد تاريخ النهاية");

        string? code = null;

        if (!string.IsNullOrWhiteSpace(filter.Code))
        {
            code = CircuitErrorCatalogue.Normalize(filter.Code);

            if (code is null)
                return Result<CircuitAttemptPageDto>.Failure("كود الخطأ غير صالح");
        }

        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, MaxPageSize);

        var query = _db.CircuitAttempts.AsNoTracking().AsQueryable();

        if (filter.LearnerId is { } learner)
            query = query.Where(a => a.UserId == learner);

        if (!string.IsNullOrWhiteSpace(filter.Concept))
        {
            var concept = filter.Concept.Trim();
            // The column's collation is case-insensitive, so equality already ignores case.
            query = query.Where(a => a.Concept == concept);
        }

        if (filter.From is { } from)
        {
            var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(a => a.CreatedAt >= start);
        }

        if (filter.To is { } to)
        {
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(a => a.CreatedAt < end);
        }

        if (code is not null)
            query = query.Where(a => a.Errors.Any(e => e.Code == code));

        if (filter.Resolved is { } resolved)
            query = resolved
                ? query.Where(a => !a.Errors.Any(e => !e.Resolved && (code == null || e.Code == code)))
                : query.Where(a => a.Errors.Any(e => !e.Resolved && (code == null || e.Code == code)));

        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(a => new CircuitAttemptAdminDto
            {
                Id = a.Id,
                LearnerId = a.UserId,
                Concept = a.Concept,
                HintsGiven = a.HintsGiven,
                ClientVersion = a.ClientVersion,
                CreatedAt = a.CreatedAt,
                Errors = a.Errors
                    .OrderBy(e => e.Position)
                    .Select(e => new CircuitAttemptErrorDto
                    {
                        Code = e.Code,
                        Position = e.Position,
                        Resolved = e.Resolved,
                        ResolvedAt = e.ResolvedAt,
                        ResolvedBy = e.ResolvedBy,
                        HintGiven = e.HintGiven
                    })
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        return Result<CircuitAttemptPageDto>.Success(new CircuitAttemptPageDto
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = total
        });
    }

    // ---------------------------------------------------------------- unknown codes

    public async Task<Result<UnknownCircuitCodePageDto>> ListUnknownCodesAsync(
        int page, int pageSize, CancellationToken cancellationToken)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var total = await _db.UnknownCircuitCodes.CountAsync(cancellationToken);

        var rows = await _db.UnknownCircuitCodes
            .AsNoTracking()
            .OrderByDescending(u => u.LastSeenAt)
            .ThenBy(u => u.Code)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(u => new
            {
                u.Code,
                u.ClientVersion,
                u.FirstSeenAt,
                u.LastSeenAt,
                u.SeenCount,
                // The catalogue may have caught up since: say so, so the admin can tell
                // "still to do" from "done" without cross-checking by hand.
                Active = _db.CircuitErrorTypes.Where(t => t.Code == u.Code).Select(t => (bool?)t.IsActive).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        return Result<UnknownCircuitCodePageDto>.Success(new UnknownCircuitCodePageDto
        {
            Items = rows.Select(r => new UnknownCircuitCodeDto
            {
                Code = r.Code,
                ClientVersion = string.IsNullOrEmpty(r.ClientVersion) ? null : r.ClientVersion,
                FirstSeenAt = r.FirstSeenAt,
                LastSeenAt = r.LastSeenAt,
                SeenCount = r.SeenCount,
                CatalogueStatus = r.Active switch
                {
                    true => "Active",
                    false => "Inactive",
                    null => "Missing"
                }
            }).ToList(),
            Page = page,
            PageSize = pageSize,
            TotalCount = total
        });
    }

    // ---------------------------------------------------------------- analytics

    public async Task<Result<CircuitLabAnalyticsDto>> GetAnalyticsAsync(
        DateOnly? from, DateOnly? to, int top, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_clock.UtcNow);
        var end = to ?? today;
        var start = from ?? end.AddDays(-(DefaultAnalyticsDays - 1));

        if (start > end)
            return Result<CircuitLabAnalyticsDto>.Failure("تاريخ البداية بعد تاريخ النهاية");

        if (end.DayNumber - start.DayNumber + 1 > MaxAnalyticsDays)
            return Result<CircuitLabAnalyticsDto>.Failure($"أقصى مدة للتقرير {MaxAnalyticsDays} يوم");

        top = Math.Clamp(top, 1, 50);

        var since = start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var until = end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var errors = _db.CircuitAttemptErrors.AsNoTracking().Where(e => e.CreatedAt >= since && e.CreatedAt < until);

        var catalogue = await _db.CircuitErrorTypes.AsNoTracking()
            .ToDictionaryAsync(t => t.Code, StringComparer.OrdinalIgnoreCase, cancellationToken);

        // ---- totals, and the hint-effectiveness split
        var byHint = await errors
            .GroupBy(e => e.HintGiven)
            .Select(g => new
            {
                HintGiven = g.Key,
                Errors = g.Count(),
                Resolved = g.Count(e => e.Resolved),
                ByLearner = g.Count(e => e.ResolvedBy == CircuitResolutions.Learner),
                Inferred = g.Count(e => e.ResolvedBy == CircuitResolutions.Inferred)
            })
            .ToListAsync(cancellationToken);

        var attempts = await _db.CircuitAttempts.AsNoTracking()
            .CountAsync(a => a.CreatedAt >= since && a.CreatedAt < until, cancellationToken);

        var learners = await errors.Select(e => e.UserId).Distinct().CountAsync(cancellationToken);

        var withHints = byHint.FirstOrDefault(h => h.HintGiven);
        var withoutHints = byHint.FirstOrDefault(h => !h.HintGiven);
        var totalErrors = byHint.Sum(h => h.Errors);
        var totalResolved = byHint.Sum(h => h.Resolved);

        var totals = new CircuitLabTotalsDto
        {
            Attempts = attempts,
            Errors = totalErrors,
            Learners = learners,
            Resolved = totalResolved,
            ResolvedByLearner = byHint.Sum(h => h.ByLearner),
            ResolvedInferred = byHint.Sum(h => h.Inferred),
            ResolutionRate = Rate(totalResolved, totalErrors),
            ResolutionRateWithHints = Rate(withHints?.Resolved ?? 0, withHints?.Errors ?? 0),
            ResolutionRateWithoutHints = Rate(withoutHints?.Resolved ?? 0, withoutHints?.Errors ?? 0)
        };

        // ---- most common errors
        var common = await errors
            .GroupBy(e => e.Code)
            .Select(g => new
            {
                Code = g.Key,
                Occurrences = g.Count(),
                Learners = g.Select(e => e.UserId).Distinct().Count(),
                Resolved = g.Count(e => e.Resolved)
            })
            .OrderByDescending(x => x.Occurrences)
            .ThenBy(x => x.Code)
            .Take(top)
            .ToListAsync(cancellationToken);

        // ---- most problematic concepts (the catalogue's concepts: a bounded vocabulary
        // an admin can act on, unlike whatever each attempt was called)
        var concepts = await (
                from e in errors
                join t in _db.CircuitErrorTypes on e.Code equals t.Code
                group e by t.Concept into g
                select new
                {
                    Concept = g.Key,
                    Errors = g.Count(),
                    Unresolved = g.Count(e => !e.Resolved),
                    Attempts = g.Select(e => e.CircuitAttemptId).Distinct().Count(),
                    Learners = g.Select(e => e.UserId).Distinct().Count()
                })
            .OrderByDescending(x => x.Unresolved)
            .ThenByDescending(x => x.Errors)
            .ThenBy(x => x.Concept)
            .Take(top)
            .ToListAsync(cancellationToken);

        // ---- the same learner hitting the same code again and again
        var repeated = await errors
            .GroupBy(e => new { e.UserId, e.Code })
            .Select(g => new
            {
                g.Key.UserId,
                g.Key.Code,
                Occurrences = g.Count(),
                Unresolved = g.Count(e => !e.Resolved),
                First = g.Min(e => e.CreatedAt),
                Last = g.Max(e => e.CreatedAt)
            })
            .Where(x => x.Occurrences >= 2)
            .OrderByDescending(x => x.Occurrences)
            .ThenByDescending(x => x.Last)
            .Take(top)
            .ToListAsync(cancellationToken);

        // ---- per learner
        var perLearner = await errors
            .GroupBy(e => e.UserId)
            .Select(g => new
            {
                UserId = g.Key,
                Attempts = g.Select(e => e.CircuitAttemptId).Distinct().Count(),
                Errors = g.Count(),
                DistinctCodes = g.Select(e => e.Code).Distinct().Count(),
                Unresolved = g.Count(e => !e.Resolved),
                Last = g.Max(e => e.CreatedAt)
            })
            .OrderByDescending(x => x.Errors)
            .ThenByDescending(x => x.Last)
            .Take(top)
            .ToListAsync(cancellationToken);

        // ---- frequency over time, one bucket per UTC day
        var daily = await errors
            .GroupBy(e => e.CreatedAt.Date)
            .Select(g => new
            {
                Day = g.Key,
                Errors = g.Count(),
                Attempts = g.Select(e => e.CircuitAttemptId).Distinct().Count(),
                Learners = g.Select(e => e.UserId).Distinct().Count()
            })
            .ToListAsync(cancellationToken);

        var dailyByDay = daily.ToDictionary(d => DateOnly.FromDateTime(d.Day));

        return Result<CircuitLabAnalyticsDto>.Success(new CircuitLabAnalyticsDto
        {
            From = start,
            To = end,
            Totals = totals,
            MostCommonErrors = common.Select(c => new CircuitErrorStatDto
            {
                Code = c.Code,
                Concept = catalogue.GetValueOrDefault(c.Code)?.Concept,
                Severity = catalogue.GetValueOrDefault(c.Code)?.Severity,
                Occurrences = c.Occurrences,
                Learners = c.Learners,
                Resolved = c.Resolved,
                ResolutionRate = Rate(c.Resolved, c.Occurrences)
            }).ToList(),
            MostProblematicConcepts = concepts.Select(c => new CircuitConceptStatDto
            {
                Concept = c.Concept,
                Errors = c.Errors,
                Unresolved = c.Unresolved,
                Attempts = c.Attempts,
                Learners = c.Learners,
                UnresolvedRate = Rate(c.Unresolved, c.Errors)
            }).ToList(),
            MostRepeated = repeated.Select(r => new CircuitRepeatStatDto
            {
                LearnerId = r.UserId,
                Code = r.Code,
                Occurrences = r.Occurrences,
                Unresolved = r.Unresolved,
                FirstSeenAt = r.First,
                LastSeenAt = r.Last
            }).ToList(),
            PerLearner = perLearner.Select(p => new CircuitLearnerStatDto
            {
                LearnerId = p.UserId,
                Attempts = p.Attempts,
                Errors = p.Errors,
                DistinctCodes = p.DistinctCodes,
                Unresolved = p.Unresolved,
                LastAttemptAt = p.Last
            }).ToList(),
            // Every day of the range, zeros included: a chart of "frequency over time" with
            // the quiet days missing would draw a straight line across them.
            Daily = Enumerable.Range(0, end.DayNumber - start.DayNumber + 1)
                .Select(i => start.AddDays(i))
                .Select(day => dailyByDay.TryGetValue(day, out var d)
                    ? new CircuitDailyStatDto { Date = day, Attempts = d.Attempts, Errors = d.Errors, Learners = d.Learners }
                    : new CircuitDailyStatDto { Date = day })
                .ToList()
        });
    }

    private static double Rate(int part, int whole) =>
        whole <= 0 ? 0 : Math.Round((double)part / whole, 3, MidpointRounding.AwayFromZero);
}
