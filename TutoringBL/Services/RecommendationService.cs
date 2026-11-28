using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;
using TutoringBL.DTOs;
using TutoringBL.Interfaces;
using TutoringBL.Services.CircuitLab;
using TutoringBL.Services.Constants;

namespace TutoringBL.Services;

/// <summary>
/// What to put in front of the child next: the two home cards, and a game.
///
/// Two decisions shape this class.
///
/// **It always returns something.** The home screen of a learning app must never
/// be empty, and these endpoints are the home screen. So when the AI service is
/// unreachable, unconfigured or out of quota, the cards are computed from our own
/// implementation of the same rules — which is possible precisely because the home
/// endpoint's rules are documented rather than model-generated — and the response
/// says <c>isFallback: true</c>.
///
/// **It rewrites the words.** The service's home endpoint has no language field and
/// returns hard-coded ENGLISH titles and reasons. Passing those through would put
/// English cards on an Arabic-first app's home screen. What we keep is its
/// machine-readable decision: the concept, the activity type, the next action. The
/// sentence is ours, in the child's language, and the lesson id is resolved by us
/// because the service deals in concept names and knows nothing of our ids.
/// </summary>
public sealed class RecommendationService : IRecommendationService
{
    private readonly IAiTutorClient _ai;
    private readonly AiUsageGuard _usage;
    private readonly LearnerContextBuilder _context;
    private readonly TutoringSettings _settings;
    private readonly ILogger<RecommendationService> _logger;

    public RecommendationService(
        IAiTutorClient ai,
        AiUsageGuard usage,
        LearnerContextBuilder context,
        IOptions<TutoringSettings> settings,
        ILogger<RecommendationService> logger)
    {
        _ai = ai;
        _usage = usage;
        _context = context;
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task<HomeRecommendationsDto> GetHomeAsync(
        Guid userId, string? language = null, CancellationToken cancellationToken = default)
    {
        var resolved = AiTutorLanguages.Normalize(language);

        var snapshot = await _context.BuildAsync(userId, resolved, cancellationToken);
        var evidence = await _context.BuildEvidenceAsync(snapshot, cancellationToken);

        // Everything below needs these anyway, and the fallback needs nothing else —
        // which is what makes the fallback free rather than a second round of queries.
        var gap = evidence.KnowledgeGaps.FirstOrDefault();

        if (!_ai.IsConfigured)
            return LocalHome(snapshot, evidence, gap, resolved);

        var budget = await _usage.TryClaimAsync(userId, AiFeatures.HomeRecommendation, cancellationToken);

        if (!budget.IsAllowed)
        {
            // A home screen must not show a quota message. The child did nothing
            // wrong by opening the app, so the local rules answer instead.
            _logger.LogDebug("The home-recommendation budget is spent; using the local rules.");
            return LocalHome(snapshot, evidence, gap, resolved);
        }

        AiHomeRecommendationResponse? response;

        try
        {
            response = await _ai.GetHomeRecommendationAsync(
                new AiHomeRecommendationRequest
                {
                    Context = BuildContext(snapshot, evidence, LearnerPseudonymScopes.HomeRecommendation),
                    // Always 1, deliberately. It only changes the mission's REASON
                    // text — 0 turns it into "just for fun" — and the one fact that
                    // would justify 0 is "the child already did something today",
                    // which nothing here can tell us: a streak says they were active
                    // on SOME day, not today. Guessing from a streak made almost
                    // every mission read as optional, which is the opposite of what a
                    // daily goal is for. Wire this to the real daily-goal state when
                    // one exists.
                    DailyGoalRemaining = 1
                },
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The home-recommendation call failed; using the local rules.");
            return LocalHome(snapshot, evidence, gap, resolved);
        }

        // The local rules are pure and cost nothing more to run: they are what a card the
        // service got wrong (an unknown activity, a lab card with no lab target) is replaced
        // with, slot by slot, rather than failing the whole home screen.
        var local = LocalHome(snapshot, evidence, gap, resolved);

        return new HomeRecommendationsDto
        {
            ContinueLearning = Rewrite(response.ContinueLearning, snapshot, evidence, gap, resolved, isMission: false, _logger)
                ?? local.ContinueLearning,
            DailyMission = Rewrite(response.DailyMission, snapshot, evidence, gap, resolved, isMission: true, _logger)
                ?? local.DailyMission,
            IsFallback = false,
            Language = resolved
        };
    }

    public async Task<GameRecommendationDto> GetGameAsync(
        Guid userId, string? language = null, CancellationToken cancellationToken = default)
    {
        var resolved = AiTutorLanguages.Normalize(language);

        var snapshot = await _context.BuildAsync(userId, resolved, cancellationToken);
        var evidence = await _context.BuildEvidenceAsync(snapshot, cancellationToken);

        var gap = evidence.KnowledgeGaps.FirstOrDefault();

        if (!_ai.IsConfigured)
            return LocalGame(snapshot, evidence, gap, resolved);

        var budget = await _usage.TryClaimAsync(userId, AiFeatures.GameRecommendation, cancellationToken);

        if (!budget.IsAllowed)
            return LocalGame(snapshot, evidence, gap, resolved);

        AiGameRecommendationResponse? response;

        try
        {
            response = await _ai.GetGameRecommendationAsync(
                new AiGameRecommendationRequest
                {
                    Context = BuildContext(snapshot, evidence, LearnerPseudonymScopes.GameRecommendation)
                },
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The game-recommendation call failed; using the local rules.");
            return LocalGame(snapshot, evidence, gap, resolved);
        }

        // The service's selection logic is undocumented, so an unrecognised game
        // type is treated as no recommendation rather than passed on as a game the
        // app has no screen for.
        if (!AiGameTypes.All.Contains(response.GameType))
        {
            _logger.LogWarning(
                "The AI service recommended an unknown game type {GameType}; using the local rules instead.",
                response.GameType);

            return LocalGame(snapshot, evidence, gap, resolved);
        }

        var concept = FirstNonEmpty(
            response.TargetConcept, gap, snapshot.Journey.CurrentLesson?.Title,
            TutoringMessages.StartingConcept(resolved));

        return new GameRecommendationDto
        {
            GameType = response.GameType,
            TargetConcept = concept,
            Reason = TutoringMessages.GameReason(resolved, gap is not null, concept),
            NextAction = response.NextAction is "practice" ? "practice" : "play_game",
            IsFallback = false,
            Language = resolved
        };
    }

    /// <summary>
    /// The learner picture both endpoints send. Every field comes from our data, and
    /// the id is a per-purpose pseudonym — the home scope and the game scope produce
    /// different ids for the same child, so the receiver cannot join them.
    /// </summary>
    private AiLearningContext BuildContext(
        LearnerSnapshot snapshot, LearnerEvidence evidence, string pseudonymScope) =>
        new()
        {
            // Not serialized: the external service's schemas have no such field. It is
            // what the direct Claude path builds its system prompt from — a child gets
            // the child rules, a university student gets the rigorous ones.
            Audience = snapshot.Audience,
            LearnerId = _context.PseudonymFor(snapshot.UserId, pseudonymScope),
            Age = snapshot.Age,
            LearningLevel = snapshot.LearningLevel,
            Xp = snapshot.Rewards.LifetimeSparks,
            StreakDays = snapshot.Rewards.CurrentStreakDays,
            CurrentLesson = AiPayloadLimits.Text(snapshot.Journey.CurrentLesson?.Title, 200),
            // The service quotes this back verbatim in the card it returns, so it
            // must be something a child could read: "3/5", not an internal cursor.
            LessonProgress = AiPayloadLimits.Text(snapshot.Journey.ProgressLabel, 100),
            LessonHistory = AiPayloadLimits.RecentItems(snapshot.Journey.RecentLessonTitles, 10),
            PreviousMistakes = AiPayloadLimits.RecentItems(snapshot.RecentMistakes, 20, 100),
            // Weakest first: the endpoint reads the FIRST gap and ignores the rest.
            KnowledgeGaps = AiPayloadLimits.LeadingItems(evidence.KnowledgeGaps, 20, 100),
            Signals = evidence.Signals
                .Take(_settings.EffectiveSignalItems)
                .Select(s => new AiLearningSignal
                {
                    Concept = AiPayloadLimits.Text(s.Concept, 100),
                    Correct = s.Correct,
                    HintCount = AiPayloadLimits.Clamp(s.HintsUsed, 0, 20),
                    AttemptNumber = AiPayloadLimits.Clamp(s.AttemptNumber, 1, 100),
                    ActivityType = AiActivityTypes.Quiz,
                    Result = s.Correct ? AiSignalResults.Correct : AiSignalResults.Incorrect
                })
                .ToList(),
            // Newest first, "game_type: concept" — enough for the rule "don't offer the
            // game they just played" and for the model to see what was drilled.
            GameHistory = AiPayloadLimits.LeadingItems(
                evidence.Games
                    .Where(g => g.Mode == GameModesForAi.Game)
                    .Select(g => string.IsNullOrWhiteSpace(g.Concept) ? g.GameType : $"{g.GameType}: {g.Concept}")
                    .ToList(),
                20, 100),
            PracticeHistory = AiPayloadLimits.LeadingItems(
                evidence.Games
                    .Where(g => g.Mode == GameModesForAi.Practice)
                    .Select(g => string.IsNullOrWhiteSpace(g.Concept) ? g.GameType : g.Concept!)
                    .ToList(),
                20, 100),
            // Only the errors that EARNED a lab mission (relevance ≥ threshold), most relevant
            // first. The home rule on both paths still reads presence, so filtering here is
            // what turns "any lab error wins" into "a relevant lab error wins" everywhere.
            LabErrors = evidence.Lab.Relevant.Take(20).Select(e => e.Error.Code).ToList(),
            // Every recent error with what it was scored on — the same facts the direct
            // path's game prompt lists, so the FastAPI service is told them too.
            LabErrorDetails = evidence.Lab.ToWireDetails()
        };

    /// <summary>
    /// Keeps the service's DECISION and replaces its words — or returns null when the
    /// decision cannot be honoured, and the caller uses the local card instead.
    ///
    /// Its title and reason are English and hard-coded; its concept and activity type are
    /// machine-readable and are what it was actually asked to decide. So those are kept and
    /// the sentence is written in the child's language around them. The next action is NOT
    /// taken from the service: it is the one the activity implies
    /// (<see cref="AiHomeActivityTypes.NextActionFor"/>), because a lab card whose button
    /// starts a challenge is the bug this check exists for.
    ///
    /// Null for an activity type the app has no screen for, and for a lab card when no lab
    /// error is relevant enough to target — the service only sees errors that are, so that
    /// would mean it is not applying the documented rule.
    /// </summary>
    internal static HomeCardDto? Rewrite(
        AiHomeRecommendation card,
        LearnerSnapshot snapshot,
        LearnerEvidence evidence,
        string? gap,
        string language,
        bool isMission,
        ILogger logger)
    {
        var activityType = string.IsNullOrWhiteSpace(card.ActivityType)
            ? AiHomeActivityTypes.Lesson
            : card.ActivityType.Trim().ToLowerInvariant();

        var nextAction = AiHomeActivityTypes.NextActionFor(activityType);

        if (nextAction is null)
        {
            logger.LogWarning(
                "The AI service returned an unknown home activity type; using the local rules for that card.");
            return null;
        }

        if (!string.IsNullOrWhiteSpace(card.NextAction)
            && !string.Equals(card.NextAction.Trim(), nextAction, StringComparison.OrdinalIgnoreCase))
            logger.LogInformation(
                "The AI service paired activity {Activity} with next action {Given}; sending {Expected} instead.",
                activityType, SafeEnum(card.NextAction), nextAction);

        if (activityType == AiHomeActivityTypes.Lab)
        {
            if (evidence.Lab.Target is not { } target)
            {
                logger.LogWarning(
                    "The AI service chose a lab card with no relevant lab error to target; using the local rules for that card.");
                return null;
            }

            return LabCard(target, language, isMission);
        }

        var lessonTitle = snapshot.Journey.CurrentLesson?.Title;

        var concept = FirstNonEmpty(
            card.TargetConcept, gap, lessonTitle, TutoringMessages.StartingConcept(language));

        // A card that opens a lesson needs the lesson's id, which the service never
        // had: it deals in concept names. Resolved here, and only when the card
        // really is about the lesson the child is on.
        var lessonId = activityType == AiHomeActivityTypes.Lesson ? snapshot.Journey.CurrentLesson?.Id : null;

        var title = isMission
            ? TutoringMessages.MissionTitle(language, concept)
            : activityType == AiHomeActivityTypes.Practice
                ? TutoringMessages.ReviewTitle(language, concept)
                : TutoringMessages.ContinueTitle(language, lessonTitle, concept);

        var reason = isMission
            ? TutoringMessages.MissionReason(language, gap is not null, goalRemaining: true)
            : activityType == AiHomeActivityTypes.Practice
                ? TutoringMessages.ReviewReason(language)
                : TutoringMessages.ContinueReason(language, snapshot.Journey.ProgressLabel);

        return new HomeCardDto
        {
            Action = string.IsNullOrWhiteSpace(card.Action)
                ? (isMission ? "daily_mission" : "continue_learning")
                : card.Action,
            Title = title,
            TargetConcept = concept,
            ActivityType = activityType,
            Reason = reason,
            NextAction = nextAction,
            LessonId = lessonId
        };
    }

    /// <summary>
    /// The lab card, the same from every path: it names the FAULT to practise — the most
    /// relevant stored error — not the knowledge gap. Its concept is the fault's catalogue
    /// concept, and the attempt id lets the app reopen that circuit and report the fix.
    /// </summary>
    internal static HomeCardDto LabCard(LabErrorInsight target, string language, bool isMission = true)
    {
        var label = target.Error.Label(language == AiTutorLanguages.English);

        return new HomeCardDto
        {
            Action = isMission ? "daily_mission" : "continue_learning",
            Title = TutoringMessages.LabMissionTitle(language),
            TargetConcept = target.Error.Concept,
            ActivityType = AiHomeActivityTypes.Lab,
            Reason = TutoringMessages.LabMissionReason(language, label),
            NextAction = AiHomeNextActions.StartLab,
            TargetErrorCode = target.Error.Code,
            TargetErrorTitle = label,
            TargetErrorSeverity = target.Error.Severity,
            TargetAttemptId = target.LatestAttemptId
        };
    }

    /// <summary>
    /// Our own implementation of the documented home rules, used whenever the
    /// service cannot be reached.
    ///
    /// It is a faithful copy on purpose — same gap precedence, same activity choice,
    /// same next action — so a child cannot tell from the cards whether the AI
    /// service was up. Only <c>isFallback</c> says so, for us.
    /// </summary>
    internal static HomeRecommendationsDto LocalHome(
        LearnerSnapshot snapshot, LearnerEvidence evidence, string? gap, string language)
    {
        var lessonTitle = snapshot.Journey.CurrentLesson?.Title;
        var concept = FirstNonEmpty(gap, lessonTitle, TutoringMessages.StartingConcept(language));

        var hasLessonInProgress =
            !string.IsNullOrWhiteSpace(lessonTitle) && !string.IsNullOrWhiteSpace(snapshot.Journey.ProgressLabel);

        var continueCard = hasLessonInProgress
            ? new HomeCardDto
            {
                Action = "continue_learning",
                Title = TutoringMessages.ContinueTitle(language, lessonTitle, concept),
                TargetConcept = concept,
                ActivityType = AiHomeActivityTypes.Lesson,
                Reason = TutoringMessages.ContinueReason(language, snapshot.Journey.ProgressLabel),
                NextAction = "continue",
                LessonId = snapshot.Journey.CurrentLesson?.Id
            }
            : gap is not null
                ? new HomeCardDto
                {
                    Action = "continue_learning",
                    Title = TutoringMessages.ReviewTitle(language, gap),
                    TargetConcept = gap,
                    ActivityType = AiHomeActivityTypes.Practice,
                    Reason = TutoringMessages.ReviewReason(language),
                    NextAction = "practice"
                }
                : new HomeCardDto
                {
                    Action = "continue_learning",
                    Title = TutoringMessages.ContinueTitle(language, lessonTitle, concept),
                    TargetConcept = concept,
                    ActivityType = AiHomeActivityTypes.Lesson,
                    Reason = TutoringMessages.ContinueReason(language, null),
                    NextAction = "continue",
                    LessonId = snapshot.Journey.CurrentLesson?.Id
                };

        // The documented precedence, the same as HomeRecommendationRules: a RELEVANT lab
        // error (relevance ≥ Tutoring:LabErrorRelevanceThreshold) wins, then a gap, then a
        // challenge. It used to be any lab error at all.
        var missionActivity = evidence.Lab.Target is not null ? AiHomeActivityTypes.Lab
            : gap is not null ? AiHomeActivityTypes.Game
            : AiHomeActivityTypes.Challenge;

        var mission = evidence.Lab.Target is { } target
            ? LabCard(target, language)
            : new HomeCardDto
            {
                Action = "daily_mission",
                Title = TutoringMessages.MissionTitle(language, concept),
                TargetConcept = concept,
                ActivityType = missionActivity,
                Reason = TutoringMessages.MissionReason(language, gap is not null, goalRemaining: true),
                NextAction = DefaultNextAction(missionActivity)
            };

        return new HomeRecommendationsDto
        {
            ContinueLearning = continueCard,
            DailyMission = mission,
            IsFallback = true,
            Language = language
        };
    }

    /// <summary>
    /// The local game choice (<see cref="LocalGameRules"/>): a relevant lab error asks for a
    /// circuit game, a gap for a drill, otherwise a keep-it-sharp game — and never the game
    /// just played when another fits. Deliberately simple and explainable: inventing a
    /// cleverer rule than the service's own undocumented one would be guessing twice.
    /// </summary>
    private static GameRecommendationDto LocalGame(
        LearnerSnapshot snapshot, LearnerEvidence evidence, string? gap, string language)
    {
        var lab = evidence.Lab.Target;

        // Games arrive newest first (ILearnerGameHistory), so the first is the one just played.
        var choice = LocalGameRules.Choose(
            hasRelevantLabError: lab is not null,
            hasGap: gap is not null,
            lastGameType: evidence.Games.FirstOrDefault()?.GameType);

        var concept = choice.Focus == LocalGameFocus.LabError
            ? FirstNonEmpty(lab!.Error.Concept, gap, snapshot.Journey.CurrentLesson?.Title, TutoringMessages.StartingConcept(language))
            : FirstNonEmpty(gap, snapshot.Journey.CurrentLesson?.Title, TutoringMessages.StartingConcept(language));

        return new GameRecommendationDto
        {
            GameType = choice.GameType,
            TargetConcept = concept,
            Reason = choice.Focus == LocalGameFocus.LabError
                ? TutoringMessages.LabGameReason(language, lab!.Error.Label(language == AiTutorLanguages.English))
                : TutoringMessages.GameReason(language, gap is not null, concept),
            NextAction = "play_game",
            IsFallback = true,
            Language = language
        };
    }

    /// <summary>The single pairing table (<see cref="AiHomeActivityTypes.NextActionFor"/>), shared with every path.</summary>
    private static string DefaultNextAction(string activityType) => HomeRecommendationRules.DefaultNextAction(activityType);

    /// <summary>An enum value from the service, made safe to log: short, identifier characters only.</summary>
    private static string SafeEnum(string value) =>
        new(value.Trim().Take(30).Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());

    private static string FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim() ?? string.Empty;
}

/// <summary>
/// The two game modes as Gamification stores them (GameSessions.Mode). Repeated here
/// rather than referenced, because Tutoring must not depend on GamificationBL; the
/// values are part of the ILearnerGameHistory contract.
/// </summary>
internal static class GameModesForAi
{
    public const string Game = "game";
    public const string Practice = "practice";
}
