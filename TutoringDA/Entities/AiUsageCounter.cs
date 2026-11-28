using System.ComponentModel.DataAnnotations;

namespace TutoringDA.Entities;

/// <summary>
/// One learner's call budget for one AI feature.
///
/// **This is a security control, not an accounting nicety.** Every AI feature is
/// an authenticated endpoint that spends real money on each call and accepts
/// free text. Without a quota, one account — or one stolen token — can run the
/// bill up without limit, and there is no cheaper denial-of-service against a
/// model-backed product than a loop around its most expensive endpoint.
///
/// Two windows, because they stop different things:
///
/// * The **minute** window stops a script. A child cannot type forty questions a
///   minute; something automating the endpoint can.
/// * The **day** window stops sustained abuse that stays under the burst limit.
///
/// One row per (learner, feature): the windows roll over in place, so this table
/// never grows with traffic. A rolling log would be more precise about window
/// edges and would grow without bound; for a per-child budget the bucket is the
/// right trade.
/// </summary>
public class AiUsageCounter
{
    public long Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>Which feature's budget this is — see AiFeatures in TutoringBL.</summary>
    public string Feature { get; set; } = null!;

    /// <summary>Start of the current minute bucket (UTC, truncated to the minute).</summary>
    public DateTime MinuteWindowStartedAt { get; set; }

    public short MinuteCalls { get; set; }

    /// <summary>Start of the current day bucket (UTC midnight).</summary>
    public DateTime DayWindowStartedAt { get; set; }

    public int DayCalls { get; set; }

    /// <summary>Every call ever made. Never reset — capacity planning and cost attribution.</summary>
    public long TotalCalls { get; set; }

    /// <summary>
    /// Times the service refused today because the request was unsafe or out of
    /// scope. Counted WITHOUT the text that caused it: a rising number is the
    /// signal worth acting on, and keeping a transcript of what a child tried to
    /// ask would be a worse liability than the problem it detects.
    /// </summary>
    public int RefusalsToday { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// Makes the read-modify-write of a budget safe: two simultaneous calls cannot
    /// both see the same remaining allowance, because the second loses here and is
    /// retried against the written value.
    /// </summary>
    [Timestamp] public byte[] RowVersion { get; set; } = null!;
}
