using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using Shared.Common.Results;
using Shared.Tutoring;
using TutoringBL.DTOs;
using TutoringBL.Services.CircuitLab;
using TutoringDA.Context;
using TutoringDA.Entities;

namespace TutoringBL.Services;

/// <summary>
/// The learner's failed circuits: written by the circuit-hints endpoint, read back as the
/// lab context (<see cref="CircuitLabContextBuilder"/>) that feeds the home mission and the
/// next hint.
///
/// One row per attempt and one per fault (<c>CircuitAttemptErrors</c>, migration 015), and
/// each fault knows whether it was fixed. Two ways a fault becomes resolved:
///
/// * <b>Learner</b> — the app reports it (<see cref="RecordOutcomeAsync"/>);
/// * <b>Inferred</b> — the same learner's next attempt on the same concept, within
///   <c>Tutoring:CircuitResolutionWindowHours</c>, no longer reports it. The simulator would
///   still be reporting it if it were still there.
///
/// Holds catalogue codes only. Reads never throw — a lab history that could not be read
/// thins a recommendation, it must not cost one — and a write that fails is logged and
/// dropped, because the hints it accompanies have already been decided.
/// </summary>
public sealed class CircuitAttemptLog
{
    /// <summary>
    /// Fault rows read back per learner: 20 attempts of up to 20 faults — far more than a
    /// week of lab work, and a hard bound on what one history read costs.
    /// </summary>
    private const int RecentFaultRows = 400;

    private readonly TutoringDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly TutoringSettings _settings;
    private readonly ILogger<CircuitAttemptLog> _logger;

    public CircuitAttemptLog(
        TutoringDbContext db,
        IDateTimeProvider clock,
        IOptions<TutoringSettings> settings,
        ILogger<CircuitAttemptLog> logger)
    {
        _db = db;
        _clock = clock;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>
    /// Records an attempt and its faults, then infers which of this learner's earlier faults
    /// on the same concept the attempt shows fixed. Returns the attempt id, or null when it
    /// could not be written.
    /// </summary>
    /// <param name="codes">Active catalogue codes, distinct, in reported order.</param>
    public async Task<long?> RecordAsync(
        Guid userId,
        string concept,
        IReadOnlyList<string> codes,
        bool hintsGiven,
        string? clientVersion,
        CancellationToken cancellationToken)
    {
        if (codes.Count == 0)
            return null;

        var now = ToStoredPrecision(_clock.UtcNow);
        var storedConcept = concept.Length <= 100 ? concept : concept[..100];

        var attempt = new CircuitAttempt
        {
            UserId = userId,
            Concept = storedConcept,
            HintsGiven = hintsGiven,
            ClientVersion = clientVersion,
            CreatedAt = now
        };

        for (var i = 0; i < codes.Count; i++)
            attempt.Errors.Add(new CircuitAttemptError
            {
                UserId = userId,
                Code = codes[i],
                Position = (short)(i + 1),
                HintGiven = hintsGiven,
                CreatedAt = now
            });

        try
        {
            _db.CircuitAttempts.Add(attempt);
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _db.ChangeTracker.Clear();
            _logger.LogWarning(ex, "A circuit attempt could not be recorded; the hints were returned regardless.");
            return null;
        }

        // Separate from the insert on purpose: the attempt is the fact, the inference is an
        // interpretation of it, and failing to interpret must not lose the fact.
        try
        {
            var since = now - _settings.CircuitResolutionWindow;
            var current = codes.ToList();

            await _db.CircuitAttemptErrors
                .Where(e => e.UserId == userId
                         && !e.Resolved
                         && e.CircuitAttemptId != attempt.Id
                         && e.CreatedAt >= since
                         && e.CreatedAt <= now
                         && !current.Contains(e.Code)
                         && e.CircuitAttempt.Concept == storedConcept)
                .ExecuteUpdateAsync(s => s
                        .SetProperty(e => e.Resolved, true)
                        .SetProperty(e => e.ResolvedAt, (DateTime?)now)
                        .SetProperty(e => e.ResolvedBy, CircuitResolutions.Inferred),
                    cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Earlier circuit faults could not be checked for resolution; the attempt is recorded.");
        }

        return attempt.Id;
    }

    /// <summary>
    /// Every fault of the learner's attempts within <c>Tutoring:LabErrorWindowDays</c>,
    /// newest first. Empty when there are none or they cannot be read.
    /// </summary>
    public async Task<IReadOnlyList<LabErrorOccurrence>> GetHistoryAsync(Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            var since = _clock.UtcNow - _settings.LabErrorWindow;

            return await _db.CircuitAttemptErrors
                .AsNoTracking()
                .Where(e => e.UserId == userId && e.CreatedAt >= since)
                .OrderByDescending(e => e.CreatedAt)
                .ThenByDescending(e => e.CircuitAttemptId)
                .ThenBy(e => e.Position)
                .Take(RecentFaultRows)
                .Select(e => new LabErrorOccurrence(
                    e.CircuitAttemptId, e.CircuitAttempt.Concept, e.Code, e.CreatedAt, e.Resolved))
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The learner's recent circuit attempts could not be read; continuing without them.");
            return [];
        }
    }

    /// <summary>
    /// Distinct codes from the learner's recent attempts, most recent first. A convenience
    /// over <see cref="GetHistoryAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetRecentCodesAsync(Guid userId, CancellationToken cancellationToken) =>
        (await GetHistoryAsync(userId, cancellationToken))
            .Select(o => o.Code)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The learner reports which faults of one of THEIR attempts now work. Another learner's
    /// attempt is a 404 exactly like a missing one, so an id never confirms it exists.
    /// Idempotent: a fault already resolved keeps its first resolution.
    /// </summary>
    public async Task<Result<CircuitAttemptOutcomeDto>> RecordOutcomeAsync(
        Guid userId, long attemptId, IReadOnlyList<string>? fixedCodes, CancellationToken cancellationToken)
    {
        var attempt = await _db.CircuitAttempts
            .Include(a => a.Errors)
            .SingleOrDefaultAsync(a => a.Id == attemptId && a.UserId == userId, cancellationToken);

        if (attempt is null)
            return Result<CircuitAttemptOutcomeDto>.Failure(
                $"محاولة الدائرة رقم {attemptId} غير موجودة", ResultCodes.NotFound);

        var codes = (fixedCodes ?? [])
            .Select(CircuitErrorCatalogue.Normalize)
            .Where(c => c is not null)
            .Cast<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (codes.Count == 0)
            return Result<CircuitAttemptOutcomeDto>.Failure("لازم تبعت أكواد الأخطاء اللي اتصلّحت");

        var foreign = codes.Where(c => attempt.Errors.All(e => e.Code != c)).ToList();

        if (foreign.Count > 0)
            return Result<CircuitAttemptOutcomeDto>.Failure(
                $"الأكواد دي مش من أخطاء المحاولة رقم {attemptId}: {string.Join("، ", foreign)}");

        var now = ToStoredPrecision(_clock.UtcNow);

        foreach (var error in attempt.Errors.Where(e => !e.Resolved && codes.Contains(e.Code)))
        {
            error.Resolved = true;
            error.ResolvedAt = now;
            error.ResolvedBy = CircuitResolutions.Learner;
        }

        await _db.SaveChangesAsync(cancellationToken);

        return Result<CircuitAttemptOutcomeDto>.Success(new CircuitAttemptOutcomeDto
        {
            AttemptId = attempt.Id,
            Concept = attempt.Concept,
            Errors = attempt.Errors.OrderBy(e => e.Position).Select(ToDto).ToList()
        });
    }

    /// <summary>
    /// Whole milliseconds, which is what DATETIME2(3) keeps — so a value returned straight
    /// after a write is the value every later read returns, not a more precise twin of it.
    /// </summary>
    private static DateTime ToStoredPrecision(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, value.Kind);

    public static CircuitAttemptErrorDto ToDto(CircuitAttemptError error) => new()
    {
        Code = error.Code,
        Position = error.Position,
        Resolved = error.Resolved,
        ResolvedAt = error.ResolvedAt,
        ResolvedBy = error.ResolvedBy,
        HintGiven = error.HintGiven
    };
}

/// <summary>Who resolved a circuit fault. Mirrors CK_CircuitAttemptErrors_ResolvedBy.</summary>
public static class CircuitResolutions
{
    /// <summary>The app reported it fixed.</summary>
    public const string Learner = "Learner";

    /// <summary>A later attempt on the same concept no longer reported it.</summary>
    public const string Inferred = "Inferred";
}
