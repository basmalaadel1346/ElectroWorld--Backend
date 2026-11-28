namespace TutoringDA.Entities;

/// <summary>
/// One failed circuit a learner asked for hints about.
///
/// The circuit-hints endpoint used to receive the simulator's error codes and store
/// nothing, so the two rules that read a learner's lab history were dead code: the home
/// screen's "a lab error sends today's mission back to the lab", and the tutor's chance
/// to say "you've hit this one before". This row is what feeds both.
///
/// The faults themselves are child rows (<see cref="CircuitAttemptError"/>, migration 015).
/// They used to be a comma-separated <c>ErrorCodes</c> column, which was enough for "what
/// went wrong last time" but could not say which fault was later fixed, and could not be
/// counted or filtered by code without splitting strings in every query.
///
/// It holds catalogue codes and a server-validated concept only — never the client's
/// free-text message and never anything the child typed — so it is activity data, not a
/// transcript. It is still per-child, which is why it has a retention period of its own
/// (<c>Tutoring:CircuitAttemptRetentionDays</c>).
/// </summary>
public class CircuitAttempt
{
    public long Id { get; set; }

    /// <summary>Cross-module, no FK — the convention every user reference here follows.</summary>
    public Guid UserId { get; set; }

    /// <summary>
    /// What they were building: a catalogue concept, their current lesson's title, or the
    /// concept derived from the reported faults — never the client's raw text (since 015;
    /// rows from before keep what the app sent). Max 100.
    /// </summary>
    public string Concept { get; set; } = null!;

    /// <summary>Whether the AI produced hints for it. False for a refused or failed call.</summary>
    public bool HintsGiven { get; set; }

    /// <summary>The app's or simulator's version, when the request carried one. Max 50.</summary>
    public string? ClientVersion { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>The faults reported, in the order reported. At least one.</summary>
    public ICollection<CircuitAttemptError> Errors { get; set; } = new List<CircuitAttemptError>();
}
