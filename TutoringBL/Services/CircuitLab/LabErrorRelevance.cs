using Shared.Tutoring;

namespace TutoringBL.Services.CircuitLab;

/// <summary>
/// How much one recent lab error matters right now, 0–100. Pure: no clock, no I/O.
///
/// It replaced a presence rule: ANY circuit error in the last week used to make the daily
/// mission a lab mission, ahead of a knowledge gap — so a switch left open once on Monday
/// decided Tuesday's to Sunday's missions. Now an error has to EARN the mission, and only
/// one scoring at or above <c>Tutoring:LabErrorRelevanceThreshold</c> (default 30) does.
///
/// The score is a product, because each factor is a reason to discount the error and they
/// compound — an old, fixed, low-severity slip should score near zero, not "average":
///
/// <code>
/// score = 100 × severity × recency × status × frequency × closeness
///   severity   High 1.0 · Medium 0.75 · Low 0.5
///   recency    0.5 ^ (age / half-life)                 half-life: Tutoring:LabErrorHalfLifeHours (72)
///   status     unresolved 1.0 · resolved 0.25          resolved = reported or inferred fixed
///   frequency  0.6, 0.8, then 1.0 from the 3rd occurrence in the window
///   closeness  1.0 when it belongs to the lesson or gap they are on now, else 0.8
/// </code>
///
/// What that means at the default threshold of 30, for an error seen today:
/// one unresolved High fault scores 48 (lab); one unresolved Medium 36 (lab); one
/// unresolved Low 24 (no lab — unless it is on their current lesson, 30, or happened
/// twice, 32); any fault already fixed at most 25 (no lab). A single unresolved High
/// fault stops winning after about two days.
/// </summary>
public static class LabErrorRelevance
{
    public const double ResolvedFactor = 0.25;
    public const double UnrelatedFactor = 0.8;

    public static int Score(LabErrorSignals signals, DateTime now, TimeSpan halfLife)
    {
        ArgumentNullException.ThrowIfNull(signals);

        var score = 100.0
            * SeverityWeight(signals.Severity)
            * Recency(now - signals.LastSeenAt, halfLife)
            * (signals.Unresolved ? 1.0 : ResolvedFactor)
            * Frequency(signals.Occurrences)
            * (signals.RelatedToCurrentWork ? 1.0 : UnrelatedFactor);

        return (int)Math.Clamp(Math.Round(score, MidpointRounding.AwayFromZero), 0, 100);
    }

    public static double SeverityWeight(string? severity) => CircuitErrorSeverities.Normalize(severity) switch
    {
        CircuitErrorSeverities.High => 1.0,
        CircuitErrorSeverities.Medium => 0.75,
        _ => 0.5
    };

    /// <summary>Halves every <paramref name="halfLife"/>. A timestamp in the future (clock skew) counts as now.</summary>
    public static double Recency(TimeSpan age, TimeSpan halfLife)
    {
        if (age <= TimeSpan.Zero)
            return 1.0;

        var halves = age.TotalHours / Math.Max(1.0, halfLife.TotalHours);
        return Math.Pow(0.5, halves);
    }

    /// <summary>Once is a slip, twice is a pattern, three times is the thing to work on.</summary>
    public static double Frequency(int occurrences) =>
        occurrences <= 1 ? 0.6 : Math.Min(1.0, 0.6 + 0.2 * (occurrences - 1));

    /// <summary>
    /// Whether an error belongs to what the learner is working on now: its catalogue concept
    /// or one of the concepts it was hit under matches their current lesson title or their
    /// weakest gap (loosely: equal keys, or the concept contained in the title).
    /// </summary>
    public static bool IsRelatedToCurrentWork(
        string? catalogueConcept,
        IEnumerable<string?> attemptConcepts,
        string? currentLesson,
        string? knowledgeGap)
    {
        var targets = new[] { CircuitConceptResolver.Key(currentLesson), CircuitConceptResolver.Key(knowledgeGap) }
            .Where(t => t is not null)
            .Cast<string>()
            .ToList();

        if (targets.Count == 0)
            return false;

        var concepts = attemptConcepts.Prepend(catalogueConcept)
            .Select(CircuitConceptResolver.Key)
            .Where(c => c is not null)
            .Cast<string>()
            .Distinct(StringComparer.Ordinal);

        return concepts.Any(c => targets.Any(t => t == c || t.Contains(c, StringComparison.Ordinal)));
    }
}

/// <param name="Severity">Low | Medium | High.</param>
/// <param name="Occurrences">Attempts that reported it within the lab-error window.</param>
/// <param name="LastSeenAt">The latest of those attempts (UTC).</param>
/// <param name="Unresolved">The latest occurrence is neither reported nor inferred fixed.</param>
/// <param name="RelatedToCurrentWork">See <see cref="LabErrorRelevance.IsRelatedToCurrentWork"/>.</param>
public sealed record LabErrorSignals(
    string Severity,
    int Occurrences,
    DateTime LastSeenAt,
    bool Unresolved,
    bool RelatedToCurrentWork);
