namespace TutoringDA.Entities;

/// <summary>
/// What the AI cost on one day, for one provider, feature and model.
///
/// Before this table, "what did the tutor cost last week" was a log-grep: token
/// counts were logged once at Debug and discarded. One row per
/// (day, provider, feature, model) holds running totals, incremented in place, so the
/// table grows with the number of DISTINCT features and models — a few dozen rows a
/// day — not with traffic.
///
/// <b>Deliberately no learner id.</b> The direct clients only ever see a pseudonym, and
/// a per-learner cost table would be a per-child profile of how much help each one
/// needed. Per feature answers the operational question and nothing more.
///
/// For the FastAPI path only <see cref="Calls"/> is meaningful: the service reports no
/// model and no tokens. Its rows show volume — which is what reveals a failover quietly
/// moving all the traffic onto the paid path.
/// </summary>
public class AiSpend
{
    public long Id { get; set; }

    /// <summary>The UTC day the calls were made.</summary>
    public DateOnly SpendDate { get; set; }

    /// <summary>FastApi | Direct.</summary>
    public string Provider { get; set; } = null!;

    /// <summary>tutor, conversation, circuit-hints, Hints, Hint, EssayEvaluation …</summary>
    public string Feature { get; set; } = null!;

    /// <summary>The Claude model id, or "FastApi" for the external service.</summary>
    public string Model { get; set; } = null!;

    public long Calls { get; set; }

    /// <summary>Calls the model's safety classifier declined. Billed like any other.</summary>
    public long Refusals { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long CacheReadTokens { get; set; }

    public long CacheWriteTokens { get; set; }

    public DateTime UpdatedAt { get; set; }
}
