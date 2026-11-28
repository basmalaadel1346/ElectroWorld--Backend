using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Common.Abstractions;
using TutoringDA.Context;

namespace TutoringBL.Services.CircuitLab;

/// <summary>
/// Counts the error codes the simulator sends that the catalogue does not know, per client
/// version, in <c>Tutoring.UnknownCircuitCodes</c>.
///
/// A MERGE per code with HOLDLOCK — an atomic "add one, or create the row" — so two
/// learners on the same new simulator build reporting the same code at the same moment
/// both count, and neither fails on the unique key. Best effort: a failed write is logged
/// and dropped, because the hint it accompanies must not wait on telemetry.
/// </summary>
public sealed class UnknownCircuitCodeLog
{
    private readonly TutoringDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<UnknownCircuitCodeLog> _logger;

    public UnknownCircuitCodeLog(TutoringDbContext db, IDateTimeProvider clock, ILogger<UnknownCircuitCodeLog> logger)
    {
        _db = db;
        _clock = clock;
        _logger = logger;
    }

    /// <param name="codes">NORMALIZED codes (<c>CircuitErrorCatalogue.Normalize</c>), distinct.</param>
    /// <param name="clientVersion">Already normalized by <see cref="CircuitClientVersion.Normalize"/>, or null.</param>
    public async Task RecordAsync(IReadOnlyList<string> codes, string? clientVersion, CancellationToken cancellationToken)
    {
        if (codes.Count == 0)
            return;

        var now = _clock.UtcNow;
        var version = clientVersion ?? string.Empty;

        try
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

            foreach (var code in codes)
            {
                await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    MERGE Tutoring.UnknownCircuitCodes WITH (HOLDLOCK) AS target
                    USING (SELECT {code} AS Code, {version} AS ClientVersion) AS source
                       ON target.Code = source.Code AND target.ClientVersion = source.ClientVersion
                    WHEN MATCHED THEN UPDATE SET
                        SeenCount  = target.SeenCount + 1,
                        LastSeenAt = {now}
                    WHEN NOT MATCHED THEN INSERT (Code, ClientVersion, FirstSeenAt, LastSeenAt, SeenCount)
                        VALUES (source.Code, source.ClientVersion, {now}, {now}, 1);
                    """, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Unknown circuit codes could not be recorded; the request went on without them.");
        }
    }
}

/// <summary>
/// The app's or simulator's version string, made safe to store and show: trimmed, letters,
/// digits and <c>. _ + -</c> only, at most 50 characters. It is client text, so anything
/// else is stripped rather than trusted.
/// </summary>
public static class CircuitClientVersion
{
    public const int MaxLength = 50;

    private static readonly Regex Unsafe = new(@"[^A-Za-z0-9._+\-]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The safe form, or null when nothing usable was sent.</summary>
    public static string? Normalize(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;

        var safe = Unsafe.Replace(version.Trim(), string.Empty);

        if (safe.Length == 0)
            return null;

        return safe.Length <= MaxLength ? safe : safe[..MaxLength];
    }
}

/// <summary>
/// A circuit-hints request carried codes the catalogue does not know, and they cannot be
/// answered around: either <c>Tutoring:RejectUnknownCircuitCodes</c> is on, or no code at
/// all was known. A 400; the controller adds <see cref="Codes"/> to the body so the app does
/// not have to parse the sentence.
/// </summary>
public sealed class UnknownCircuitCodesException : ArgumentException
{
    public UnknownCircuitCodesException(string message, IReadOnlyList<string> codes)
        : base(message) => Codes = codes;

    /// <summary>The normalized unknown codes.</summary>
    public IReadOnlyList<string> Codes { get; }
}
