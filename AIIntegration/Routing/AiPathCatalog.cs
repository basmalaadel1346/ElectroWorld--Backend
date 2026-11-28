using AIIntegration.Tutoring;
using Shared.Assessment.AI;
using Shared.Tutoring;
using Shared.Users;

namespace AIIntegration.Routing;

/// <summary>
/// The paths a route can name, as clients: what the routed clients look up for each
/// entry of a route, and for a learner's own key. An interface so the routing rules can
/// be tested with scripted paths and no network.
/// </summary>
internal interface IAiPathCatalog
{
    IAiTutorClient Tutor(string provider);

    IExternalAiProvider Assessment(string provider);

    /// <summary>The tutor client for a learner's key, or null when that key cannot be used.</summary>
    IAiTutorClient? UserTutor(UserAiKeyForTask key);

    /// <summary>The assessment client for a learner's key, or null when that key cannot be used.</summary>
    IExternalAiProvider? UserAssessment(UserAiKeyForTask key);
}

/// <summary>
/// The real catalog: the FastAPI typed clients (transient, so IHttpClientFactory keeps
/// rotating their handlers) and the model-backed paths (<see cref="AiPaths"/>, built once).
/// </summary>
internal sealed class AiPathCatalog : IAiPathCatalog
{
    private readonly AiPaths _paths;
    private readonly HttpAiTutorClient _fastApiTutor;
    private readonly HttpExternalAiProvider _fastApiAssessment;

    public AiPathCatalog(AiPaths paths, HttpAiTutorClient fastApiTutor, HttpExternalAiProvider fastApiAssessment)
    {
        _paths = paths;
        _fastApiTutor = fastApiTutor;
        _fastApiAssessment = fastApiAssessment;
    }

    public IAiTutorClient Tutor(string provider) => provider switch
    {
        AiProviders.FastApi => _fastApiTutor,
        AiProviders.Gemini => _paths.GeminiTutor,
        _ => _paths.ClaudeTutor
    };

    public IExternalAiProvider Assessment(string provider) => provider switch
    {
        AiProviders.FastApi => _fastApiAssessment,
        AiProviders.Gemini => _paths.GeminiAssessment,
        _ => _paths.ClaudeAssessment
    };

    public IAiTutorClient? UserTutor(UserAiKeyForTask key) =>
        _paths.ForUserKey(key) is { } connection ? _paths.TutorFor(connection) : null;

    public IExternalAiProvider? UserAssessment(UserAiKeyForTask key) =>
        _paths.ForUserKey(key) is { } connection ? _paths.AssessmentFor(connection) : null;
}
