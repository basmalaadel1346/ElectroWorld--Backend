using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Assessment;
using Shared.Content;
using Shared.Gamification;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;
using Shared.Users;
using TutoringBL.Services.CircuitLab;

namespace TutoringBL.Services;

/// <summary>
/// Assembles everything the AI service is told about a learner, from our own data.
///
/// **This class is the security boundary of the whole tutoring feature.** The AI
/// schemas accept a learner's age, learning level, history, mistakes, streak and
/// id — and a client that could fill any of those could rewrite who the model
/// thinks it is talking to. A child who sets <c>age: 14</c> gets explanations
/// pitched past them; one who sets <c>learning_level: 2</c> skips the scaffolding;
/// one who sets another child's <c>learner_id</c> pollutes their recommendations.
///
/// So the rule is absolute: **the only thing a request may contribute is the
/// child's own words** (a question, an answer, a project note). Every other field
/// on every outbound payload is built here, keyed by the user id from the token.
///
/// It also never throws. Each source is optional context, and a streak that could
/// not be read must not cost a child their answer — a thinner prompt is always
/// better than no answer.
/// </summary>
public sealed class LearnerContextBuilder
{
    private readonly ILearnerProfile _learners;
    private readonly ILearnerEnrollment _enrollment;
    private readonly ILearnerProgressReader _progress;
    private readonly ILearnerAssessmentInsight _insight;
    private readonly ILearnerRewardsReader _rewards;
    private readonly ILessonMaterial _material;
    private readonly ILearnerPseudonym _pseudonyms;
    private readonly ILearnerGameHistory _games;
    private readonly CircuitLabContextBuilder _lab;
    private readonly TutoringSettings _settings;
    private readonly ILogger<LearnerContextBuilder> _logger;

    public LearnerContextBuilder(
        ILearnerProfile learners,
        ILearnerEnrollment enrollment,
        ILearnerProgressReader progress,
        ILearnerAssessmentInsight insight,
        ILearnerRewardsReader rewards,
        ILessonMaterial material,
        ILearnerPseudonym pseudonyms,
        ILearnerGameHistory games,
        CircuitLabContextBuilder lab,
        IOptions<TutoringSettings> settings,
        ILogger<LearnerContextBuilder> logger)
    {
        _learners = learners;
        _enrollment = enrollment;
        _progress = progress;
        _insight = insight;
        _rewards = rewards;
        _material = material;
        _pseudonyms = pseudonyms;
        _games = games;
        _lab = lab;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>
    /// The facts every outbound payload is built from. One read of each source, so
    /// a tutoring call costs a fixed number of queries whatever it ends up sending.
    /// </summary>
    public async Task<LearnerSnapshot> BuildAsync(
        Guid userId, string language, CancellationToken cancellationToken = default)
    {
        var age = await SafeAsync(
            () => _learners.GetAgeAsync(userId, cancellationToken), (int?)null, "age");

        var journey = await SafeAsync(
            () => _progress.GetJourneyAsync(userId, _settings.EffectiveLessonHistoryItems, cancellationToken),
            LearnerJourney.Empty, "journey");

        var mistakes = await SafeAsync(
            () => _insight.GetRecentMistakeTopicsAsync(
                userId, _settings.EffectiveMistakeItems, language, cancellationToken),
            (IReadOnlyList<string>)[], "mistakes");

        var rewards = await SafeAsync(
            () => _rewards.GetSnapshotAsync(userId, cancellationToken),
            LearnerRewardsSnapshot.None, "rewards");

        // Which curriculum they are in decides which of the two prompt profiles the
        // direct path uses, so it is read here with everything else rather than by the
        // client — the client must never learn anything about a learner that did not
        // come through this class.
        var enrollment = await SafeAsync(
            () => _enrollment.GetCurrentAsync(userId, cancellationToken),
            (LearnerEnrollmentSummary?)null, "enrolment");

        return new LearnerSnapshot(
            UserId: userId,
            Language: AiTutorLanguages.Normalize(language),
            Age: AiPayloadLimits.Age(age),
            // Derived, never accepted: levels 1 and 2 are "beginner" and "beyond",
            // and finishing a level's worth of lessons is the honest signal for it.
            LearningLevel: DeriveLearningLevel(journey),
            Journey: journey,
            RecentMistakes: mistakes,
            Rewards: rewards,
            Audience: BuildAudience(enrollment, age, journey));
    }

    /// <summary>
    /// The audience facts the direct Claude path builds its system prompt from.
    ///
    /// Note <c>LearnerAge</c>: it carries the learner's REAL age, while
    /// <c>LearnerSnapshot.Age</c> is clamped to 6–14 because the external service's
    /// schema refuses anything else. A twenty-year-old studying Control 2 would
    /// otherwise reach the prompt as a fourteen-year-old, and be taught like one —
    /// and so would a 15-year-old Child account (Child is 6–15), whose direct-path
    /// profile has its own wording for 14–15.
    /// </summary>
    private static AiAudienceHint BuildAudience(
        LearnerEnrollmentSummary? enrollment, int? realAge, LearnerJourney journey)
    {
        var audience = AiAudiences.FromLearnerType(enrollment?.LearnerType);

        return new AiAudienceHint
        {
            Audience = audience,
            LearnerAge = realAge,
            TrackCode = enrollment?.TrackCode,
            TrackTitle = enrollment?.TrackTitle,
            // For a university track a level IS a chapter, so the level the current
            // lesson sits in is the chapter they are working through. A child's tracks
            // have no chapters, and sending a level title as one would only mislead.
            ChapterTitle = audience == AiAudiences.UniversityStudent
                ? journey.CurrentLesson?.LevelTitle
                : null,
            ChapterSource = audience == AiAudiences.UniversityStudent
                ? AiChapterSources.Normalize(journey.CurrentChapterSource)
                : null
        };
    }

    /// <summary>
    /// The extra facts only the recommendation endpoints need: knowledge gaps, recent
    /// answer signals, games and the scored lab context. Split out because the tutor
    /// endpoints do not use them and would pay the queries for nothing.
    ///
    /// Takes the snapshot because the lab errors are scored against what the learner is
    /// working on NOW — their current lesson and their weakest gap — and an error from the
    /// lesson in front of them matters more than one from last week's.
    /// </summary>
    public async Task<LearnerEvidence> BuildEvidenceAsync(
        LearnerSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var userId = snapshot.UserId;
        var language = snapshot.Language;

        var gaps = await SafeAsync(
            () => _insight.GetKnowledgeGapsAsync(userId, 20, language, cancellationToken),
            (IReadOnlyList<string>)[], "knowledge gaps");

        var signals = await SafeAsync(
            () => _insight.GetRecentSignalsAsync(
                userId, _settings.EffectiveSignalItems, language, cancellationToken),
            (IReadOnlyList<LearnerAnswerSignal>)[], "signals");

        var games = await SafeAsync(
            () => _games.GetRecentAsync(userId, _settings.EffectiveRecentGameItems, cancellationToken),
            (IReadOnlyList<LearnerGamePlayed>)[], "game history");

        var lab = await SafeAsync(
            () => _lab.BuildAsync(
                userId, snapshot.Journey.CurrentLesson?.Title, gaps.FirstOrDefault(), cancellationToken),
            CircuitLabContext.Empty, "lab errors");

        return new LearnerEvidence(gaps, signals, games, lab);
    }

    /// <summary>
    /// The title of the lesson the learner is on, or null. One of the two things a circuit
    /// attempt's <c>concept</c> may be (the other is a catalogue concept).
    /// </summary>
    public async Task<string?> GetCurrentLessonTitleAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var journey = await SafeAsync(
            () => _progress.GetJourneyAsync(userId, 0, cancellationToken), LearnerJourney.Empty, "journey");

        return journey.CurrentLesson?.Title;
    }

    /// <summary>
    /// The lesson's material as the AI's <c>lesson_content</c>, or null when there
    /// is no published lesson to describe.
    ///
    /// Every field is clamped to the documented limit before it leaves: the service
    /// answers 422 on an over-long title, and a 422 caused by a long lesson name
    /// would surface to the child as a failed question.
    /// </summary>
    public async Task<AiLessonContent?> BuildLessonContentAsync(
        Guid userId, int? lessonId, CancellationToken cancellationToken = default)
    {
        if (lessonId is not int id)
            return null;

        // Material only for a lesson THIS learner may see: a lesson id of an archived chapter
        // they never started is explained no more than a draft is.
        var material = await SafeAsync(
            () => _material.GetAsync(id, userId, cancellationToken), (LessonMaterial?)null, "lesson material");

        if (material is null)
            return null;

        return new AiLessonContent
        {
            Id = material.LessonId,
            LevelId = material.LevelId,
            Title = AiPayloadLimits.OptionalText(material.Title, 200),
            Description = AiPayloadLimits.OptionalText(material.Description, 1_000),
            // 50 is the schema's ceiling; the service reads the first 20, so the
            // order the child reads them in is the order that matters.
            Contents = material.Blocks
                .Take(50)
                .Select(b => new AiLessonContentItem
                {
                    Id = b.Id,
                    ContentTypeName = AiPayloadLimits.OptionalText(b.ContentTypeName, 50),
                    Content = AiPayloadLimits.OptionalText(b.Text, 5_000)
                    // MediaUrl is left unset on purpose: the service does not put it
                    // in the prompt, and our media paths are server-relative — it
                    // could not fetch them and we would only be leaking our layout.
                })
                .ToList()
        };
    }

    /// <summary>
    /// Just the audience facts, for the callers that need nothing else.
    ///
    /// The circuit-hints endpoint is the reason this exists: it sends a pseudonym, a
    /// concept and a list of simulator error codes, and needs none of the history,
    /// mistakes or rewards a full snapshot pays four queries for. Two reads instead
    /// of six, for the one thing it does need — who it is talking to.
    /// </summary>
    public async Task<AiAudienceHint> BuildAudienceAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var age = await SafeAsync(
            () => _learners.GetAgeAsync(userId, cancellationToken), (int?)null, "age");

        var enrollment = await SafeAsync(
            () => _enrollment.GetCurrentAsync(userId, cancellationToken),
            (LearnerEnrollmentSummary?)null, "enrolment");

        // No journey, so no chapter: the hint is about the circuit in front of them,
        // and claiming to know which chapter they are on would be a guess.
        return BuildAudience(enrollment, age, LearnerJourney.Empty);
    }

    /// <summary>The learner's pseudonym for one outbound purpose. Never their user id.</summary>
    public string PseudonymFor(Guid userId, string scope) => _pseudonyms.For(userId, scope);

    /// <summary>
    /// Learning level 1 or 2, derived from how far the learner has actually got.
    ///
    /// Derived rather than stored because there is nothing to store it in yet, and
    /// derived rather than accepted because a client-supplied level is a client
    /// choosing its own difficulty. One finished level's worth of lessons is a
    /// defensible line for "past the beginning"; if a real level ever lands on the
    /// learner record, this is the single place to change.
    /// </summary>
    private static int DeriveLearningLevel(LearnerJourney journey) =>
        journey.CompletedCount >= 5 ? 2 : 1;

    /// <summary>
    /// Runs one optional lookup, and on failure logs it and carries on with a
    /// fallback. Context is context: losing a piece of it thins the prompt, while
    /// letting the failure through would cost the child the whole answer.
    /// </summary>
    private async Task<T> SafeAsync<T>(Func<Task<T>> read, T fallback, string what)
    {
        try
        {
            return await read();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "The learner's {What} could not be read for a tutoring request; continuing without it.", what);

            return fallback;
        }
    }
}

/// <summary>
/// One learner, as the AI is allowed to know them. Deliberately small: an age
/// band, a level, what they have studied, what they keep missing, and a streak.
/// No name, no email, no account id, no dates of birth.
/// </summary>
public sealed record LearnerSnapshot(
    Guid UserId,
    string Language,
    int Age,
    int LearningLevel,
    LearnerJourney Journey,
    IReadOnlyList<string> RecentMistakes,
    LearnerRewardsSnapshot Rewards,
    AiAudienceHint Audience);

/// <param name="KnowledgeGaps">Weakest topic first — the recommendation endpoints read the first only.</param>
/// <param name="Signals">Recent answers, oldest first.</param>
/// <param name="Games">Recent finished games, newest first (Gamification.GameSessions).</param>
/// <param name="Lab">Recent circuit faults, aggregated and scored for relevance (Tutoring.CircuitAttemptErrors).</param>
public sealed record LearnerEvidence(
    IReadOnlyList<string> KnowledgeGaps,
    IReadOnlyList<LearnerAnswerSignal> Signals,
    IReadOnlyList<LearnerGamePlayed> Games,
    CircuitLabContext Lab);
