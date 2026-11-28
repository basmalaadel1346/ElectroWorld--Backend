using Shared.Tutoring.Contracts;

namespace AIIntegration.Routing;

/// <summary>
/// The product rules about who may be served by which platform path. They are code, not
/// configuration: a settings file can reorder or drop paths, but it cannot give a
/// university student the FastAPI service or a paid platform model.
/// </summary>
public static class AiAudiencePolicy
{
    /// <summary>
    /// The platform paths an audience may be routed to.
    /// * Children: the FastAPI service (built for them), the free model, and — if an
    ///   operator lists it — the platform's Claude key.
    /// * University students: the free model only. The FastAPI service is designed for
    ///   children and must not answer them, and the platform does not pay for their AI;
    ///   their own key (Pro mode) is how they get a paid model.
    /// </summary>
    public static IReadOnlyList<string> Allowed(string audience) =>
        AiAudiences.Normalize(audience) == AiAudiences.UniversityStudent
            ? [AiProviders.Gemini]
            : [AiProviders.FastApi, AiProviders.Gemini, AiProviders.Direct];
}

/// <summary>
/// The routes as resolved from <c>Ai:Routing</c> at start-up, after the
/// <see cref="AiAudiencePolicy"/> filter. <see cref="Problems"/> lists every entry that
/// was dropped and why — logged once at start-up, because a route that silently lost
/// its only path is a feature that silently stopped working.
/// </summary>
public sealed record AiRoutePlan(
    IReadOnlyList<string> Child,
    IReadOnlyList<string> University,
    bool Failover,
    IReadOnlyList<string> Problems)
{
    public IReadOnlyList<string> For(string audience) =>
        AiAudiences.Normalize(audience) == AiAudiences.UniversityStudent ? University : Child;

    public static AiRoutePlan From(AiSettings settings)
    {
        var problems = new List<string>();

        return new AiRoutePlan(
            Resolve(AiAudiences.Child, "Ai:Routing:Child", settings.Routing.ChildRoute, problems),
            Resolve(AiAudiences.UniversityStudent, "Ai:Routing:University", settings.Routing.UniversityRoute, problems),
            settings.EnableAutomaticFailover,
            problems);
    }

    private static IReadOnlyList<string> Resolve(
        string audience, string key, IEnumerable<string>? configured, List<string> problems)
    {
        var allowed = AiAudiencePolicy.Allowed(audience);
        var route = new List<string>();

        foreach (var entry in configured ?? [])
        {
            var provider = AiProviders.Normalize(entry);

            if (provider is null)
            {
                problems.Add($"{key} lists '{entry}', which is not a provider ({string.Join(", ", AiProviders.All)}); it was dropped.");
                continue;
            }

            if (!allowed.Contains(provider))
            {
                problems.Add($"{key} lists {provider}, which this audience may not use ({string.Join(", ", allowed)} only); it was dropped.");
                continue;
            }

            if (!route.Contains(provider))
                route.Add(provider);
        }

        if (route.Count == 0)
            problems.Add($"{key} has no usable provider: AI features are unavailable for this audience.");

        return route;
    }
}
