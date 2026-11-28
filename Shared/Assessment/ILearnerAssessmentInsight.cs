namespace Shared.Assessment;

/// <summary>
/// What the Assessment module can tell another module about how a learner is
/// doing, in the vocabulary a tutor needs: what they keep getting wrong, and what
/// they have not mastered.
///
/// Read-only and topic-level on purpose. A tutoring prompt needs "this child
/// struggles with LED polarity", not their attempt history — and the less of that
/// history leaves this module, the less of it can end up in an outbound payload.
/// </summary>
public interface ILearnerAssessmentInsight
{
    /// <summary>
    /// Topics the learner has answered wrong recently, most recent first. Named
    /// topics only: a wrong answer on a question with no topic has nothing to call
    /// itself, and "you got question 412 wrong" is no use in a prompt.
    /// </summary>
    Task<IReadOnlyList<string>> GetRecentMistakeTopicsAsync(
        Guid userId, int maxTopics = 10, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Topics the learner has practised but not mastered, weakest first — the
    /// knowledge gaps a recommendation should target. Topics never practised are
    /// excluded: a gap is something you tried and did not get, not something you
    /// have not met yet.
    /// </summary>
    Task<IReadOnlyList<string>> GetKnowledgeGapsAsync(
        Guid userId, int maxTopics = 10, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The learner's recent answers as evidence, newest last. Feeds the AI's
    /// <c>signals</c>, which is how the recommendation endpoints derive a gap when
    /// none is supplied explicitly.
    /// </summary>
    Task<IReadOnlyList<LearnerAnswerSignal>> GetRecentSignalsAsync(
        Guid userId, int maxSignals = 50, string? language = null, CancellationToken cancellationToken = default);
}

/// <param name="Concept">The topic name, in the requested language.</param>
/// <param name="Correct">Whether the answer was right.</param>
/// <param name="HintsUsed">Hints the learner had seen on that question.</param>
/// <param name="AttemptNumber">1 for a first attempt, higher for a retry.</param>
public sealed record LearnerAnswerSignal(
    string Concept,
    bool Correct,
    int HintsUsed,
    int AttemptNumber);
