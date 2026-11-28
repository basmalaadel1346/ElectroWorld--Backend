using System.Text.RegularExpressions;

namespace Shared.Tutoring;

/// <summary>
/// The SEED and FALLBACK of the circuit-fault catalogue — no longer the live list.
///
/// <b>Why a catalogue.</b> <c>POST /api/tutoring/circuit-hints</c> used to accept any
/// <c>code</c> and any <c>message</c> from the client and relay both verbatim into the
/// prompt — unvalidated free text on a path whose output is shown to a child. Now a code
/// must be one the server knows, and the description the model reads is the catalogue's
/// own. The client's <c>message</c> is accepted for backwards compatibility and never
/// forwarded.
///
/// <b>Why this class is only the seed now.</b> Adding a code used to need a code change and
/// a deploy, while the simulator could start sending it at any time. The live catalogue is
/// the admin-managed table <c>Tutoring.CircuitErrorTypes</c> (migration 015), read through
/// an in-memory cache (<c>TutoringBL.Services.CircuitLab.CircuitCatalogueCache</c>). These
/// 14 entries are what migration 015 seeds — word for word, which a test pins — and what
/// the cache serves when the table cannot be read, so a database hiccup costs the learner
/// an admin's latest edit, never their hint.
/// </summary>
public static class CircuitErrorCatalogue
{
    /// <summary>Longest code accepted — the codes are identifiers, not sentences.</summary>
    public const int MaxCodeLength = 40;

    private static readonly Regex NonIdentifier = new("[^a-z0-9_]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static readonly IReadOnlyList<CircuitErrorDefinition> All =
    [
        new("open_circuit",
            "The circuit is not a closed loop, so no current can flow.",
            "الدائرة مفتوحة، التيار مش لاقي طريق يكمّل فيه",
            "The circuit isn't closed, so current can't flow.",
            "closed loop", CircuitErrorSeverities.Medium),
        new("short_circuit",
            "Current takes a path with almost no resistance and bypasses the load.",
            "فيه قصر في الدائرة: التيار بياخد طريق مختصر من غير ما يعدّي على الحِمل",
            "There's a short circuit: current skips the load.",
            "short circuit", CircuitErrorSeverities.High),
        new("reversed_polarity",
            "A polarised part (LED, diode, electrolytic capacitor, battery) is connected the wrong way round.",
            "فيه قطعة متوصّلة بالعكس (الموجب مكان السالب)",
            "A part is connected the wrong way round.",
            "polarity", CircuitErrorSeverities.Medium),
        new("missing_resistor",
            "An LED or similar part has no current-limiting resistor in series.",
            "اللمبة (LED) محتاجة مقاومة معاها عشان ما تتحرقش",
            "The LED needs a resistor in series.",
            "current limiting", CircuitErrorSeverities.High),
        new("missing_power_source",
            "There is no battery or power source in the circuit.",
            "الدائرة مافيهاش بطارية أو مصدر كهربا",
            "The circuit has no power source.",
            "power source", CircuitErrorSeverities.Low),
        new("unconnected_terminal",
            "A component has a terminal or pin that is not connected to anything.",
            "فيه طرف في قطعة مش متوصّل بحاجة",
            "A component has a loose terminal.",
            "connections", CircuitErrorSeverities.Low),
        new("switch_open",
            "The switch is in the off position, so the loop is broken there.",
            "المفتاح مقفول (مفصول)، فالدائرة مقطوعة عنده",
            "The switch is off.",
            "switches", CircuitErrorSeverities.Low),
        new("overcurrent",
            "More current flows through a part than it can safely carry.",
            "التيار اللي بيعدّي في قطعة أكبر من اللي تستحمله",
            "Too much current through a part.",
            "current", CircuitErrorSeverities.High),
        new("overvoltage",
            "A part receives a higher voltage than it is rated for.",
            "قطعة واخدة جهد (فولت) أعلى من المسموح ليها",
            "A part gets too much voltage.",
            "voltage", CircuitErrorSeverities.High),
        new("wrong_component",
            "A different component was used where the design needs another one.",
            "القطعة دي مش هي المطلوبة في المكان ده",
            "The wrong component is in this place.",
            "components", CircuitErrorSeverities.Medium),
        new("wrong_resistor_value",
            "A resistor's value is far from what the circuit needs.",
            "قيمة المقاومة بعيدة عن المطلوب",
            "The resistor value is off.",
            "resistance", CircuitErrorSeverities.Medium),
        new("series_parallel_mismatch",
            "Parts that should be in series are in parallel, or the reverse.",
            "قطع متوصّلة توالي وهي المفروض توازي، أو العكس",
            "Series and parallel are mixed up.",
            "series and parallel", CircuitErrorSeverities.Medium),
        new("battery_empty",
            "The simulated battery is flat, so it supplies no voltage.",
            "البطارية فاضية في المحاكاة",
            "The battery is empty.",
            "power source", CircuitErrorSeverities.Low),
        new("ground_missing",
            "The circuit has no common ground or return path to the source's negative.",
            "مافيش رجوع للسالب (الأرضي) في الدائرة",
            "There's no return path to negative.",
            "ground", CircuitErrorSeverities.Medium),
    ];

    private static readonly Dictionary<string, CircuitErrorDefinition> ByCode =
        All.ToDictionary(e => e.Code, StringComparer.Ordinal);

    /// <summary>
    /// The canonical spelling of a code: lower case, words joined by underscores, so
    /// "Reversed-Polarity" and "REVERSED_POLARITY" both match. Null for a blank one.
    /// </summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;

        var normalized = NonIdentifier.Replace(code.Trim().ToLowerInvariant(), "_").Trim('_');

        if (normalized.Length == 0)
            return null;

        return normalized.Length <= MaxCodeLength ? normalized : normalized[..MaxCodeLength];
    }

    /// <summary>
    /// The SEED entry for a code in any spelling, or null. Runtime lookups go through the
    /// live catalogue (the cache), which an admin may have changed since this was written.
    /// </summary>
    public static CircuitErrorDefinition? Find(string? code) =>
        Normalize(code) is { } normalized && ByCode.TryGetValue(normalized, out var entry) ? entry : null;
}

/// <param name="Code">The stable identifier the simulator sends.</param>
/// <param name="ModelDescription">What the model is told the fault is. English: it is prompt text.</param>
/// <param name="LabelAr">What the app may show a child, in Arabic.</param>
/// <param name="LabelEn">The same, in English.</param>
/// <param name="Concept">
/// The idea the fault exercises ("polarity", "closed loop"). It is the server's vocabulary
/// for what a circuit was about: a client's <c>concept</c> is checked against these, and the
/// lab mission targets one.
/// </param>
/// <param name="Severity">See <see cref="CircuitErrorSeverities"/>. Weighs the fault in the lab-error relevance score.</param>
public sealed record CircuitErrorDefinition(
    string Code,
    string ModelDescription,
    string LabelAr,
    string LabelEn,
    string Concept,
    string Severity)
{
    /// <summary>The child-readable label in the response language.</summary>
    public string Label(bool english) => english ? LabelEn : LabelAr;
}

/// <summary>
/// How much a fault matters, mirrored by <c>CK_CircuitErrorTypes_Severity</c>.
/// High: it would damage a part (or worse) in a real circuit. Medium: the circuit is wrong
/// in a way that teaches a core idea. Low: a slip that stops the circuit but harms nothing.
/// </summary>
public static class CircuitErrorSeverities
{
    public const string Low = "Low";
    public const string Medium = "Medium";
    public const string High = "High";

    public static readonly IReadOnlyList<string> All = [Low, Medium, High];

    /// <summary>The canonical spelling, whatever the casing, or null when it is not one of the three.</summary>
    public static string? Normalize(string? severity) =>
        All.FirstOrDefault(s => string.Equals(s, severity?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Higher first: High 3, Medium 2, Low 1, anything else 0.</summary>
    public static int Rank(string? severity) => Normalize(severity) switch
    {
        High => 3,
        Medium => 2,
        Low => 1,
        _ => 0
    };
}
