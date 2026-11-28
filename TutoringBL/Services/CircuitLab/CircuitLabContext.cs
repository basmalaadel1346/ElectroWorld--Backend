using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;

namespace TutoringBL.Services.CircuitLab;

/// <summary>
/// Everything the server knows about a learner's recent lab work, in ONE object.
///
/// Before this, the circuit-hints request and the recommendation context were each filled
/// from their own read, and the direct path's prompt received facts (seen before) that the
/// FastAPI path never got. Now both endpoints build this once and fill every outbound field
/// from it — <c>previously_seen_codes</c>, <c>unresolved_codes</c>, <c>lab_errors</c>,
/// <c>lab_error_details</c> — so both paths are told the same thing.
///
/// Each entry is one catalogue code, aggregated over the learner's attempts within
/// <c>Tutoring:LabErrorWindowDays</c> and scored by <see cref="LabErrorRelevance"/>.
/// Codes no longer active in the catalogue are left out: the lab cannot send a learner to
/// practise a fault the simulator no longer reports.
/// </summary>
public sealed class CircuitLabContext
{
    private CircuitLabContext(IReadOnlyList<LabErrorInsight> errors, int threshold)
    {
        Errors = errors;
        Threshold = threshold;
        Relevant = errors.Where(e => e.Score >= threshold).ToList();
    }

    public static CircuitLabContext Empty { get; } = new([], 100);

    /// <summary>Every recent error, most relevant first (then most recent, then by code).</summary>
    public IReadOnlyList<LabErrorInsight> Errors { get; }

    /// <summary>The errors at or above <see cref="Threshold"/>, most relevant first.</summary>
    public IReadOnlyList<LabErrorInsight> Relevant { get; }

    /// <summary><c>Tutoring:LabErrorRelevanceThreshold</c> when this was built.</summary>
    public int Threshold { get; }

    /// <summary>The fault a lab mission should target: the most relevant one, or null when none earns a mission.</summary>
    public LabErrorInsight? Target => Relevant.Count > 0 ? Relevant[0] : null;

    public LabErrorInsight? Find(string code) =>
        Errors.FirstOrDefault(e => string.Equals(e.Error.Code, code, StringComparison.Ordinal));

    /// <summary>
    /// Aggregates raw occurrences into scored insights. Pure: everything it depends on is a
    /// parameter, which is what lets the scoring be tested without a database.
    /// </summary>
    public static CircuitLabContext Build(
        IEnumerable<LabErrorOccurrence> history,
        CircuitCatalogueSnapshot catalogue,
        DateTime now,
        string? currentLesson,
        string? knowledgeGap,
        int threshold,
        TimeSpan halfLife)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(catalogue);

        var insights = new List<LabErrorInsight>();

        foreach (var group in history.GroupBy(o => o.Code, StringComparer.Ordinal))
        {
            if (catalogue.Find(group.Key) is not { } error)
                continue;

            var occurrences = group
                .OrderByDescending(o => o.CreatedAt)
                .ThenByDescending(o => o.AttemptId)
                .ToList();

            var latest = occurrences[0];

            var related = LabErrorRelevance.IsRelatedToCurrentWork(
                error.Concept, occurrences.Select(o => o.AttemptConcept), currentLesson, knowledgeGap);

            var signals = new LabErrorSignals(
                error.Severity,
                occurrences.Select(o => o.AttemptId).Distinct().Count(),
                latest.CreatedAt,
                Unresolved: !latest.Resolved,
                related);

            insights.Add(new LabErrorInsight(
                error,
                signals.Occurrences,
                FirstSeenAt: occurrences[^1].CreatedAt,
                LastSeenAt: latest.CreatedAt,
                LatestAttemptId: latest.AttemptId,
                Unresolved: signals.Unresolved,
                RelatedToCurrentWork: related,
                HoursSinceLastSeen: (int)Math.Max(0, Math.Floor((now - latest.CreatedAt).TotalHours)),
                Score: LabErrorRelevance.Score(signals, now, halfLife)));
        }

        var ordered = insights
            .OrderByDescending(i => i.Score)
            .ThenByDescending(i => i.LastSeenAt)
            .ThenBy(i => i.Error.Code, StringComparer.Ordinal)
            .ToList();

        return new CircuitLabContext(ordered, threshold);
    }

    /// <summary><c>lab_error_details</c> on the wire: the first 20, or null when there are none.</summary>
    public IReadOnlyList<AiLabError>? ToWireDetails(int max = 20) =>
        Errors.Count == 0
            ? null
            : Errors.Take(max).Select(e => new AiLabError
            {
                Code = e.Error.Code,
                Concept = AiPayloadLimits.Text(e.Error.Concept, 100),
                Severity = e.Error.Severity,
                Occurrences = e.Occurrences,
                HoursSinceLastSeen = e.HoursSinceLastSeen,
                Unresolved = e.Unresolved,
                Relevance = e.Score
            }).ToList();
}

/// <summary>One fault of one recent attempt, as read from <c>Tutoring.CircuitAttemptErrors</c>.</summary>
public sealed record LabErrorOccurrence(long AttemptId, string AttemptConcept, string Code, DateTime CreatedAt, bool Resolved);

/// <summary>One catalogue code in a learner's recent lab work, aggregated and scored.</summary>
public sealed record LabErrorInsight(
    CircuitErrorDefinition Error,
    int Occurrences,
    DateTime FirstSeenAt,
    DateTime LastSeenAt,
    long LatestAttemptId,
    bool Unresolved,
    bool RelatedToCurrentWork,
    int HoursSinceLastSeen,
    int Score);

/// <summary>Builds <see cref="CircuitLabContext"/> for one learner. Never throws for a read failure.</summary>
public sealed class CircuitLabContextBuilder
{
    private readonly CircuitAttemptLog _attempts;
    private readonly CircuitCatalogueCache _catalogue;
    private readonly IDateTimeProvider _clock;
    private readonly TutoringSettings _settings;

    public CircuitLabContextBuilder(
        CircuitAttemptLog attempts,
        CircuitCatalogueCache catalogue,
        IDateTimeProvider clock,
        IOptions<TutoringSettings> settings)
    {
        _attempts = attempts;
        _catalogue = catalogue;
        _clock = clock;
        _settings = settings.Value;
    }

    /// <param name="currentLesson">The lesson they are on, for the closeness factor. Null when unknown.</param>
    /// <param name="knowledgeGap">Their weakest gap, for the closeness factor. Null when unknown.</param>
    public async Task<CircuitLabContext> BuildAsync(
        Guid userId, string? currentLesson, string? knowledgeGap, CancellationToken cancellationToken = default)
    {
        var history = await _attempts.GetHistoryAsync(userId, cancellationToken);

        if (history.Count == 0)
            return CircuitLabContext.Empty;

        var catalogue = await _catalogue.GetAsync(cancellationToken);

        return CircuitLabContext.Build(
            history,
            catalogue,
            _clock.UtcNow,
            currentLesson,
            knowledgeGap,
            _settings.EffectiveLabErrorRelevanceThreshold,
            _settings.LabErrorHalfLife);
    }
}
