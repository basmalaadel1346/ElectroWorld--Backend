using AIIntegration;
using AIIntegration.Routing;
using AIIntegration.Tutoring;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shared.Assessment.AI;
using Shared.Tutoring;
using Shared.Users;

namespace Tutoring.Tests;

/// <summary>
/// Builds the routed AI clients over scripted paths, so the routing rules — order,
/// failover, breakers, audience policy, a learner's own key first — are tested without a
/// network. Production wiring is the same classes with real paths (AiPathCatalog).
/// </summary>
internal static class AiRoutingTestKit
{
    public static AiCircuitBreakerRegistry Breakers(int threshold = 3) => new(threshold, TimeSpan.FromSeconds(60));

    /// <summary>Children: FastApi → Gemini; university students: Gemini — the defaults.</summary>
    public static AiRoutePlan DefaultPlan(bool failover = true) =>
        new([AiProviders.FastApi, AiProviders.Gemini], [AiProviders.Gemini], failover, []);

    public static AiCallerResolver Resolver(
        ILearnerAccount? accounts = null, IUserAiKeyStore? keys = null, Action<AiSettings>? configure = null)
    {
        var settings = new AiSettings();
        configure?.Invoke(settings);

        return new AiCallerResolver(
            keys ?? NullUserAiKeyStore.Instance,
            Options.Create(settings),
            NullLogger<AiCallerResolver>.Instance,
            accounts);
    }

    public static RoutedAiTutorClient Tutor(
        IAiTutorClient fastApi,
        IAiTutorClient gemini,
        AiCircuitBreakerRegistry? breakers = null,
        AiRoutePlan? plan = null,
        AiCallerResolver? resolver = null,
        IAiTutorClient? userKeyPath = null,
        IUserAiKeyStore? keys = null) =>
        new(plan ?? DefaultPlan(),
            new FakeCatalog(fastApi, gemini, null, null, userKeyPath, null),
            breakers ?? Breakers(),
            resolver ?? Resolver(),
            keys ?? NullUserAiKeyStore.Instance,
            NullLogger<RoutedAiTutorClient>.Instance);

    public static RoutedExternalAiProvider Assessment(
        IExternalAiProvider fastApi,
        IExternalAiProvider gemini,
        AiCircuitBreakerRegistry? breakers = null,
        AiRoutePlan? plan = null,
        AiCallerResolver? resolver = null,
        IExternalAiProvider? userKeyPath = null,
        TimeSpan? perPathTimeout = null,
        IHintLeakCheck? leaks = null,
        IUserAiKeyStore? keys = null)
    {
        var settings = new AiSettings();

        if (perPathTimeout is { } t)
        {
            settings.Assessment.PrimaryHintTimeoutSeconds = Math.Max(1, (int)Math.Ceiling(t.TotalSeconds));
            settings.Assessment.PrimaryEssayTimeoutSeconds = Math.Max(2, (int)Math.Ceiling(t.TotalSeconds));
        }

        return new RoutedExternalAiProvider(
            plan ?? DefaultPlan(),
            new FakeCatalog(null, null, fastApi, gemini, null, userKeyPath),
            breakers ?? Breakers(),
            resolver ?? Resolver(),
            keys ?? NullUserAiKeyStore.Instance,
            Options.Create(settings),
            NullLogger<RoutedExternalAiProvider>.Instance,
            leaks);
    }

    private sealed class FakeCatalog : IAiPathCatalog
    {
        private readonly IAiTutorClient? _fastApiTutor;
        private readonly IAiTutorClient? _geminiTutor;
        private readonly IExternalAiProvider? _fastApiAssessment;
        private readonly IExternalAiProvider? _geminiAssessment;
        private readonly IAiTutorClient? _userTutor;
        private readonly IExternalAiProvider? _userAssessment;

        public FakeCatalog(
            IAiTutorClient? fastApiTutor, IAiTutorClient? geminiTutor,
            IExternalAiProvider? fastApiAssessment, IExternalAiProvider? geminiAssessment,
            IAiTutorClient? userTutor, IExternalAiProvider? userAssessment)
        {
            _fastApiTutor = fastApiTutor;
            _geminiTutor = geminiTutor;
            _fastApiAssessment = fastApiAssessment;
            _geminiAssessment = geminiAssessment;
            _userTutor = userTutor;
            _userAssessment = userAssessment;
        }

        public IAiTutorClient Tutor(string provider) => provider switch
        {
            AiProviders.FastApi => _fastApiTutor!,
            AiProviders.Gemini => _geminiTutor!,
            _ => throw new InvalidOperationException($"The test route does not include {provider}.")
        };

        public IExternalAiProvider Assessment(string provider) => provider switch
        {
            AiProviders.FastApi => _fastApiAssessment!,
            AiProviders.Gemini => _geminiAssessment!,
            _ => throw new InvalidOperationException($"The test route does not include {provider}.")
        };

        public IAiTutorClient? UserTutor(UserAiKeyForTask key) => _userTutor;

        public IExternalAiProvider? UserAssessment(UserAiKeyForTask key) => _userAssessment;
    }
}
