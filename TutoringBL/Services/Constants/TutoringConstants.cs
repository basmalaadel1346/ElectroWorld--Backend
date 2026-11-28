namespace TutoringBL.Services.Constants;

/// <summary>
/// The features a learner's AI budget is tracked against. One budget per feature
/// rather than one overall, so a child exhausting the tutor cannot also lose their
/// circuit hints — and so a runaway loop on one endpoint is visible as that
/// endpoint.
/// </summary>
public static class AiFeatures
{
    public const string Tutor = "Tutor";
    public const string Conversation = "Conversation";
    public const string CircuitHints = "CircuitHints";
    public const string ProjectHelp = "ProjectHelp";
    public const string HomeRecommendation = "HomeRecommendation";
    public const string GameRecommendation = "GameRecommendation";

    public static readonly IReadOnlyList<string> All =
        [Tutor, Conversation, CircuitHints, ProjectHelp, HomeRecommendation, GameRecommendation];
}

/// <summary>Mirrors CK_TutorConversations_Status.</summary>
public static class ConversationStatuses
{
    /// <summary>Accepting turns. At most one per learner.</summary>
    public const string Active = "Active";

    /// <summary>Ended — the AI said finish, or the turn cap was reached.</summary>
    public const string Finished = "Finished";

    /// <summary>Left idle past the timeout, or displaced by a new dialogue.</summary>
    public const string Abandoned = "Abandoned";
}

/// <summary>Why a tutoring answer is not a real answer. Returned to the client as a code.</summary>
public static class TutorOutcomes
{
    /// <summary>A genuine answer from the model.</summary>
    public const string Answered = "Answered";

    /// <summary>
    /// The service declined deliberately — the question was unsafe or outside
    /// electronics. This is a correct answer to a wrong question, not a failure,
    /// and the text explains itself to the child.
    /// </summary>
    public const string Refused = "Refused";

    /// <summary>
    /// The model or the service failed and we are showing our own message. The
    /// child may retry.
    /// </summary>
    public const string Unavailable = "Unavailable";

    /// <summary>The learner has spent their allowance. Retry later, not now.</summary>
    public const string QuotaExceeded = "QuotaExceeded";

    /// <summary>The feature is not configured in this deployment.</summary>
    public const string NotConfigured = "NotConfigured";
}
