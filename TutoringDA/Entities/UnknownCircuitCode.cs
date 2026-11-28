namespace TutoringDA.Entities;

/// <summary>
/// An error code the simulator sent that the catalogue does not know (or has deactivated),
/// counted per client version.
///
/// Unknown codes used to be dropped with an Information log line, which nobody reads: the
/// first sign that the simulator and the catalogue had drifted apart was a learner getting
/// no hint. One row per (code, client version), incremented in place, so the admin sees
/// what is being sent, by which build, how often and since when — and can add it.
///
/// <see cref="Code"/> is the NORMALIZED form ([a-z0-9_], ≤ 40): the raw value is client
/// text and is never stored.
/// </summary>
public class UnknownCircuitCode
{
    public long Id { get; set; }

    public string Code { get; set; } = null!;

    /// <summary>The app's or simulator's version, or an empty string when the request carried none. Max 50.</summary>
    public string ClientVersion { get; set; } = string.Empty;

    public DateTime FirstSeenAt { get; set; }

    public DateTime LastSeenAt { get; set; }

    /// <summary>Requests that carried it. At least 1.</summary>
    public long SeenCount { get; set; }
}
