namespace TutoringDA.Entities;

/// <summary>
/// One entry of the circuit-fault catalogue, managed by the Platform admin.
///
/// The catalogue used to be a hard-coded list, so a fault the simulator started reporting
/// needed a backend release before any learner could get a hint about it. It is a table
/// now (migration 015), seeded with the 14 original entries word for word; the hard-coded
/// list (<c>Shared.Tutoring.CircuitErrorCatalogue</c>) is only the seed and the fallback
/// when this table cannot be read.
///
/// Every text column here is prompt text or child-facing text written by an admin — the
/// only words about a fault that ever reach a model.
/// </summary>
public class CircuitErrorType
{
    /// <summary>Primary key. Lower-case identifier ([a-z0-9_], ≤ 40), the value the simulator sends.</summary>
    public string Code { get; set; } = null!;

    /// <summary>English description the model reads. Max 500.</summary>
    public string ModelDescription { get; set; } = null!;

    /// <summary>Child-readable label, Arabic. Max 200.</summary>
    public string LabelAr { get; set; } = null!;

    /// <summary>Child-readable label, English. Max 200.</summary>
    public string LabelEn { get; set; } = null!;

    /// <summary>The concept the fault exercises ("polarity"). Max 100.</summary>
    public string Concept { get; set; } = null!;

    /// <summary>Low | Medium | High (CK_CircuitErrorTypes_Severity).</summary>
    public string Severity { get; set; } = null!;

    /// <summary>
    /// False hides it from the simulator and from hints. A code that attempts reference is
    /// deactivated rather than deleted, so history keeps meaning what it meant.
    /// </summary>
    public bool IsActive { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
