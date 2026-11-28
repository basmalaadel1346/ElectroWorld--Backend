using System.Text.RegularExpressions;
using Shared.Tutoring;

namespace TutoringBL.Services.CircuitLab;

/// <summary>
/// Decides what concept a circuit attempt was about — from server knowledge, never from the
/// client's words alone.
///
/// <c>concept</c> on the circuit-hints request was client free text that went straight into
/// the prompt ("What they were building: …") and into the stored attempt. A string the app
/// controls is not something a model should read as fact, and a free-text column cannot be
/// grouped into "the most problematic concepts". So the request's concept is only ACCEPTED
/// when the server already knows it:
///
/// 1. it is a catalogue concept ("polarity", matched loosely) — the catalogue's spelling is used;
/// 2. it is the title of the learner's current lesson — the stored title is used;
/// 3. otherwise it is REPLACED by the concept of the most severe reported fault (the first
///    one reported, on a tie).
///
/// <b>Replace, not reject.</b> A 400 here would cost a child their hint because the app named
/// the circuit "my LED" instead of "polarity". The faults are the trustworthy part of the
/// request, and they already say what the circuit was about. The response reports which
/// way it went (<c>conceptSource</c>), so the app can see when it is being overridden.
/// </summary>
public static class CircuitConceptResolver
{
    /// <summary>Max length of a concept on the wire and in <c>CircuitAttempts.Concept</c>.</summary>
    public const int MaxConceptLength = 100;

    private static readonly Regex Separators = new(@"[\s_\-]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ResolvedCircuitConcept Resolve(
        string? requested,
        IReadOnlyList<CircuitErrorDefinition> faults,
        CircuitCatalogueSnapshot catalogue,
        string? currentLessonTitle)
    {
        ArgumentNullException.ThrowIfNull(faults);
        ArgumentNullException.ThrowIfNull(catalogue);

        if (catalogue.FindConcept(requested) is { } known)
            return new ResolvedCircuitConcept(Clip(known), CircuitConceptSources.Catalogue);

        if (Key(requested) is { } requestedKey
            && Key(currentLessonTitle) is { } lessonKey
            && requestedKey == lessonKey)
            return new ResolvedCircuitConcept(Clip(currentLessonTitle!.Trim()), CircuitConceptSources.Lesson);

        return new ResolvedCircuitConcept(Clip(Derive(faults)), CircuitConceptSources.Derived);
    }

    /// <summary>
    /// The concept of the most severe fault, the first reported on a tie. Severity first,
    /// because the fault that would burn a part is the one the attempt is "about" from a
    /// teaching point of view, whatever order the simulator listed them in.
    /// </summary>
    public static string Derive(IReadOnlyList<CircuitErrorDefinition> faults)
    {
        CircuitErrorDefinition? best = null;

        foreach (var fault in faults)
            if (best is null || CircuitErrorSeverities.Rank(fault.Severity) > CircuitErrorSeverities.Rank(best.Severity))
                best = fault;

        return string.IsNullOrWhiteSpace(best?.Concept) ? "circuit" : best.Concept.Trim();
    }

    /// <summary>
    /// The comparison key: trimmed, lower-cased, with runs of spaces, '_' and '-' read as one
    /// space. So "Closed_Loop" and "closed  loop" are the same concept. Null for blank.
    /// </summary>
    public static string? Key(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var key = Separators.Replace(value.Trim().ToLowerInvariant(), " ").Trim();
        return key.Length == 0 ? null : key;
    }

    private static string Clip(string value) =>
        value.Length <= MaxConceptLength ? value : value[..MaxConceptLength].TrimEnd();
}

/// <param name="Concept">What the prompt reads and the attempt stores.</param>
/// <param name="Source">See <see cref="CircuitConceptSources"/>.</param>
public sealed record ResolvedCircuitConcept(string Concept, string Source);

/// <summary>Where a circuit attempt's concept came from. Returned to the app as <c>conceptSource</c>.</summary>
public static class CircuitConceptSources
{
    /// <summary>The request's concept matched a catalogue concept.</summary>
    public const string Catalogue = "catalogue";

    /// <summary>The request's concept matched the learner's current lesson title.</summary>
    public const string Lesson = "lesson";

    /// <summary>The request's concept was blank or unknown, so the faults decided it.</summary>
    public const string Derived = "derived";
}
