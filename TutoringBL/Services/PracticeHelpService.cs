using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Results;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;
using TutoringBL.DTOs;
using TutoringBL.Interfaces;
using TutoringBL.Services.CircuitLab;
using TutoringBL.Services.Constants;

namespace TutoringBL.Services;

/// <summary>
/// The hands-on half of the tutoring service: a circuit that will not light, and a
/// project that is stuck.
///
/// Both endpoints behind this are ones the integration guide flags: their schemas
/// are confirmed, but **their internal safety and scope checks were never
/// documented**. So this class does not lean on the upstream guardrails the tutor
/// endpoint has. It applies the same output guard, counts the same refusals, and
/// spends from the same kind of budget — because "the provider probably checks it"
/// is not a control, and a hint is rendered to a child either way.
/// </summary>
public sealed class PracticeHelpService : IPracticeHelpService
{
    private const int MaxQuestionLength = 2_000;
    private const int MaxErrors = 20;
    private const int MaxUnknownCodes = 20;

    /// <summary>Entries of <c>errors</c> read at most. Past this a list is not a circuit, it is a payload.</summary>
    private const int MaxErrorsScanned = 100;

    private const int MaxComponents = 30;
    private const int MaxPreviousAttempts = 10;
    private const int MaxProjectContextLength = 4_000;
    private const int MaxProjectFieldLength = 500;

    private readonly IAiTutorClient _ai;
    private readonly AiUsageGuard _usage;
    private readonly LearnerContextBuilder _context;
    private readonly CircuitAttemptLog _attempts;
    private readonly CircuitLabContextBuilder _lab;
    private readonly CircuitCatalogueCache _catalogue;
    private readonly UnknownCircuitCodeLog _unknownCodes;
    private readonly TutoringSettings _settings;
    private readonly AiTextLimits _textLimits;
    private readonly ILogger<PracticeHelpService> _logger;

    public PracticeHelpService(
        IAiTutorClient ai,
        AiUsageGuard usage,
        LearnerContextBuilder context,
        CircuitAttemptLog attempts,
        CircuitLabContextBuilder lab,
        CircuitCatalogueCache catalogue,
        UnknownCircuitCodeLog unknownCodes,
        IOptions<TutoringSettings> settings,
        AiTextLimits textLimits,
        ILogger<PracticeHelpService> logger)
    {
        _ai = ai;
        _usage = usage;
        _context = context;
        _attempts = attempts;
        _lab = lab;
        _catalogue = catalogue;
        _unknownCodes = unknownCodes;
        _settings = settings.Value;
        _textLimits = textLimits;
        _logger = logger;
    }

    public async Task<CircuitHintsDto> GetCircuitHintsAsync(
        Guid userId,
        CircuitHintRequestDto request,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resolved = AiTutorLanguages.Normalize(language);

        // Hints with nothing to explain are generic advice, which is worse than no
        // hint: it teaches the child that the hint button says nothing useful.
        if (request.Errors is null || request.Errors.Count == 0)
            throw new ArgumentException(
                "لازم تبعت الأخطاء اللي ظهرت في الدائرة", nameof(request.Errors));

        var catalogue = await _catalogue.GetAsync(cancellationToken);
        var clientVersion = CircuitClientVersion.Normalize(request.ClientVersion);
        var (faults, unknown) = Partition(request.Errors, catalogue);

        if (unknown.Count > 0)
        {
            // Counted for the admin BEFORE anything can refuse the request: a strict-mode
            // 400 is exactly the case where the admin most needs to see what was sent.
            _logger.LogInformation(
                "Circuit hints received {Count} error code(s) the catalogue does not know ({Codes}).",
                unknown.Count, string.Join(",", unknown));

            await _unknownCodes.RecordAsync(unknown, clientVersion, cancellationToken);

            if (_settings.RejectUnknownCircuitCodes)
                throw new UnknownCircuitCodesException(TutoringMessages.UnknownCircuitCodes(unknown), unknown);
        }

        // Known codes only reach the model, described in the catalogue's own words. A
        // request made entirely of codes the server does not know has nothing safe to
        // say about the circuit, so it is the caller's error — and the message says
        // where the list of known codes is.
        if (faults.Count == 0)
            throw new UnknownCircuitCodesException(TutoringMessages.NoKnownCircuitCodes(unknown), unknown);

        var concept = await ResolveConceptAsync(userId, request.Concept, faults, catalogue, cancellationToken);
        var codes = faults.Select(f => f.Code).ToList();

        // Read BEFORE this attempt is recorded, so "seen before" means an earlier attempt.
        // The same context object the home mission is scored from: one picture of the
        // learner's lab work, sent whole to whichever path answers.
        var lab = await _lab.BuildAsync(userId, currentLesson: null, knowledgeGap: null, cancellationToken);
        var seenBefore = codes.Where(c => lab.Find(c) is not null).ToList();
        var stillUnresolved = codes.Where(c => lab.Find(c) is { Unresolved: true }).ToList();

        var result = await AnswerCircuitAsync(
            userId, concept.Concept, faults, seenBefore, stillUnresolved, resolved, cancellationToken);

        // Recorded whatever the AI did: a broken circuit is a fact about the learner's lab
        // work even when no hint could be written for it, and it is what the home screen's
        // lab mission reads.
        result.AttemptId = await _attempts.RecordAsync(
            userId, concept.Concept, codes, hintsGiven: result.Hints.Count > 0, clientVersion, cancellationToken);

        result.Concept = concept.Concept;
        result.ConceptSource = concept.Source;
        result.UnknownCodes = unknown.ToList();

        return result;
    }

    public Task<Result<CircuitAttemptOutcomeDto>> RecordCircuitOutcomeAsync(
        Guid userId, long attemptId, CircuitOutcomeRequestDto request, CancellationToken cancellationToken = default) =>
        _attempts.RecordOutcomeAsync(userId, attemptId, request?.FixedCodes, cancellationToken);

    /// <summary>
    /// The concept as the server knows it (see <see cref="CircuitConceptResolver"/>). The
    /// learner's current lesson is read only when the catalogue did not already match — it
    /// is one more query, and most apps will send a catalogue concept.
    /// </summary>
    private async Task<ResolvedCircuitConcept> ResolveConceptAsync(
        Guid userId,
        string? requested,
        IReadOnlyList<CircuitErrorDefinition> faults,
        CircuitCatalogueSnapshot catalogue,
        CancellationToken cancellationToken)
    {
        string? lesson = null;

        if (!string.IsNullOrWhiteSpace(requested) && catalogue.FindConcept(requested) is null)
            lesson = await _context.GetCurrentLessonTitleAsync(userId, cancellationToken);

        var concept = CircuitConceptResolver.Resolve(requested, faults, catalogue, lesson);

        if (concept.Source == CircuitConceptSources.Derived && !string.IsNullOrWhiteSpace(requested))
            _logger.LogInformation(
                "A circuit-hints concept matched neither the catalogue nor the current lesson; used '{Concept}' from the faults instead.",
                concept.Concept);

        return concept;
    }

    private async Task<CircuitHintsDto> AnswerCircuitAsync(
        Guid userId,
        string concept,
        IReadOnlyList<CircuitErrorDefinition> faults,
        IReadOnlyList<string> seenBefore,
        IReadOnlyList<string> stillUnresolved,
        string resolved,
        CancellationToken cancellationToken)
    {
        if (!_ai.IsConfigured)
            return new CircuitHintsDto
            {
                Message = TutoringMessages.NotConfigured(resolved),
                Outcome = TutorOutcomes.NotConfigured,
                Language = resolved
            };

        var budget = await _usage.TryClaimAsync(userId, AiFeatures.CircuitHints, cancellationToken);

        if (!budget.IsAllowed)
            return new CircuitHintsDto
            {
                Message = DenialMessage(budget, resolved),
                Outcome = TutorOutcomes.QuotaExceeded,
                Language = resolved,
                RetryAfterSeconds = (int)Math.Ceiling(budget.RetryAfter.TotalSeconds)
            };

        var payload = new AiCircuitHintRequest
        {
            // Not serialized: the external service's schemas have no such field. It is
            // what the direct Claude path builds its system prompt from — a child gets
            // the child rules, a university student gets the rigorous ones. Read on its
            // own here, because this endpoint needs nothing else a full snapshot costs.
            Audience = await _context.BuildAudienceAsync(userId, cancellationToken),
            // A per-purpose pseudonym, never the user id: this field is the only
            // learner identifier the third party ever receives, and a real id would
            // let it correlate every circuit a child has ever failed at.
            LearnerId = _context.PseudonymFor(userId, LearnerPseudonymScopes.CircuitHints),
            // Server-validated, never the client's raw text.
            Concept = concept,
            // The catalogue's code, description, severity and concept — never the client's
            // free text, which used to be relayed into the prompt verbatim.
            Errors = faults
                .Select(f => new AiCircuitError
                {
                    Code = f.Code,
                    Message = AiPayloadLimits.Text(f.ModelDescription, 500),
                    Severity = f.Severity,
                    Concept = AiPayloadLimits.Text(f.Concept, 100)
                })
                .ToList(),
            // Both serialized since 2026-10-05: the FastAPI path gets what the direct path
            // gets. Null when empty, so the field is simply absent for a first attempt.
            PreviouslySeenCodes = seenBefore.Count == 0 ? null : seenBefore,
            UnresolvedCodes = stillUnresolved.Count == 0 ? null : stillUnresolved
        };

        AiCircuitHintResponse? response;

        try
        {
            response = await _ai.GetCircuitHintsAsync(payload, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The circuit-hints call failed; answering with the fallback.");

            return new CircuitHintsDto
            {
                Message = TutoringMessages.NoCircuitHints(resolved),
                Outcome = TutorOutcomes.Unavailable,
                Language = resolved,
                CallsLeftToday = budget.CallsLeftToday
            };
        }

        if (response.FallbackRequired)
            return new CircuitHintsDto
            {
                Message = TutoringMessages.NoCircuitHints(resolved),
                Outcome = TutorOutcomes.Unavailable,
                Language = resolved,
                CallsLeftToday = budget.CallsLeftToday
            };

        var hints = TutorOutputGuard.CleanAll(response.Hints, _textLimits.MaxTutorTextLength, out var redactions);

        WarnOnRedactions(redactions, "circuit hint");

        return new CircuitHintsDto
        {
            Hints = hints,
            // The message is populated even on success, so a client that shows it
            // when the list is empty never has nothing to render.
            Message = hints.Count > 0 ? string.Empty : TutoringMessages.NoCircuitHints(resolved),
            Outcome = hints.Count > 0 ? TutorOutcomes.Answered : TutorOutcomes.Unavailable,
            Confidence = response.Confidence,
            Language = resolved,
            CallsLeftToday = budget.CallsLeftToday
        };
    }

    /// <summary>
    /// Splits the request into active catalogue entries (in the order reported, each once,
    /// at most <see cref="MaxErrors"/>) and unknown codes (normalized — a code is client
    /// text — each once, at most <see cref="MaxUnknownCodes"/>). A deactivated code counts
    /// as unknown: the simulator should not be sending it.
    /// </summary>
    internal static (List<CircuitErrorDefinition> Known, List<string> Unknown) Partition(
        IEnumerable<CircuitErrorDto?> errors, CircuitCatalogueSnapshot catalogue)
    {
        var known = new List<CircuitErrorDefinition>();
        var unknown = new List<string>();

        foreach (var error in errors.Take(MaxErrorsScanned))
        {
            if (error is null || CircuitErrorCatalogue.Normalize(error.Code) is not { } code)
                continue;

            if (catalogue.Find(code) is { } entry)
            {
                if (known.Count < MaxErrors && known.All(k => k.Code != entry.Code))
                    known.Add(entry);
            }
            else if (unknown.Count < MaxUnknownCodes && !unknown.Contains(code, StringComparer.Ordinal))
            {
                unknown.Add(code);
            }
        }

        return (known, unknown);
    }

    public async Task<ProjectHelpDto> GetProjectHelpAsync(
        Guid userId,
        ProjectHelpRequestDto request,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resolved = AiTutorLanguages.Normalize(language);
        var question = Require(request.Question, MaxQuestionLength, "السؤال", nameof(request.Question));

        if (!_ai.IsConfigured)
            return new ProjectHelpDto
            {
                Answer = TutoringMessages.NotConfigured(resolved),
                Outcome = TutorOutcomes.NotConfigured,
                Language = resolved
            };

        var budget = await _usage.TryClaimAsync(userId, AiFeatures.ProjectHelp, cancellationToken);

        if (!budget.IsAllowed)
            return new ProjectHelpDto
            {
                Answer = DenialMessage(budget, resolved),
                Outcome = TutorOutcomes.QuotaExceeded,
                Language = resolved,
                RetryAfterSeconds = (int)Math.Ceiling(budget.RetryAfter.TotalSeconds)
            };

        var snapshot = await _context.BuildAsync(userId, resolved, cancellationToken);

        var payload = new AiProjectHelpRequest
        {
            // Not serialized: the external service's schemas have no such field. It is
            // what the direct Claude path builds its system prompt from — a child gets
            // the child rules, a university student gets the rigorous ones.
            Audience = snapshot.Audience,
            Question = question,
            Age = snapshot.Age,
            Language = resolved,
            LearningLevel = snapshot.LearningLevel,
            ProjectContext = AiPayloadLimits.Text(request.ProjectContext, MaxProjectContextLength),
            ProjectGoal = AiPayloadLimits.Text(request.ProjectGoal, MaxProjectFieldLength),
            CurrentStep = AiPayloadLimits.Text(request.CurrentStep, MaxProjectFieldLength),
            Components = AiPayloadLimits.LeadingItems(request.Components, MaxComponents, 100),
            PreviousAttempts = AiPayloadLimits.RecentItems(request.PreviousAttempts, MaxPreviousAttempts, 300),
            LessonHistory = AiPayloadLimits.RecentItems(snapshot.Journey.RecentLessonTitles, 10),
            // From our data, not the request: what the child actually keeps getting
            // wrong, rather than what a client claims they do.
            PreviousMistakes = AiPayloadLimits.RecentItems(snapshot.RecentMistakes, 10, 100),
            Xp = snapshot.Rewards.LifetimeSparks,
            StreakDays = snapshot.Rewards.CurrentStreakDays
        };

        AiProjectHelpResponse? response;

        try
        {
            response = await _ai.GetProjectHelpAsync(payload, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The project-help call failed; answering with the fallback.");

            return Unavailable(resolved, budget);
        }

        if (response.FallbackRequired)
            return Unavailable(resolved, budget);

        var answer = TutorOutputGuard.Clean(response.Answer, _textLimits.MaxTutorTextLength, out var redactions);

        WarnOnRedactions(redactions, "project-help answer");

        return answer is null
            ? Unavailable(resolved, budget)
            : new ProjectHelpDto
            {
                Answer = answer,
                Outcome = TutorOutcomes.Answered,
                Confidence = response.Confidence,
                Language = resolved,
                CallsLeftToday = budget.CallsLeftToday
            };
    }

    private static ProjectHelpDto Unavailable(string language, AiUsageDecision budget) => new()
    {
        Answer = TutoringMessages.Unavailable(language),
        Outcome = TutorOutcomes.Unavailable,
        Language = language,
        CallsLeftToday = budget.CallsLeftToday
    };

    private static string DenialMessage(AiUsageDecision budget, string language) =>
        budget.Reason == AiUsageDenialReason.TooManyRefusals
            ? TutoringMessages.TooManyRefusals(language)
            : TutoringMessages.QuotaExceeded(language, (int)Math.Ceiling(budget.RetryAfter.TotalSeconds));

    private void WarnOnRedactions(int redactions, string what)
    {
        if (redactions > 0)
            _logger.LogWarning(
                "Removed {Count} link, email or phone number from an AI {What} before showing it to a learner.",
                redactions, what);
    }

    private static string Require(string? value, int maxLength, string label, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{label} مطلوب", parameterName);

        var trimmed = value.Trim();

        if (trimmed.Length > maxLength)
            throw new ArgumentException($"{label} لا يتجاوز {maxLength} حرف", parameterName);

        return trimmed;
    }
}
