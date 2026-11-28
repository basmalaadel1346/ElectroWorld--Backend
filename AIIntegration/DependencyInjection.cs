using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AIIntegration.Assessment;
using AIIntegration.Claude;
using AIIntegration.Prompts;
using AIIntegration.Routing;
using AIIntegration.Tutoring;
using Shared.Assessment.AI;
using Shared.Common.Ai;
using Shared.Content;
using Shared.Tutoring;
using Shared.Users;

namespace AIIntegration;

public static class DependencyInjection
{
    public static IServiceCollection AddAiIntegration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var section = configuration.GetSection(AiSettings.SectionName);
        services.Configure<AiSettings>(section);

        // A snapshot for registration-time decisions only. Everything at run time reads
        // IOptions<AiSettings>, so a reloaded appsettings still reaches the clients.
        var settings = section.Get<AiSettings>() ?? new AiSettings();

        // Keyed by the JWT secret, so it is available wherever Shared is.
        services.AddSingleton<ILearnerPseudonym, HmacLearnerPseudonym>();

        // The routes, resolved once: which platform paths answer children and university
        // students, after the audience policy (no FastAPI for university students, free
        // models only). Changing them takes a restart — a learner's dialogue must not
        // continue against a different route than it started on.
        var plan = AiRoutePlan.From(settings);
        services.AddSingleton(plan);

        // One breaker per (seam, path) — and per key for learners' own keys.
        services.AddSingleton(_ => new AiCircuitBreakerRegistry(
            settings.EffectiveCircuitBreakerFailureThreshold,
            settings.CircuitBreakerOpenWindow));

        // --- the model-backed paths ------------------------------------------------
        //
        // One Claude client for the process (the platform key): one connection pool, one
        // key, one place that records what a call cost. The Gemini connection and both
        // direct clients for each are built once in AiPaths; learners' own keys get a
        // connection per call.
        services.AddSingleton<ClaudeConnection>();
        services.AddSingleton<ICurriculumKnowledgeProvider, FileCurriculumKnowledgeProvider>();
        services.AddSingleton<ITutorPromptBuilder, TutorPromptBuilder>();
        services.AddSingleton<AssessmentPromptBuilder>();
        services.AddSingleton<AiPaths>();

        // --- the FastAPI paths (children) ------------------------------------------
        //
        // Registered as their concrete types: the routed clients below choose between
        // paths, and a typed-client registration against the interface would win that
        // decision by accident. Timeout.InfiniteTimeSpan is deliberate — every call sets
        // its own deadline.
        services.AddHttpClient<HttpAiTutorClient>(client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHttpClient<HttpExternalAiProvider>();

        // --- who is calling ----------------------------------------------------------
        //
        // The learner's account type decides the route and their own key goes first.
        // Without the Users module (tests, tools) there are no keys and the request's own
        // audience decides.
        services.TryAddScoped<IUserAiKeyStore>(_ => NullUserAiKeyStore.Instance);
        services.AddScoped<AiCallerResolver>();
        services.AddTransient<IAiPathCatalog, AiPathCatalog>();

        // --- the routed clients: what TutoringBL and AssessmentBL resolve ------------
        //
        // Transient, matching the typed HTTP clients they wrap — a singleton would capture
        // one HttpClient and its handler for the life of the process, which is exactly the
        // rotation IHttpClientFactory exists to provide. The breakers are the singletons.
        services.AddTransient<IAiTutorClient, RoutedAiTutorClient>();
        services.AddTransient<IExternalAiProvider, RoutedExternalAiProvider>();

        services.AddScoped<IAiHintGenerator, AiHintGenerator>();
        services.AddScoped<IAiHintButton, AiHintButton>();
        services.AddScoped<IAiEssayEvaluator, AiEssayEvaluator>();

        // OCR and generated questions for the content import (replaces Content's "no AI" default).
        services.AddScoped<IImportAiServices, ImportAiServices>();

        // "Does this key work?" for the Pro-mode screen.
        services.AddScoped<IAiKeyVerifier, AiKeyVerifier>();

        // The one window onto a failover that is otherwise designed to be invisible.
        services.AddSingleton<IAiProviderDiagnostics, AiProviderDiagnostics>();

        services.AddHostedService<AiRoutingStartupValidator>();

        return services;
    }
}
