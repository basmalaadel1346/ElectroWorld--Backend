using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using Shared.Common.Exceptions;
using Shared.Content;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;
using TutoringBL.DTOs;
using TutoringBL.Interfaces;
using TutoringBL.Services.Constants;
using TutoringDA.Context;
using TutoringDA.Entities;

namespace TutoringBL.Services;

/// <summary>
/// The tutor, both shapes of it: a single question answered, and a dialogue held
/// over several turns.
///
/// Every call follows the same four steps, in this order, and the order is the
/// design:
///
/// 1. **Validate what the client sent** — the only untrusted input is the child's
///    own text, and it is bounded before anything else happens.
/// 2. **Claim the budget** (<see cref="AiUsageGuard"/>) — before the provider is
///    called, so a hundred concurrent requests cannot all spend.
/// 3. **Assemble the payload from OUR data** (<see cref="LearnerContextBuilder"/>)
///    — never from the request.
/// 4. **Guard the output** (<see cref="TutorOutputGuard"/>) before a child sees it.
///
/// An AI failure is never an exception here. It is an <c>Outcome</c> on a 200 with
/// a sentence the child can read, because "the model was slow" is not something to
/// show a nine-year-old as an error.
/// </summary>
public sealed class TutorService : ITutorService
{
    private const int MaxQuestionLength = 2_000;
    private const int MaxAnswerLength = 2_000;
    private const int MaxTopicLength = 100;
    private const int MaxObjectiveLength = 500;

    private readonly TutoringDbContext _db;
    private readonly IAiTutorClient _ai;
    private readonly AiUsageGuard _usage;
    private readonly LearnerContextBuilder _context;
    private readonly ILessonMaterial _material;
    private readonly IDateTimeProvider _clock;
    private readonly TutoringSettings _settings;
    private readonly AiTextLimits _textLimits;
    private readonly ILogger<TutorService> _logger;

    public TutorService(
        TutoringDbContext db,
        IAiTutorClient ai,
        AiUsageGuard usage,
        LearnerContextBuilder context,
        ILessonMaterial material,
        IDateTimeProvider clock,
        IOptions<TutoringSettings> settings,
        AiTextLimits textLimits,
        ILogger<TutorService> logger)
    {
        _db = db;
        _ai = ai;
        _usage = usage;
        _context = context;
        _material = material;
        _clock = clock;
        _settings = settings.Value;
        _textLimits = textLimits;
        _logger = logger;
    }

    // ───────────────────────────── one question ─────────────────────────────

    public async Task<TutorAnswerDto> AskAsync(
        Guid userId,
        AskTutorRequestDto request,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resolved = AiTutorLanguages.Normalize(language);
        var question = RequireText(request.Question, MaxQuestionLength, "السؤال", nameof(request.Question));

        if (!_ai.IsConfigured)
            return new TutorAnswerDto
            {
                Answer = TutoringMessages.NotConfigured(resolved),
                Outcome = TutorOutcomes.NotConfigured,
                Language = resolved
            };

        var budget = await _usage.TryClaimAsync(userId, AiFeatures.Tutor, cancellationToken);

        if (!budget.IsAllowed)
            return new TutorAnswerDto
            {
                Answer = DenialMessage(budget, resolved),
                Outcome = TutorOutcomes.QuotaExceeded,
                Language = resolved,
                RetryAfterSeconds = (int)Math.Ceiling(budget.RetryAfter.TotalSeconds)
            };

        var snapshot = await _context.BuildAsync(userId, resolved, cancellationToken);
        var lessonContent = await _context.BuildLessonContentAsync(userId, request.LessonId, cancellationToken);

        var payload = new AiTutorRequest
        {
            // Not serialized: the external service's schemas have no such field. It is
            // what the direct Claude path builds its system prompt from — a child gets
            // the child rules, a university student gets the rigorous ones.
            Audience = snapshot.Audience,
            Question = question,
            Age = snapshot.Age,
            Language = resolved,
            LearningLevel = snapshot.LearningLevel,
            // The topic the child is looking at, or the lesson's own title — either
            // unlocks the service's "explain this" follow-up exception, which is what
            // keeps a bare "say that again" from being refused as out of scope.
            CurrentTopic = AiPayloadLimits.Text(
                request.Topic ?? lessonContent?.Title ?? snapshot.Journey.CurrentLesson?.Title, MaxTopicLength),
            CurrentLesson = AiPayloadLimits.Text(
                lessonContent?.Title ?? snapshot.Journey.CurrentLesson?.Title, 200),
            LessonHistory = AiPayloadLimits.RecentItems(
                snapshot.Journey.RecentLessonTitles, _settings.EffectiveLessonHistoryItems),
            PreviousMistakes = AiPayloadLimits.RecentItems(
                snapshot.RecentMistakes, _settings.EffectiveMistakeItems, 100),
            LessonContent = lessonContent,
            CurrentLevel = null,
            Xp = snapshot.Rewards.LifetimeSparks,
            StreakDays = snapshot.Rewards.CurrentStreakDays
        };

        AiTutorResponse? response;

        try
        {
            response = await _ai.AskAsync(payload, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The provider, the network, or a 422 we caused. Logged with no payload:
            // the request body is a child's own words.
            _logger.LogWarning(ex, "The tutor call failed for one learner; answering with the fallback.");

            return Unavailable(resolved, budget);
        }

        // A refusal is a deliberate, safe answer with confidence 1.0 — not a
        // failure. Counted, so a learner who keeps tripping the filter stops
        // costing calls, but shown to them as the tutor speaking.
        if (IsRefusal(response))
        {
            await _usage.RecordRefusalAsync(userId, AiFeatures.Tutor, cancellationToken);

            return new TutorAnswerDto
            {
                Answer = CleanOrFallback(response.Answer, resolved),
                Outcome = TutorOutcomes.Refused,
                Confidence = response.Confidence,
                Language = resolved,
                CallsLeftToday = budget.CallsLeftToday
            };
        }

        if (response.FallbackRequired)
            return Unavailable(resolved, budget);

        var answer = TutorOutputGuard.Clean(response.Answer, _textLimits.MaxTutorTextLength, out var redactions);

        WarnOnRedactions(redactions, "tutor answer");

        return answer is null
            ? Unavailable(resolved, budget)
            : new TutorAnswerDto
            {
                Answer = answer,
                Outcome = TutorOutcomes.Answered,
                Confidence = response.Confidence,
                Language = resolved,
                CallsLeftToday = budget.CallsLeftToday
            };
    }

    // ───────────────────────────── dialogues ─────────────────────────────

    public async Task<ConversationDto> StartConversationAsync(
        Guid userId,
        StartConversationRequestDto request,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resolved = AiTutorLanguages.Normalize(language);

        // An idle dialogue is retired first, so yesterday's half-finished thread
        // does not lock a child out of tutoring today.
        await RetireIdleConversationsAsync(userId, cancellationToken);

        var existing = await ActiveConversationQuery(userId).FirstOrDefaultAsync(cancellationToken);

        if (existing is not null)
        {
            // A live dialogue is returned as-is rather than replaced: starting over
            // would throw away the thread the child is in the middle of, and it is
            // also what a double-tapped "Start" looks like.
            _logger.LogDebug(
                "A conversation start was answered with the learner's existing conversation {ConversationId}.",
                existing.Id);

            return Describe(existing, resolved, TutorOutcomes.Answered, callsLeftToday: null);
        }

        var lessonContent = await _context.BuildLessonContentAsync(userId, request.LessonId, cancellationToken);

        if (request.LessonId is int lessonId && lessonContent is null)
            throw new KeyNotFoundException($"الدرس رقم {lessonId} غير موجود");

        var topic = AiPayloadLimits.Text(request.Topic ?? lessonContent?.Title, MaxTopicLength);

        // The AI requires a topic and checks it against its scope, so there is
        // nothing to send without one.
        if (topic.Length == 0)
            throw new ArgumentException(
                "موضوع الحوار مطلوب (أو أرسل رقم الدرس)", nameof(request.Topic));

        var snapshot = await _context.BuildAsync(userId, resolved, cancellationToken);

        var conversation = new TutorConversation
        {
            UserId = userId,
            LessonId = lessonContent?.Id,
            // Frozen: the AI is resent this exact string every turn, and a lesson
            // renamed mid-dialogue would make the thread incoherent to the model.
            LessonTitle = AiPayloadLimits.Text(
                lessonContent?.Title ?? snapshot.Journey.CurrentLesson?.Title ?? topic, 200),
            Topic = topic,
            LearningObjective = AiPayloadLimits.OptionalText(request.LearningObjective, MaxObjectiveLength),
            LanguageCode = resolved,
            LearningLevel = (byte)snapshot.LearningLevel,
            Status = ConversationStatuses.Active,
            TurnsTaken = 0,
            StartedAt = _clock.UtcNow,
            UpdatedAt = _clock.UtcNow
        };

        try
        {
            _db.TutorConversations.Add(conversation);
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsDuplicateActiveConversation(ex))
        {
            // Two starts arrived at once. The index allows one, so serve the winner's.
            _db.ChangeTracker.Clear();

            var winner = await ActiveConversationQuery(userId).FirstOrDefaultAsync(cancellationToken)
                ?? throw new ConflictException(
                    "تعذّر بدء حوار جديد بسبب طلب متزامن، برجاء إعادة المحاولة", ex);

            return Describe(winner, resolved, TutorOutcomes.Answered, callsLeftToday: null);
        }

        // Turn 1 asks without answering: ai_question and child_answer are both
        // empty, which is exactly what the service expects for an opening turn.
        return await TakeTurnAsync(conversation, snapshot, childAnswer: null, resolved, cancellationToken);
    }

    public async Task<ConversationDto> AnswerAsync(
        Guid userId,
        long conversationId,
        AnswerConversationRequestDto request,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resolved = AiTutorLanguages.Normalize(language);
        var answer = RequireText(request.Answer, MaxAnswerLength, "الإجابة", nameof(request.Answer));

        var conversation = await LoadOwnConversationAsync(userId, conversationId, cancellationToken);

        if (conversation.Status != ConversationStatuses.Active)
            throw new ConflictException($"الحوار رقم {conversationId} انتهى بالفعل");

        if (IsIdle(conversation))
        {
            await RetireAsync(conversation, cancellationToken);
            throw new GoneException(
                $"الحوار رقم {conversationId} انتهت صلاحيته، برجاء بدء حوار جديد");
        }

        if (conversation.PendingQuestion is null)
            throw new ConflictException(
                $"الحوار رقم {conversationId} ليس فيه سؤال في انتظار إجابة");

        // The dialogue is conducted in the language it started in. Switching
        // mid-thread would hand the model a half-Arabic, half-English history.
        var conversationLanguage = conversation.LanguageCode;

        var snapshot = await _context.BuildAsync(userId, conversationLanguage, cancellationToken);

        return await TakeTurnAsync(conversation, snapshot, answer, resolved, cancellationToken);
    }

    public async Task<ConversationDto?> GetActiveConversationAsync(
        Guid userId, string? language = null, CancellationToken cancellationToken = default)
    {
        await RetireIdleConversationsAsync(userId, cancellationToken);

        var conversation = await ActiveConversationQuery(userId)
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);

        return conversation is null
            ? null
            : Describe(conversation, AiTutorLanguages.Normalize(language), TutorOutcomes.Answered, null);
    }

    public async Task<ConversationDto> EndConversationAsync(
        Guid userId, long conversationId, string? language = null, CancellationToken cancellationToken = default)
    {
        var conversation = await LoadOwnConversationAsync(userId, conversationId, cancellationToken);

        if (conversation.Status == ConversationStatuses.Active)
        {
            conversation.Status = ConversationStatuses.Finished;
            conversation.PendingQuestion = null;
            conversation.CompletedAt = _clock.UtcNow;
            conversation.UpdatedAt = _clock.UtcNow;

            await _db.SaveChangesAsync(cancellationToken);
        }

        return Describe(conversation, AiTutorLanguages.Normalize(language), TutorOutcomes.Answered, null);
    }

    public async Task<ConversationHistoryPageDto> ListConversationsAsync(
        Guid userId, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        // So a thread the child walked away from reads as Abandoned, not Active.
        await RetireIdleConversationsAsync(userId, cancellationToken);

        var query = _db.TutorConversations.AsNoTracking().Where(c => c.UserId == userId);

        var total = await query.CountAsync(cancellationToken);

        var rows = await query
            .OrderByDescending(c => c.StartedAt)
            .ThenByDescending(c => c.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new ConversationHistoryPageDto
        {
            Items = rows.Select(Summarize).ToList(),
            Page = page,
            PageSize = pageSize,
            TotalCount = total,
            RetentionDays = _settings.EffectiveTranscriptRetentionDays
        };
    }

    public async Task<ConversationTranscriptDto> GetConversationAsync(
        Guid userId, long conversationId, CancellationToken cancellationToken = default)
    {
        await RetireIdleConversationsAsync(userId, cancellationToken);

        // Owner-filtered like every other read: another learner's dialogue is a 404.
        var conversation = await _db.TutorConversations
            .AsNoTracking()
            .Include(c => c.Turns)
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.UserId == userId, cancellationToken)
            ?? throw new KeyNotFoundException($"الحوار رقم {conversationId} غير موجود");

        return new ConversationTranscriptDto
        {
            Conversation = Summarize(conversation),
            PendingQuestion = conversation.Status == ConversationStatuses.Active ? conversation.PendingQuestion : null,
            Turns = conversation.Turns
                .OrderBy(t => t.TurnNumber)
                .Select(t => new ConversationTurnDto
                {
                    TurnNumber = t.TurnNumber,
                    Question = t.AiQuestion,
                    Answer = t.ChildAnswer,
                    Feedback = t.Feedback,
                    AnswerEvaluation = t.AnswerEvaluation,
                    NextQuestion = t.NextQuestion,
                    ConceptUnderstood = t.ConceptUnderstood,
                    IsFallback = t.FallbackRequired,
                    CreatedAt = t.CreatedAt
                })
                .ToList()
        };
    }

    private ConversationSummaryDto Summarize(TutorConversation conversation)
    {
        var retention = _settings.EffectiveTranscriptRetentionDays;

        return new ConversationSummaryDto
        {
            ConversationId = conversation.Id,
            Status = conversation.Status,
            LessonId = conversation.LessonId,
            LessonTitle = conversation.LessonTitle,
            Topic = conversation.Topic,
            TurnsTaken = conversation.TurnsTaken,
            ConceptUnderstood = conversation.ConceptUnderstood,
            Language = conversation.LanguageCode,
            StartedAt = conversation.StartedAt,
            CompletedAt = conversation.CompletedAt,
            DeletesAt = retention > 0 && conversation.CompletedAt is DateTime ended
                ? ended.AddDays(retention)
                : null
        };
    }

    /// <summary>
    /// One turn: claim the budget, call the service, save the exchange, and decide
    /// whether the dialogue continues.
    ///
    /// <paramref name="childAnswer"/> null means the opening turn, which asks
    /// without evaluating.
    /// </summary>
    private async Task<ConversationDto> TakeTurnAsync(
        TutorConversation conversation,
        LearnerSnapshot snapshot,
        string? childAnswer,
        string responseLanguage,
        CancellationToken cancellationToken)
    {
        var language = conversation.LanguageCode;

        if (!_ai.IsConfigured)
            return Describe(conversation, responseLanguage, TutorOutcomes.NotConfigured, null,
                TutoringMessages.NotConfigured(responseLanguage));

        var budget = await _usage.TryClaimAsync(conversation.UserId, AiFeatures.Conversation, cancellationToken);

        if (!budget.IsAllowed)
        {
            var denied = Describe(conversation, responseLanguage, TutorOutcomes.QuotaExceeded, 0,
                DenialMessage(budget, responseLanguage));

            denied.RetryAfterSeconds = (int)Math.Ceiling(budget.RetryAfter.TotalSeconds);
            return denied;
        }

        var turnNumber = (short)(conversation.TurnsTaken + 1);

        // Captured BEFORE the conversation is mutated below. Reading it afterwards
        // recorded the NEXT question as the one that had been asked, which made every
        // stored turn off by one and the thread unreadable to anyone reviewing it.
        var askedQuestion = conversation.PendingQuestion;

        var payload = new AiConversationRequest
        {
            // Not serialized: the external service's schemas have no such field. It is
            // what the direct Claude path builds its system prompt from — a child gets
            // the child rules, a university student gets the rigorous ones.
            Audience = snapshot.Audience,
            Age = snapshot.Age,
            LearningLevel = conversation.LearningLevel,
            CurrentLesson = AiPayloadLimits.Text(conversation.LessonTitle, 200),
            CurrentTopic = AiPayloadLimits.Text(conversation.Topic, MaxTopicLength),
            Language = language,
            LearningObjective = AiPayloadLimits.Text(conversation.LearningObjective, MaxObjectiveLength),
            LessonHistory = AiPayloadLimits.RecentItems(snapshot.Journey.RecentLessonTitles, 5),
            PreviousMistakes = AiPayloadLimits.RecentItems(snapshot.RecentMistakes, 5, 100),
            AiQuestion = AiPayloadLimits.Text(conversation.PendingQuestion, 1_000),
            ChildAnswer = AiPayloadLimits.Text(childAnswer, MaxAnswerLength),
            PreviousFeedback = AiPayloadLimits.Text(conversation.LastFeedback, 2_000),
            // The service accepts 1–10 and has no stop of its own; our cap is
            // enforced below, and clamping here keeps an off-by-one from becoming a
            // 422 the child sees.
            Turn = AiPayloadLimits.Clamp(turnNumber, 1, 10)
        };

        AiConversationResponse? response = null;

        try
        {
            response = await _ai.ContinueConversationAsync(payload, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Conversation {ConversationId} turn {Turn} failed; the dialogue stays open for a retry.",
                conversation.Id, turnNumber);
        }

        if (response is null || response.FallbackRequired)
        {
            // The thread is left ACTIVE with its pending question intact, so the
            // child can simply try again. Recording a failed turn would burn one of
            // their turns on our outage.
            await RecordTurnAsync(
                conversation, turnNumber, askedQuestion, childAnswer, response,
                fallback: true, cancellationToken);

            return Describe(conversation, responseLanguage, TutorOutcomes.Unavailable, budget.CallsLeftToday,
                TutoringMessages.Unavailable(responseLanguage));
        }

        var refused = IsRedirect(response);

        if (refused)
            await _usage.RecordRefusalAsync(conversation.UserId, AiFeatures.Conversation, cancellationToken);

        var feedback = TutorOutputGuard.Clean(response.Feedback, _textLimits.MaxTutorTextLength, out var fr);
        var nextQuestion = TutorOutputGuard.Clean(response.NextQuestion, _textLimits.MaxTutorTextLength, out var qr);

        WarnOnRedactions(fr + qr, "conversation turn");

        conversation.TurnsTaken = turnNumber;
        conversation.LastFeedback = feedback;
        conversation.ConceptUnderstood = response.ConceptUnderstood;
        conversation.UpdatedAt = _clock.UtcNow;

        // Three independent reasons to stop, and the turn cap is ours because the
        // service has none: it would keep asking until the child closed the app, at
        // one model call per turn.
        var atTurnCap = turnNumber >= _settings.EffectiveMaxConversationTurns;
        var aiSaysFinish = response.NextAction is AiNextActions.Finish;
        var nothingLeftToAsk = string.IsNullOrWhiteSpace(nextQuestion);

        if (atTurnCap || aiSaysFinish || nothingLeftToAsk)
        {
            conversation.Status = ConversationStatuses.Finished;
            conversation.PendingQuestion = null;
            conversation.CompletedAt = _clock.UtcNow;
        }
        else
        {
            conversation.PendingQuestion = nextQuestion;
        }

        await RecordTurnAsync(
            conversation, turnNumber, askedQuestion, childAnswer, response,
            fallback: false, cancellationToken, feedback, nextQuestion);

        var dto = Describe(
            conversation, responseLanguage,
            refused ? TutorOutcomes.Refused : TutorOutcomes.Answered,
            budget.CallsLeftToday);

        dto.AnswerEvaluation = response.AnswerEvaluation;
        dto.NextAction = response.NextAction;
        dto.Feedback = feedback;

        // Finishing on the cap rather than on the AI's suggestion deserves its own
        // sentence: "finish" from the model is a conclusion, the cap is an interruption.
        if (atTurnCap && !aiSaysFinish)
            dto.Feedback = string.IsNullOrWhiteSpace(feedback)
                ? TutoringMessages.ConversationTurnLimit(responseLanguage)
                : $"{feedback}\n\n{TutoringMessages.ConversationTurnLimit(responseLanguage)}";

        return dto;
    }

    /// <summary>
    /// Saves the exchange and the conversation together.
    ///
    /// A lost race on the turn's unique index means a double-tapped Send: the turn
    /// is already stored, so the second call reports what was saved instead of
    /// writing a second copy.
    /// </summary>
    private async Task RecordTurnAsync(
        TutorConversation conversation,
        short turnNumber,
        string? askedQuestion,
        string? childAnswer,
        AiConversationResponse? response,
        bool fallback,
        CancellationToken cancellationToken,
        string? feedback = null,
        string? nextQuestion = null)
    {
        _db.TutorConversationTurns.Add(new TutorConversationTurn
        {
            TutorConversationId = conversation.Id,
            TurnNumber = turnNumber,
            // The question this turn ANSWERED, not the one it produced. Null on the
            // opening turn, which only asks.
            AiQuestion = askedQuestion,
            ChildAnswer = childAnswer,
            Feedback = feedback,
            AnswerEvaluation = response?.AnswerEvaluation,
            NextAction = response?.NextAction,
            NextQuestion = nextQuestion,
            ConceptUnderstood = response?.ConceptUnderstood ?? false,
            Confidence = response?.Confidence is double c ? (decimal)Math.Clamp(c, 0, 1) : null,
            FallbackRequired = fallback,
            CreatedAt = _clock.UtcNow
        });

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsDuplicateTurn(ex))
        {
            _db.ChangeTracker.Clear();

            _logger.LogInformation(
                "Turn {Turn} of conversation {ConversationId} was already recorded; treating the repeat as a no-op.",
                turnNumber, conversation.Id);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _db.ChangeTracker.Clear();

            _logger.LogInformation(ex,
                "Conversation {ConversationId} was advanced by another request; this turn is not recorded twice.",
                conversation.Id);
        }
    }

    // ───────────────────────────── helpers ─────────────────────────────

    private IQueryable<TutorConversation> ActiveConversationQuery(Guid userId) =>
        _db.TutorConversations
            .Where(c => c.UserId == userId && c.Status == ConversationStatuses.Active)
            .OrderByDescending(c => c.Id);

    /// <summary>
    /// Filtered on the owner, so another learner's dialogue is reported exactly like
    /// one that does not exist — a 404 never confirms that an id is real.
    /// </summary>
    private async Task<TutorConversation> LoadOwnConversationAsync(
        Guid userId, long conversationId, CancellationToken cancellationToken) =>
        await _db.TutorConversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.UserId == userId, cancellationToken)
        ?? throw new KeyNotFoundException($"الحوار رقم {conversationId} غير موجود");

    private bool IsIdle(TutorConversation conversation) =>
        _clock.UtcNow - conversation.UpdatedAt > _settings.ConversationIdleTimeout;

    /// <summary>
    /// Retires dialogues left untouched past the timeout. Without it, one abandoned
    /// thread would permanently occupy the learner's single active slot.
    /// </summary>
    private async Task RetireIdleConversationsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var cutoff = _clock.UtcNow - _settings.ConversationIdleTimeout;
        var now = _clock.UtcNow;

        await _db.TutorConversations
            .Where(c => c.UserId == userId
                     && c.Status == ConversationStatuses.Active
                     && c.UpdatedAt <= cutoff)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Status, ConversationStatuses.Abandoned)
                    .SetProperty(c => c.PendingQuestion, (string?)null)
                    .SetProperty(c => c.CompletedAt, (DateTime?)now)
                    .SetProperty(c => c.UpdatedAt, now),
                cancellationToken);
    }

    private async Task RetireAsync(TutorConversation conversation, CancellationToken cancellationToken)
    {
        conversation.Status = ConversationStatuses.Abandoned;
        conversation.PendingQuestion = null;
        conversation.CompletedAt = _clock.UtcNow;
        conversation.UpdatedAt = _clock.UtcNow;

        await _db.SaveChangesAsync(cancellationToken);
    }

    private ConversationDto Describe(
        TutorConversation conversation,
        string language,
        string outcome,
        int? callsLeftToday,
        string? feedbackOverride = null) =>
        new()
        {
            ConversationId = conversation.Id,
            Status = conversation.Status,
            LessonId = conversation.LessonId,
            Topic = conversation.Topic,
            TurnsTaken = conversation.TurnsTaken,
            MaxTurns = _settings.EffectiveMaxConversationTurns,
            Question = conversation.PendingQuestion,
            Feedback = feedbackOverride ?? conversation.LastFeedback,
            ConceptUnderstood = conversation.ConceptUnderstood,
            Outcome = outcome,
            Language = language,
            CallsLeftToday = callsLeftToday ?? 0
        };

    private TutorAnswerDto Unavailable(string language, AiUsageDecision budget) => new()
    {
        Answer = TutoringMessages.Unavailable(language),
        Outcome = TutorOutcomes.Unavailable,
        Language = language,
        CallsLeftToday = budget.CallsLeftToday
    };

    /// <summary>
    /// A refusal, told apart from a failure: the service answers an unsafe or
    /// out-of-scope question deliberately, with confidence 1.0 and
    /// <c>fallback_required = false</c>. That combination is the only signal it
    /// gives, which is why it is read here rather than guessed at from the text.
    /// </summary>
    private static bool IsRefusal(AiTutorResponse response) =>
        !response.FallbackRequired && response.Confidence is >= 0.999;

    /// <summary>The conversation equivalent: an off-topic redirect.</summary>
    private static bool IsRedirect(AiConversationResponse response) =>
        !response.FallbackRequired
        && response.NextAction == AiNextActions.Redirect
        && response.AnswerEvaluation == AiAnswerEvaluations.OffTopic;

    private string CleanOrFallback(string? text, string language) =>
        TutorOutputGuard.Clean(text, _textLimits.MaxTutorTextLength, out _)
        ?? TutoringMessages.Unavailable(language);

    private static string DenialMessage(AiUsageDecision budget, string language) =>
        budget.Reason == AiUsageDenialReason.TooManyRefusals
            ? TutoringMessages.TooManyRefusals(language)
            : TutoringMessages.QuotaExceeded(language, (int)Math.Ceiling(budget.RetryAfter.TotalSeconds));

    /// <summary>
    /// A model emitting a link or a phone number into a kids' app is worth knowing
    /// about — it is either a prompt-injection attempt landing or a provider
    /// regression, and both are invisible without this line.
    /// </summary>
    private void WarnOnRedactions(int redactions, string what)
    {
        if (redactions > 0)
            _logger.LogWarning(
                "Removed {Count} link, email or phone number from an AI {What} before showing it to a learner. "
              + "Repeated occurrences suggest the model is being steered or has regressed.",
                redactions, what);
    }

    /// <summary>
    /// Bounds the one thing a client legitimately contributes. Rejected rather than
    /// truncated: a question silently cut in half gets an answer to a question the
    /// child did not ask.
    /// </summary>
    private static string RequireText(string? value, int maxLength, string label, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{label} مطلوب", parameterName);

        var trimmed = value.Trim();

        if (trimmed.Length > maxLength)
            throw new ArgumentException($"{label} لا يتجاوز {maxLength} حرف", parameterName);

        return trimmed;
    }

    private static bool IsDuplicateActiveConversation(DbUpdateException exception) =>
        exception.InnerException?.Message
            .Contains("UQ_TutorConversations_OneActivePerUser", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsDuplicateTurn(DbUpdateException exception) =>
        exception.InnerException?.Message
            .Contains("UQ_TutorConversationTurns_ConversationId_TurnNumber", StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>
/// The output length cap, injected so TutoringBL does not have to reference
/// AIIntegration just to read one number off its settings.
/// </summary>
public sealed class AiTextLimits
{
    public AiTextLimits(int maxTutorTextLength) => MaxTutorTextLength = maxTutorTextLength;

    public int MaxTutorTextLength { get; }
}
