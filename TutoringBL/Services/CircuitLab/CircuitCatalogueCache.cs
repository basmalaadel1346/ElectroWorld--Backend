using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Tutoring;
using TutoringDA.Context;
using TutoringDA.Entities;

namespace TutoringBL.Services.CircuitLab;

/// <summary>
/// The live circuit catalogue, held in memory.
///
/// Every circuit-hints request and every home recommendation needs it, and it changes only
/// when an admin edits it — so it is read once and kept, not queried per request. Two
/// things end a cached copy: an admin edit on this instance (<see cref="Invalidate"/>, at
/// once), and <c>Tutoring:CircuitCatalogueCacheSeconds</c> (default 300), which bounds how
/// long OTHER instances keep serving the old list.
///
/// <b>It never fails a learner.</b> If the table cannot be read, or has no rows at all (the
/// migration has not run), the hard-coded seed (<see cref="CircuitErrorCatalogue"/>) is
/// served instead, marked <see cref="CircuitCatalogueSnapshot.IsFallback"/>, and the read
/// is retried after 30 seconds rather than after the full cache period.
/// </summary>
public sealed class CircuitCatalogueCache
{
    /// <summary>How soon a failed read is retried. Short: the fallback may be missing an admin's codes.</summary>
    private static readonly TimeSpan FallbackRetry = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly TutoringSettings _settings;
    private readonly ILogger<CircuitCatalogueCache> _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private CachedCatalogue? _cached;
    private long _generation;

    public CircuitCatalogueCache(
        IServiceScopeFactory scopes,
        IOptions<TutoringSettings> settings,
        ILogger<CircuitCatalogueCache> logger,
        TimeProvider? time = null)
    {
        _scopes = scopes;
        _settings = settings.Value;
        _logger = logger;
        // A monotonic clock, not IDateTimeProvider: expiry must not move when a test (or an
        // NTP correction) moves the wall clock.
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The current catalogue. Reads the table at most once per cache period.</summary>
    public async Task<CircuitCatalogueSnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        var cached = Volatile.Read(ref _cached);

        if (cached is not null && !cached.IsExpired(_time))
            return cached.Snapshot;

        await _gate.WaitAsync(cancellationToken);

        try
        {
            cached = Volatile.Read(ref _cached);

            if (cached is not null && !cached.IsExpired(_time))
                return cached.Snapshot;

            var generation = Interlocked.Read(ref _generation);
            var (snapshot, lifetime) = await LoadAsync(cancellationToken);

            // An edit that landed WHILE this read was running may not be in it, so such a
            // result is served once and not kept.
            if (Interlocked.Read(ref _generation) == generation)
                Volatile.Write(ref _cached, new CachedCatalogue(snapshot, _time.GetTimestamp(), lifetime));

            return snapshot;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Drops the cached copy: the next read goes to the table. Called after every admin edit.</summary>
    public void Invalidate()
    {
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _cached, null);
    }

    private async Task<(CircuitCatalogueSnapshot Snapshot, TimeSpan Lifetime)> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var source = scope.ServiceProvider.GetRequiredService<ICircuitCatalogueSource>();
            var load = await source.LoadAsync(cancellationToken);

            if (load.TotalRows == 0)
            {
                _logger.LogWarning(
                    "Tutoring.CircuitErrorTypes has no rows (has migration 015 run?); serving the built-in circuit catalogue.");

                return (CircuitCatalogueSnapshot.Fallback(), _settings.CircuitCatalogueCacheDuration);
            }

            return (new CircuitCatalogueSnapshot(load.Active, isFallback: false), _settings.CircuitCatalogueCacheDuration);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The circuit catalogue could not be read; serving the built-in one for now.");
            return (CircuitCatalogueSnapshot.Fallback(), FallbackRetry);
        }
    }

    private sealed record CachedCatalogue(CircuitCatalogueSnapshot Snapshot, long LoadedAt, TimeSpan Lifetime)
    {
        public bool IsExpired(TimeProvider time) => time.GetElapsedTime(LoadedAt) >= Lifetime;
    }
}

/// <summary>
/// One immutable reading of the ACTIVE catalogue, with its version. Entries are ordered by
/// code, so the same content always produces the same bytes and the same version.
/// </summary>
public sealed class CircuitCatalogueSnapshot
{
    private readonly Dictionary<string, CircuitErrorDefinition> _byCode;
    private readonly Dictionary<string, string> _conceptsByKey;

    public CircuitCatalogueSnapshot(IEnumerable<CircuitErrorDefinition> active, bool isFallback)
    {
        Entries = active
            .GroupBy(e => e.Code, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(e => e.Code, StringComparer.Ordinal)
            .ToList();

        _byCode = Entries.ToDictionary(e => e.Code, StringComparer.Ordinal);

        _conceptsByKey = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var entry in Entries)
            if (CircuitConceptResolver.Key(entry.Concept) is { } key)
                _conceptsByKey.TryAdd(key, entry.Concept.Trim());

        IsFallback = isFallback;
        Version = ComputeVersion(Entries);
    }

    /// <summary>The built-in seed, for when the table cannot be read.</summary>
    public static CircuitCatalogueSnapshot Fallback() => new(CircuitErrorCatalogue.All, isFallback: true);

    /// <summary>Active entries, by code.</summary>
    public IReadOnlyList<CircuitErrorDefinition> Entries { get; }

    /// <summary>
    /// 16 hex characters derived from every field the catalogue endpoint returns. It changes
    /// exactly when the content does — so the simulator can compare it at start-up — and
    /// the built-in seed has the same version as an unedited table.
    /// </summary>
    public string Version { get; }

    /// <summary>True when this is the built-in seed served because the table could not be read.</summary>
    public bool IsFallback { get; }

    /// <summary>The active entry for a code in any spelling, or null (unknown or deactivated).</summary>
    public CircuitErrorDefinition? Find(string? code) =>
        CircuitErrorCatalogue.Normalize(code) is { } normalized && _byCode.TryGetValue(normalized, out var entry)
            ? entry
            : null;

    /// <summary>The catalogue's own spelling of a concept, matched loosely ("Closed_Loop" → "closed loop"), or null.</summary>
    public string? FindConcept(string? concept) =>
        CircuitConceptResolver.Key(concept) is { } key && _conceptsByKey.TryGetValue(key, out var canonical)
            ? canonical
            : null;

    public static string ComputeVersion(IEnumerable<CircuitErrorDefinition> entries)
    {
        var text = new StringBuilder();

        foreach (var e in entries.OrderBy(e => e.Code, StringComparer.Ordinal))
            text.Append(e.Code).Append('\u001f')
                .Append(e.ModelDescription).Append('\u001f')
                .Append(e.LabelAr).Append('\u001f')
                .Append(e.LabelEn).Append('\u001f')
                .Append(e.Concept).Append('\u001f')
                .Append(e.Severity).Append('\u001e');

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }
}

/// <summary>Where the cache reads the catalogue from. An interface so the cache can be tested without a database.</summary>
public interface ICircuitCatalogueSource
{
    Task<CircuitCatalogueLoad> LoadAsync(CancellationToken cancellationToken);
}

/// <param name="Active">The active entries.</param>
/// <param name="TotalRows">Every row, active or not. Zero means the table was never seeded — the cue to fall back.</param>
public sealed record CircuitCatalogueLoad(IReadOnlyList<CircuitErrorDefinition> Active, int TotalRows);

/// <summary>Reads <c>Tutoring.CircuitErrorTypes</c>.</summary>
public sealed class DbCircuitCatalogueSource : ICircuitCatalogueSource
{
    private readonly TutoringDbContext _db;

    public DbCircuitCatalogueSource(TutoringDbContext db) => _db = db;

    public async Task<CircuitCatalogueLoad> LoadAsync(CancellationToken cancellationToken)
    {
        var rows = await _db.CircuitErrorTypes.AsNoTracking().ToListAsync(cancellationToken);

        return new CircuitCatalogueLoad(
            rows.Where(r => r.IsActive).Select(ToDefinition).ToList(),
            rows.Count);
    }

    public static CircuitErrorDefinition ToDefinition(CircuitErrorType row) =>
        new(row.Code, row.ModelDescription, row.LabelAr, row.LabelEn, row.Concept, row.Severity);
}
