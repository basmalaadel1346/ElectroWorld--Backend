namespace TutoringDA.Entities;

/// <summary>
/// One fault of one circuit attempt, and whether it was fixed.
///
/// A row per fault rather than a comma-separated list on the attempt, because the two
/// questions the lab now has to answer are per fault: "did the hint work" (was THIS code
/// resolved, and by whom) and "what keeps going wrong" (counts by code, by learner and by
/// day). <see cref="UserId"/> and <see cref="CreatedAt"/> are copied from the attempt on
/// purpose: every analytics query filters on a date range and groups by code or learner,
/// and with them here each one is a seek on this table's own indexes instead of a join.
/// They never change after the insert.
/// </summary>
public class CircuitAttemptError
{
    public long Id { get; set; }

    public long CircuitAttemptId { get; set; }

    /// <summary>Copied from the attempt (see the class summary).</summary>
    public Guid UserId { get; set; }

    /// <summary>A catalogue code (FK to <c>Tutoring.CircuitErrorTypes</c>).</summary>
    public string Code { get; set; } = null!;

    /// <summary>1-based order in which the simulator reported it.</summary>
    public short Position { get; set; }

    public bool Resolved { get; set; }

    public DateTime? ResolvedAt { get; set; }

    /// <summary>Learner (reported fixed through the outcome endpoint) | Inferred (a later attempt showed it gone). Null while unresolved.</summary>
    public string? ResolvedBy { get; set; }

    /// <summary>Whether hints were produced for the attempt this fault was part of — what "did the hint work" is measured against.</summary>
    public bool HintGiven { get; set; }

    /// <summary>Copied from the attempt (see the class summary).</summary>
    public DateTime CreatedAt { get; set; }

    public CircuitAttempt CircuitAttempt { get; set; } = null!;
}
