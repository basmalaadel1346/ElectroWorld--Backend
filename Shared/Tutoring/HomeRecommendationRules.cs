using Shared.Tutoring.Contracts;

namespace Shared.Tutoring;

/// <summary>
/// The home-screen rules, as documented for <c>POST /api/home/recommendation</c>,
/// implemented once.
///
/// That endpoint is the only one of the seven that runs no model — it is a handful
/// of if-statements over the learner context. Which means the direct path has
/// nothing to ask a model: calling Claude to re-derive "they have a lesson in
/// progress, so offer to resume it" would spend money to get a less reliable
/// version of a rule we already know.
///
/// So this class lives in Shared and both paths use it: the FastAPI client sends
/// the request and the service applies these rules; the direct client applies them
/// here. The two produce the same four fields that matter —
/// <c>target_concept</c>, <c>activity_type</c>, <c>action</c> and
/// <c>next_action</c> — and the Tutoring module writes the learner-facing sentence
/// around them in the learner's own language either way. Nothing downstream can
/// tell which path answered, which is exactly the promise the dual architecture
/// makes.
///
/// The English <c>title</c> and <c>reason</c> are filled in to match the service's
/// shape, and are discarded by the Tutoring module in both cases: it localizes
/// them itself rather than showing an Arabic-speaking learner an English card.
/// </summary>
public static class HomeRecommendationRules
{
    /// <summary>The two cards, from one learner context. Pure: no clock, no I/O, no randomness.</summary>
    public static AiHomeRecommendationResponse Apply(AiHomeRecommendationRequest request)
    {
        var context = request.Context ?? new AiLearningContext();
        var gap = ResolveGap(context);

        var lesson = Trimmed(context.CurrentLesson);
        var progress = Trimmed(context.LessonProgress);

        // "Resume" needs both: a lesson AND somewhere to resume it from. A lesson with
        // no progress label is a lesson they have not started, which is a "continue",
        // not a "resume".
        var canResume = lesson is not null && progress is not null;

        var continueCard = canResume
            ? Card(
                action: "continue_learning",
                title: $"Resume: {lesson}",
                concept: lesson!,
                activityType: AiHomeActivityTypes.Lesson,
                reason: $"You are {progress} of the way through this lesson.")
            : gap is not null
                ? Card(
                    action: "continue_learning",
                    title: $"Review: {gap}",
                    concept: gap,
                    activityType: AiHomeActivityTypes.Practice,
                    reason: "A short review will make the next lesson easier.")
                : Card(
                    action: "continue_learning",
                    title: lesson is null ? "Start learning" : $"Continue: {lesson}",
                    concept: lesson ?? string.Empty,
                    activityType: AiHomeActivityTypes.Lesson,
                    reason: "Pick up where you left off.");

        // Presence of lab_errors decides it — the documented rule — but since 2026-10-05
        // the list only holds errors that passed the relevance threshold (the Tutoring
        // module filters it before either path sees it). So "a relevant lab error beats a
        // gap and a challenge" is the rule on both paths, and a single low-severity slip
        // a week ago no longer hijacks every mission.
        var labTarget = context.LabErrors.Select(Trimmed).FirstOrDefault(c => c is not null);

        var missionActivity =
            labTarget is not null ? AiHomeActivityTypes.Lab
            : gap is not null ? AiHomeActivityTypes.Game
            : AiHomeActivityTypes.Challenge;

        // A lab mission is about the fault, not the gap: its concept is the target error's
        // catalogue concept when the details say what it is.
        var missionConcept = labTarget is not null
            ? LabConcept(context, labTarget) ?? gap ?? lesson ?? string.Empty
            : gap ?? lesson ?? string.Empty;

        var missionReason = request.DailyGoalRemaining <= 0
            ? "Today's goal is done — this one is just for fun."
            : labTarget is not null
                ? "Your last circuit still has a fault to fix."
                : gap is not null
                    ? $"A few minutes on {missionConcept} today."
                    : "Today's challenge.";

        var mission = Card(
            action: "daily_mission",
            title: missionConcept.Length == 0 ? "Today's mission" : $"Mission: {missionConcept}",
            concept: missionConcept,
            activityType: missionActivity,
            reason: missionReason);

        return new AiHomeRecommendationResponse
        {
            LearnerId = context.LearnerId,
            ContinueLearning = continueCard,
            DailyMission = mission
        };
    }

    /// <summary>
    /// The weakest concept: the first explicit knowledge gap, or — when none was
    /// supplied — the first thing they got wrong in the recent signals.
    ///
    /// Explicit gaps come first because they are computed from the whole history,
    /// while a signal is one answer. Deriving from signals is the documented
    /// fallback, not an improvement on it.
    /// </summary>
    public static string? ResolveGap(AiLearningContext context)
    {
        var explicitGap = context.KnowledgeGaps.Select(Trimmed).FirstOrDefault(g => g is not null);

        if (explicitGap is not null)
            return explicitGap;

        return context.Signals
            .Where(s => !s.Correct)
            .Select(s => Trimmed(s.Concept))
            .FirstOrDefault(c => c is not null);
    }

    /// <summary>
    /// The next action an activity implies. Delegates to the single pairing table, so this
    /// class cannot drift from the local fallback or from the check on the FastAPI answer.
    /// An unknown activity gets <c>start_challenge</c>, the most generic button.
    /// </summary>
    public static string DefaultNextAction(string activityType) =>
        AiHomeActivityTypes.NextActionFor(activityType) ?? AiHomeNextActions.StartChallenge;

    private static string? LabConcept(AiLearningContext context, string code) =>
        Trimmed(context.LabErrorDetails?
            .FirstOrDefault(d => string.Equals(d.Code, code, StringComparison.OrdinalIgnoreCase))?
            .Concept);

    private static AiHomeRecommendation Card(
        string action,
        string title,
        string concept,
        string activityType,
        string reason) => new()
        {
            Action = action,
            Title = title,
            TargetConcept = concept,
            ActivityType = activityType,
            Reason = reason,
            NextAction = DefaultNextAction(activityType)
        };

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
