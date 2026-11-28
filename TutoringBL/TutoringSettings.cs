namespace TutoringBL;

/// <summary>
/// Bound from the "Tutoring" configuration section. Optional: every value has a
/// code default and a clamp, so a misconfiguration cannot remove a limit.
///
/// The quotas are the important ones. They are the only thing standing between an
/// authenticated account and an unbounded bill, so their clamps have a floor as
/// well as a ceiling: setting them to zero must not mean "unlimited".
/// </summary>
public sealed class TutoringSettings
{
    public const string SectionName = "Tutoring";

    /// <summary>
    /// AI calls one learner may make per feature per minute. Sized for a person,
    /// not a script: a child cannot ask six real questions in a minute, so anything
    /// that can is not a child.
    /// </summary>
    public int CallsPerMinute { get; set; } = 6;

    /// <summary>
    /// AI calls one learner may make per feature per day. Generous for genuine use
    /// — a long tutoring session is dozens of turns — and still a hard ceiling on
    /// what a single compromised token can spend.
    /// </summary>
    public int CallsPerDay { get; set; } = 200;

    /// <summary>
    /// Turns a single tutoring dialogue may run to. The AI service has NO built-in
    /// stop and accepts turn numbers up to 10, so without this a dialogue would run
    /// until the child closed the app — at one model call per turn.
    /// </summary>
    public int MaxConversationTurns { get; set; } = 10;

    /// <summary>
    /// How long a dialogue may sit untouched before it is treated as abandoned and
    /// stops blocking a new one. A child who closes the app mid-lesson should not
    /// find themselves locked out of tutoring tomorrow.
    /// </summary>
    public int ConversationIdleTimeoutMinutes { get; set; } = 120;

    /// <summary>
    /// Refusals per learner per day past which tutoring is closed for the rest of
    /// the day. A child who trips the safety filter once is exploring; one who
    /// trips it thirty times is testing it, and the answer is to stop answering
    /// rather than to keep paying for refusals.
    /// </summary>
    public int MaxRefusalsPerDay { get; set; } = 25;

    /// <summary>
    /// Recent finished lessons sent as history. The service reads the last 5 of the
    /// tutor endpoint's list and the conversation endpoint accepts only 5, so more
    /// than this is payload nobody looks at.
    /// </summary>
    public int LessonHistoryItems { get; set; } = 5;

    /// <summary>Topics sent as previous mistakes.</summary>
    public int MistakeItems { get; set; } = 5;

    /// <summary>
    /// Recent answers sent as learning signals to the recommendation endpoints.
    /// They are what a gap is derived from when none is supplied, and the field
    /// allows up to 500 — but a payload that large for a rule-based endpoint is
    /// bandwidth, not insight.
    /// </summary>
    public int SignalItems { get; set; } = 40;

    /// <summary>
    /// Days a FINISHED or ABANDONED tutoring dialogue is kept before its transcript is
    /// deleted, turns and all. <c>TutorConversationTurns.ChildAnswer</c> is the only
    /// place this database stores a child's free text, and nothing needs a finished
    /// dialogue for long. 0 = never purge (a deliberate choice, logged at start-up).
    /// An active dialogue is never purged, whatever its age.
    /// </summary>
    public int TranscriptRetentionDays { get; set; } = 90;

    /// <summary>
    /// Days a circuit attempt (catalogue error codes, no free text) is kept, its fault rows
    /// with it. Longer than transcripts because it is activity data, not words; still
    /// bounded because it is per child. Unknown-code counters not seen for as long are
    /// purged too. 0 = never purge.
    /// </summary>
    public int CircuitAttemptRetentionDays { get; set; } = 180;

    /// <summary>How often the retention sweep runs.</summary>
    public int RetentionSweepIntervalMinutes { get; set; } = 360;

    /// <summary>
    /// Rows deleted per statement. Small batches keep each delete's locks short, so a
    /// sweep never blocks a child's live dialogue.
    /// </summary>
    public int RetentionBatchSize { get; set; } = 1_000;

    /// <summary>
    /// How often accumulated AI spend is written to <c>Tutoring.AiSpend</c>. Spend is
    /// aggregated in memory between flushes, so this is also the most a crash can lose.
    /// </summary>
    public int AiSpendFlushSeconds { get; set; } = 60;

    /// <summary>
    /// How far back a circuit error still counts as a "recent lab error": the history the
    /// lab relevance score, "seen before" and "still unresolved" are computed from. Inside
    /// the window, <see cref="LabErrorRelevanceThreshold"/> decides whether an error earns
    /// the daily mission; outside it, an error no longer counts at all.
    /// </summary>
    public int LabErrorWindowDays { get; set; } = 7;

    /// <summary>Recent games and practice sessions sent as history to the recommendation endpoints.</summary>
    public int RecentGameItems { get; set; } = 10;

    /// <summary>
    /// The relevance score (0–100) a recent lab error must reach to send the daily mission
    /// back to the lab, ahead of a knowledge gap or a challenge. The score weighs
    /// frequency, recency, severity, whether it is still unresolved, and whether it belongs
    /// to the lesson the learner is on (<c>LabErrorRelevance</c>). It replaced "any lab
    /// error at all", which let one forgotten switch take over a week of missions.
    /// </summary>
    public int LabErrorRelevanceThreshold { get; set; } = 30;

    /// <summary>
    /// How fast a lab error stops mattering: its recency weight halves every this many
    /// hours. With 72, an error from yesterday keeps ~80 % of its weight and one from a
    /// week ago ~20 %.
    /// </summary>
    public int LabErrorHalfLifeHours { get; set; } = 72;

    /// <summary>
    /// How long after an attempt a later attempt by the same learner, on the same concept,
    /// that no longer reports a fault marks that fault "resolved (inferred)". Bounded,
    /// because a circuit built a month later on the same concept says little about
    /// whether this one was fixed.
    /// </summary>
    public int CircuitResolutionWindowHours { get; set; } = 48;

    /// <summary>
    /// What to do with a circuit-hints request that carries codes the catalogue does not
    /// know. False (default): answer for the known codes and list the rest in
    /// <c>unknownCodes</c>. True: 400 listing them — for a staging simulator that must
    /// never drift from the catalogue unnoticed. Either way they are counted for the admin.
    /// </summary>
    public bool RejectUnknownCircuitCodes { get; set; }

    /// <summary>
    /// Seconds the in-memory circuit catalogue is trusted before it is re-read. An admin
    /// edit invalidates it at once on the instance that made it; this bounds how long the
    /// OTHER instances keep serving the old list.
    /// </summary>
    public int CircuitCatalogueCacheSeconds { get; set; } = 300;

    /// <summary>
    /// USD per million tokens, per model, for the spend report's estimate. Keyed by model
    /// id; a model with no entry is reported with tokens but no cost rather than a
    /// guessed one. Prices change — verify them against the provider's price list and
    /// override here (<c>Tutoring:AiPrices:claude-opus-5-5:InputPerMillion</c>…).
    /// </summary>
    public Dictionary<string, AiModelPrice> AiPrices { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        // Free paths, priced at exactly zero rather than left out. A missing entry means
        // "unknown cost" (null), and mixing unknowns into a total made the total silently
        // partial; a zero is a known cost that sums correctly.
        ["FastApi"] = new(),
        ["gemini-3.8-flash"] = new(),
        ["gemini-3.5-flash"] = new(),
        ["gemini-3.5-flash-lite"] = new(),

        ["claude-opus-5-5"] = new() { InputPerMillion = 4m, OutputPerMillion = 20m, CacheReadPerMillion = 0.20m, CacheWritePerMillion = 5m },
        ["claude-opus-5"] = new() { InputPerMillion = 5m, OutputPerMillion = 25m, CacheReadPerMillion = 0.50m, CacheWritePerMillion = 6.25m },
        ["claude-sonnet-5-5"] = new() { InputPerMillion = 2m, OutputPerMillion = 10m, CacheReadPerMillion = 0.20m, CacheWritePerMillion = 2.50m },
        ["claude-haiku-4-5"] = new() { InputPerMillion = 1m, OutputPerMillion = 5m, CacheReadPerMillion = 0.10m, CacheWritePerMillion = 1.25m }
    };

    /// <summary>
    /// Providers whose calls cost the platform nothing whatever the model — a learner's
    /// own key (Pro mode) is billed to the learner. Their rows are reported at $0 even
    /// when the model has a price above.
    /// </summary>
    // Null until configured: the configuration binder appends to a pre-filled list, so a
    // default written here could never be removed by a settings file.
    public List<string>? ZeroCostProviders { get; set; }

    public static IReadOnlyList<string> DefaultZeroCostProviders { get; } = ["UserKey"];

    /// <summary>The configured list, or the default when <c>Tutoring:ZeroCostProviders</c> is absent.</summary>
    public IReadOnlyList<string> EffectiveZeroCostProviders => ZeroCostProviders ?? DefaultZeroCostProviders;

    /// <summary>
    /// How many whole months of DAILY spend rows are kept. Older months are rolled up into
    /// one row per (month, provider, feature, model) in <c>Tutoring.AiSpendMonthly</c> and
    /// their daily rows deleted, so the table stops growing while the history stays. 0
    /// keeps daily rows forever.
    /// </summary>
    public int AiSpendDailyRetentionMonths { get; set; } = 6;

    public int EffectiveAiSpendDailyRetentionMonths =>
        AiSpendDailyRetentionMonths <= 0 ? 0 : Math.Clamp(AiSpendDailyRetentionMonths, 4, 120);

    public int EffectiveTranscriptRetentionDays =>
        TranscriptRetentionDays <= 0 ? 0 : Math.Clamp(TranscriptRetentionDays, 7, 3_650);

    public int EffectiveCircuitAttemptRetentionDays =>
        CircuitAttemptRetentionDays <= 0 ? 0 : Math.Clamp(CircuitAttemptRetentionDays, 7, 3_650);

    public TimeSpan RetentionSweepInterval =>
        TimeSpan.FromMinutes(Math.Clamp(RetentionSweepIntervalMinutes, 15, 1_440));

    public int EffectiveRetentionBatchSize => Math.Clamp(RetentionBatchSize, 100, 5_000);

    public TimeSpan AiSpendFlushInterval => TimeSpan.FromSeconds(Math.Clamp(AiSpendFlushSeconds, 10, 3_600));

    public TimeSpan LabErrorWindow => TimeSpan.FromDays(Math.Clamp(LabErrorWindowDays, 1, 90));

    public int EffectiveRecentGameItems => Math.Clamp(RecentGameItems, 0, 20);

    /// <summary>Never 0: a threshold of 0 would bring back "any lab error wins".</summary>
    public int EffectiveLabErrorRelevanceThreshold => Math.Clamp(LabErrorRelevanceThreshold, 1, 100);

    public TimeSpan LabErrorHalfLife => TimeSpan.FromHours(Math.Clamp(LabErrorHalfLifeHours, 1, 720));

    public TimeSpan CircuitResolutionWindow => TimeSpan.FromHours(Math.Clamp(CircuitResolutionWindowHours, 1, 720));

    public TimeSpan CircuitCatalogueCacheDuration =>
        TimeSpan.FromSeconds(Math.Clamp(CircuitCatalogueCacheSeconds, 10, 3_600));

    public int EffectiveCallsPerMinute => Math.Clamp(CallsPerMinute, 1, 120);

    public int EffectiveCallsPerDay => Math.Clamp(CallsPerDay, 1, 5_000);

    public int EffectiveMaxConversationTurns => Math.Clamp(MaxConversationTurns, 2, 10);

    public TimeSpan ConversationIdleTimeout =>
        TimeSpan.FromMinutes(Math.Clamp(ConversationIdleTimeoutMinutes, 5, 1_440));

    public int EffectiveMaxRefusalsPerDay => Math.Clamp(MaxRefusalsPerDay, 3, 500);

    public int EffectiveLessonHistoryItems => Math.Clamp(LessonHistoryItems, 0, 5);

    public int EffectiveMistakeItems => Math.Clamp(MistakeItems, 0, 5);

    public int EffectiveSignalItems => Math.Clamp(SignalItems, 0, 500);
}

/// <summary>USD per million tokens for one model. See <see cref="TutoringSettings.AiPrices"/>.</summary>
public sealed class AiModelPrice
{
    public decimal InputPerMillion { get; set; }

    public decimal OutputPerMillion { get; set; }

    public decimal CacheReadPerMillion { get; set; }

    public decimal CacheWritePerMillion { get; set; }
}
