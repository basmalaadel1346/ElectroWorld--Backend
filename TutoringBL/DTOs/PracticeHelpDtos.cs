namespace TutoringBL.DTOs;

/// <summary>
/// POST /api/tutoring/circuit-hints — hints for a circuit the child could not get
/// working.
///
/// The AI schema also takes a <c>learner_id</c>; it is absent here deliberately.
/// A client-supplied learner id would let one child's attempts be filed under
/// another's, and the id we send is a per-purpose pseudonym derived from the token
/// (see <c>ILearnerPseudonym</c>), never a real user id.
/// </summary>
public class CircuitHintRequestDto
{
    /// <summary>
    /// What the child was trying to build. Optional. Send one of the catalogue's
    /// <c>concept</c> values (<c>GET /api/tutoring/circuit-errors</c>) or the title of the
    /// lesson they are on; anything else — and a blank value — is REPLACED by the concept
    /// of the most severe reported fault, because client text never reaches the prompt as
    /// fact. The response's <c>concept</c> and <c>conceptSource</c> say what was used.
    /// </summary>
    public string? Concept { get; set; }

    /// <summary>
    /// What the simulator found wrong. Required — hints with nothing to explain are
    /// generic advice. At most 20 known and 20 unknown codes are used; entries past the
    /// 100th are not read.
    /// </summary>
    public List<CircuitErrorDto> Errors { get; set; } = new();

    /// <summary>
    /// Optional: the app's or simulator's version, e.g. "sim-2.4.1". Stored with the attempt
    /// and with any unknown code, so the admin can tell which build is out of step with the
    /// catalogue. Letters, digits and <c>. _ + -</c>, at most 50; anything else is stripped.
    /// </summary>
    public string? ClientVersion { get; set; }
}

public class CircuitErrorDto
{
    /// <summary>
    /// A code from the server's catalogue — <c>GET /api/tutoring/circuit-errors</c> lists
    /// them — e.g. "reversed_polarity". Matched case-insensitively, with "-" and spaces
    /// read as "_". Unknown codes are listed back in <c>unknownCodes</c> and counted for the
    /// admin; with <c>Tutoring:RejectUnknownCircuitCodes</c> on, or when no code at all is
    /// known, the request is a 400 whose <c>data.unknownCodes</c> lists them.
    /// </summary>
    public string Code { get; set; } = null!;

    /// <summary>
    /// Accepted for compatibility and ignored. The model is told what a fault means in
    /// the catalogue's own words — client text never reaches the prompt.
    /// </summary>
    public string? Message { get; set; }
}

/// <summary>One fault the circuit-hints endpoint understands.</summary>
public class CircuitErrorTypeDto
{
    /// <summary>The code to send in <c>errors[].code</c>.</summary>
    public string Code { get; set; } = null!;

    /// <summary>A short description of the fault, in the requested language.</summary>
    public string Label { get; set; } = null!;

    /// <summary>The concept the fault exercises — a value <c>concept</c> on circuit-hints accepts as-is.</summary>
    public string Concept { get; set; } = null!;

    /// <summary>Low | Medium | High.</summary>
    public string Severity { get; set; } = null!;
}

/// <summary>Hints for a failed circuit attempt, or why there are none.</summary>
public class CircuitHintsDto
{
    /// <summary>
    /// The hints, in the order they should be shown. Empty for every outcome other
    /// than Answered — and empty with Answered too, if the AI returned nothing we
    /// were willing to show a child.
    /// </summary>
    public List<string> Hints { get; set; } = new();

    /// <summary>A sentence to show when <see cref="Hints"/> is empty. Always present.</summary>
    public string Message { get; set; } = null!;

    /// <summary>Answered | Refused | Unavailable | QuotaExceeded | NotConfigured.</summary>
    public string Outcome { get; set; } = null!;

    public double? Confidence { get; set; }

    public string Language { get; set; } = null!;

    public int? RetryAfterSeconds { get; set; }

    public int CallsLeftToday { get; set; }

    /// <summary>
    /// The recorded attempt — what <c>POST /api/tutoring/circuit-attempts/{attemptId}/outcome</c>
    /// takes once the learner has fixed a fault. Null only if the record could not be written.
    /// </summary>
    public long? AttemptId { get; set; }

    /// <summary>The concept the hints were written for (see <c>conceptSource</c>).</summary>
    public string? Concept { get; set; }

    /// <summary>catalogue | lesson — the request's concept was used; derived — it was blank or unknown and the faults decided.</summary>
    public string? ConceptSource { get; set; }

    /// <summary>Codes in the request the catalogue does not know, normalized. They were ignored for the hints.</summary>
    public List<string> UnknownCodes { get; set; } = new();
}

/// <summary>POST /api/tutoring/project-help — help with a hands-on project.</summary>
public class ProjectHelpRequestDto
{
    /// <summary>The child's question. Required, 1–2000 characters. Untrusted text.</summary>
    public string Question { get; set; } = null!;

    /// <summary>What they are building. Optional, max 500 characters.</summary>
    public string? ProjectGoal { get; set; }

    /// <summary>Where they have got to. Optional, max 500 characters.</summary>
    public string? CurrentStep { get; set; }

    /// <summary>What they are building it from. Max 30 entries.</summary>
    public List<string> Components { get; set; } = new();

    /// <summary>What they have already tried, so the answer does not repeat it. Max 10 entries.</summary>
    public List<string> PreviousAttempts { get; set; } = new();

    /// <summary>
    /// Free-form notes about the project. Optional, max 4000 characters. Untrusted
    /// text, like the question.
    /// </summary>
    public string? ProjectContext { get; set; }
}

/// <summary>Project help, in the same shape as a tutor answer.</summary>
public class ProjectHelpDto
{
    public string Answer { get; set; } = null!;

    /// <summary>Answered | Refused | Unavailable | QuotaExceeded | NotConfigured.</summary>
    public string Outcome { get; set; } = null!;

    public double? Confidence { get; set; }

    public string Language { get; set; } = null!;

    public int? RetryAfterSeconds { get; set; }

    public int CallsLeftToday { get; set; }
}
