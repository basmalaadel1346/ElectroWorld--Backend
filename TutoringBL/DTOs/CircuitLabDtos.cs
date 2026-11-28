namespace TutoringBL.DTOs;

// ---------------------------------------------------------------- learner

/// <summary>POST /api/tutoring/circuit-attempts/{attemptId}/outcome — which faults the learner fixed.</summary>
public class CircuitOutcomeRequestDto
{
    /// <summary>
    /// Codes of THIS attempt that now work, in any spelling. Required, at least one. A code
    /// that is not part of the attempt is a 400 — it would otherwise silently do nothing.
    /// </summary>
    public List<string> FixedCodes { get; set; } = new();
}

/// <summary>One circuit attempt's faults and their resolution.</summary>
public class CircuitAttemptOutcomeDto
{
    public long AttemptId { get; set; }

    public string Concept { get; set; } = null!;

    public List<CircuitAttemptErrorDto> Errors { get; set; } = new();
}

/// <summary>One fault of a circuit attempt.</summary>
public class CircuitAttemptErrorDto
{
    public string Code { get; set; } = null!;

    /// <summary>1-based order the simulator reported it in.</summary>
    public int Position { get; set; }

    public bool Resolved { get; set; }

    public DateTime? ResolvedAt { get; set; }

    /// <summary>Learner (reported through the outcome endpoint) | Inferred (a later attempt showed it gone). Null while unresolved.</summary>
    public string? ResolvedBy { get; set; }

    /// <summary>Whether hints were produced for the attempt.</summary>
    public bool HintGiven { get; set; }
}

/// <summary>The data of a circuit-hints 400 caused by unknown codes.</summary>
public class CircuitUnknownCodesDto
{
    /// <summary>The unknown codes, normalized (lower case, "_" between words).</summary>
    public List<string> UnknownCodes { get; set; } = new();
}

// ---------------------------------------------------------------- admin: catalogue

/// <summary>GET /api/admin/circuit-lab/catalogue — every entry, active or not.</summary>
public class CircuitCatalogueAdminDto
{
    /// <summary>The version the simulator currently sees (<c>X-Circuit-Catalogue-Version</c>).</summary>
    public string Version { get; set; } = null!;

    public List<CircuitErrorTypeAdminDto> Items { get; set; } = new();
}

/// <summary>One catalogue entry, as the admin manages it.</summary>
public class CircuitErrorTypeAdminDto
{
    public string Code { get; set; } = null!;

    /// <summary>English text the model reads. Prompt text: write it as a plain description of the fault.</summary>
    public string ModelDescription { get; set; } = null!;

    public string LabelAr { get; set; } = null!;

    public string LabelEn { get; set; } = null!;

    public string Concept { get; set; } = null!;

    /// <summary>Low | Medium | High.</summary>
    public string Severity { get; set; } = null!;

    public bool IsActive { get; set; }

    /// <summary>Recorded faults that reference this code. Above zero, delete deactivates instead.</summary>
    public int Occurrences { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>POST (create) and PUT (update) of a catalogue entry. <see cref="Code"/> is read on create only.</summary>
public class CircuitErrorTypeWriteDto
{
    /// <summary>Create only: lower-case letters, digits and "_", at most 40, e.g. "led_too_bright".</summary>
    public string? Code { get; set; }

    /// <summary>Required, at most 500. English: it is what the model is told.</summary>
    public string ModelDescription { get; set; } = null!;

    /// <summary>Required, at most 200.</summary>
    public string LabelAr { get; set; } = null!;

    /// <summary>Required, at most 200.</summary>
    public string LabelEn { get; set; } = null!;

    /// <summary>Required, at most 100.</summary>
    public string Concept { get; set; } = null!;

    /// <summary>Required: Low | Medium | High.</summary>
    public string Severity { get; set; } = null!;

    /// <summary>Optional, default true.</summary>
    public bool? IsActive { get; set; }
}

/// <summary>DELETE result: deleted outright, or deactivated because attempts reference it.</summary>
public class CircuitErrorTypeDeleteResultDto
{
    public string Code { get; set; } = null!;

    public bool Deleted { get; set; }

    public bool Deactivated { get; set; }
}

// ---------------------------------------------------------------- admin: unknown codes

public class UnknownCircuitCodeDto
{
    /// <summary>Normalized code.</summary>
    public string Code { get; set; } = null!;

    /// <summary>The app's or simulator's version, or null when the requests carried none.</summary>
    public string? ClientVersion { get; set; }

    public DateTime FirstSeenAt { get; set; }

    public DateTime LastSeenAt { get; set; }

    public long SeenCount { get; set; }

    /// <summary>Missing (not in the catalogue) | Inactive (deactivated) | Active (added since — nothing left to do).</summary>
    public string CatalogueStatus { get; set; } = null!;
}

public class UnknownCircuitCodePageDto
{
    public List<UnknownCircuitCodeDto> Items { get; set; } = new();

    public int Page { get; set; }

    public int PageSize { get; set; }

    public int TotalCount { get; set; }
}

// ---------------------------------------------------------------- admin: attempts

/// <summary>Filters of GET /api/admin/circuit-lab/attempts. All optional.</summary>
public class CircuitAttemptFilterDto
{
    public Guid? LearnerId { get; set; }

    /// <summary>Attempts that reported this code (any spelling).</summary>
    public string? Code { get; set; }

    /// <summary>Attempts whose concept equals this (case-insensitive).</summary>
    public string? Concept { get; set; }

    /// <summary>UTC day, inclusive.</summary>
    public DateOnly? From { get; set; }

    /// <summary>UTC day, inclusive.</summary>
    public DateOnly? To { get; set; }

    /// <summary>
    /// false: at least one (matching) fault is unresolved. true: every (matching) fault is
    /// resolved. "Matching" means the <see cref="Code"/> filter when one is given.
    /// </summary>
    public bool? Resolved { get; set; }

    public int Page { get; set; } = 1;

    /// <summary>1–100, default 20.</summary>
    public int PageSize { get; set; } = 20;
}

public class CircuitAttemptAdminDto
{
    public long Id { get; set; }

    public Guid LearnerId { get; set; }

    public string Concept { get; set; } = null!;

    public bool HintsGiven { get; set; }

    public string? ClientVersion { get; set; }

    public DateTime CreatedAt { get; set; }

    public List<CircuitAttemptErrorDto> Errors { get; set; } = new();
}

public class CircuitAttemptPageDto
{
    public List<CircuitAttemptAdminDto> Items { get; set; } = new();

    public int Page { get; set; }

    public int PageSize { get; set; }

    public int TotalCount { get; set; }
}

// ---------------------------------------------------------------- admin: analytics

/// <summary>GET /api/admin/circuit-lab/analytics — what goes wrong in the lab, over a date range.</summary>
public class CircuitLabAnalyticsDto
{
    public DateOnly From { get; set; }

    public DateOnly To { get; set; }

    public CircuitLabTotalsDto Totals { get; set; } = new();

    /// <summary>Codes by occurrences, most first.</summary>
    public List<CircuitErrorStatDto> MostCommonErrors { get; set; } = new();

    /// <summary>Catalogue concepts by unresolved faults, then by faults.</summary>
    public List<CircuitConceptStatDto> MostProblematicConcepts { get; set; } = new();

    /// <summary>The same learner hitting the same code at least twice, most repeats first.</summary>
    public List<CircuitRepeatStatDto> MostRepeated { get; set; } = new();

    /// <summary>Learners by faults, most first.</summary>
    public List<CircuitLearnerStatDto> PerLearner { get; set; } = new();

    /// <summary>One entry per UTC day of the range, zeros included.</summary>
    public List<CircuitDailyStatDto> Daily { get; set; } = new();
}

public class CircuitLabTotalsDto
{
    public int Attempts { get; set; }

    public int Errors { get; set; }

    public int Learners { get; set; }

    public int Resolved { get; set; }

    public int ResolvedByLearner { get; set; }

    public int ResolvedInferred { get; set; }

    /// <summary>Resolved ÷ errors, 0–1, rounded to 3 places. 0 when there were no errors.</summary>
    public double ResolutionRate { get; set; }

    /// <summary>Resolution rate of faults whose attempt got hints — the hint-effectiveness signal.</summary>
    public double ResolutionRateWithHints { get; set; }

    /// <summary>Resolution rate of faults whose attempt got none (AI down, quota, refused).</summary>
    public double ResolutionRateWithoutHints { get; set; }
}

public class CircuitErrorStatDto
{
    public string Code { get; set; } = null!;

    public string? Concept { get; set; }

    public string? Severity { get; set; }

    public int Occurrences { get; set; }

    public int Learners { get; set; }

    public int Resolved { get; set; }

    public double ResolutionRate { get; set; }
}

public class CircuitConceptStatDto
{
    public string Concept { get; set; } = null!;

    public int Errors { get; set; }

    public int Unresolved { get; set; }

    public int Attempts { get; set; }

    public int Learners { get; set; }

    public double UnresolvedRate { get; set; }
}

public class CircuitRepeatStatDto
{
    public Guid LearnerId { get; set; }

    public string Code { get; set; } = null!;

    public int Occurrences { get; set; }

    public int Unresolved { get; set; }

    public DateTime FirstSeenAt { get; set; }

    public DateTime LastSeenAt { get; set; }
}

public class CircuitLearnerStatDto
{
    public Guid LearnerId { get; set; }

    public int Attempts { get; set; }

    public int Errors { get; set; }

    public int DistinctCodes { get; set; }

    public int Unresolved { get; set; }

    public DateTime LastAttemptAt { get; set; }
}

public class CircuitDailyStatDto
{
    public DateOnly Date { get; set; }

    public int Attempts { get; set; }

    public int Errors { get; set; }

    public int Learners { get; set; }
}
