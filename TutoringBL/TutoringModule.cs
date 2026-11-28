using AIIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Shared.Common.Ai;
using TutoringBL.Interfaces;
using TutoringBL.Services;
using TutoringBL.Services.CircuitLab;
using TutoringDA.Context;

namespace TutoringBL;

public static class TutoringModule
{
    public static IServiceCollection AddTutoringModule(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<TutoringDbContext>(options =>
            options.UseSqlServer(configuration.GetConnectionString("DefaultConnection")));

        services.Configure<TutoringSettings>(configuration.GetSection(TutoringSettings.SectionName));

        // The output length cap lives in AiSettings because it bounds what the AI
        // may return; injected as its own small type so nothing in this module has
        // to depend on the whole AI configuration to read one number.
        services.AddSingleton(sp => new AiTextLimits(
            sp.GetRequiredService<IOptions<AiSettings>>().Value.EffectiveMaxTutorTextLength));

        services.AddScoped<AiUsageGuard>();
        services.AddScoped<LearnerContextBuilder>();
        services.AddScoped<CircuitAttemptLog>();

        // Circuit lab (migration 015). The catalogue cache is a singleton — one copy per
        // instance, invalidated by the admin service on every edit — and reads the table
        // through a scoped source so it never holds a DbContext.
        services.AddSingleton<CircuitCatalogueCache>();
        services.AddScoped<ICircuitCatalogueSource, DbCircuitCatalogueSource>();
        services.AddScoped<CircuitLabContextBuilder>();
        services.AddScoped<UnknownCircuitCodeLog>();
        services.AddScoped<CircuitCatalogueAdminService>();
        services.AddScoped<CircuitLabAdminService>();

        // Spend accounting: the recorder aggregates in memory on the AI hot path and the
        // store writes the totals (see AiSpendFlushWorker). Replaces the no-op recorder
        // SharedModule registers, so the AI clients start reporting the moment this
        // module is added — and keep working when it is not.
        services.AddSingleton<AiSpendRecorder>();
        services.RemoveAll<IAiSpendRecorder>();
        services.AddSingleton<IAiSpendRecorder>(sp => sp.GetRequiredService<AiSpendRecorder>());
        services.AddScoped<AiSpendStore>();

        services.AddScoped<TutoringRetentionService>();
        // The learner's own deletion of their dialogues and circuit attempts.
        services.AddScoped<TutoringHistoryService>();

        services.AddScoped<ITutorService, TutorService>();
        services.AddScoped<IPracticeHelpService, PracticeHelpService>();
        services.AddScoped<IRecommendationService, RecommendationService>();
        services.AddScoped<IAiServiceStatusService, AiServiceStatusService>();

        return services;
    }
}
