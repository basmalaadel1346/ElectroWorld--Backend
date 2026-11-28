using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Shared.Users;

namespace Architecture.Tests;

/// <summary>
/// The API surface: nothing is public by accident, admin routes are admin-only, and the
/// controllers stay thin — they call a module's logic, never its database.
/// </summary>
public sealed class ControllerConventionTests
{
    /// <summary>
    /// The only endpoints anyone may call without signing in: the ways of getting a token.
    /// Each carries [AllowAnonymous] so it is public on purpose, not by omission.
    /// </summary>
    private static readonly string[] PublicEndpoints =
    [
        "POST api/auth/guest",
        "POST api/auth/register",
        "POST api/auth/login",
        "POST api/auth/google",
        "POST api/auth/refresh",
        "POST api/auth/forgot-password",
        "POST api/auth/verify-reset-otp",
        "POST api/auth/reset-password"
    ];

    private static readonly string[] AdminRoles = [AppRoles.Admin, AppRoles.UniversityAdmin];

    [Fact]
    public void EveryEndpointRequiresSignInUnlessItIsAnIntendedPublicOne()
    {
        var problems = new List<string>();

        foreach (var endpoint in Endpoints())
        {
            if (endpoint.AllowsAnonymous)
            {
                if (!PublicEndpoints.Contains(endpoint.Name))
                    problems.Add($"{endpoint.Name} ({endpoint.Action}) is [AllowAnonymous] but not a sign-in endpoint.");
            }
            else if (endpoint.Authorize.Count == 0)
            {
                problems.Add($"{endpoint.Name} ({endpoint.Action}) has neither [Authorize] nor [AllowAnonymous]: it is public by omission.");
            }
        }

        foreach (var name in PublicEndpoints.Except(Endpoints().Where(e => e.AllowsAnonymous).Select(e => e.Name)))
            problems.Add($"{name} is listed as public but is not an [AllowAnonymous] endpoint (renamed? update the list).");

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void AdminRoutesAreForAdminsOnly()
    {
        var problems = new List<string>();

        foreach (var endpoint in Endpoints().Where(e => e.Route.Split('/').Contains("admin")))
        {
            // Every [Authorize] on the way must be satisfiable only by an admin role:
            // ASP.NET Core requires all of them, so one admin-only attribute is enough —
            // but a bare [Authorize] alone would let any signed-in learner in.
            var adminOnly = endpoint.Authorize.Any(a =>
                !string.IsNullOrWhiteSpace(a.Roles)
                && a.Roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).All(AdminRoles.Contains));

            if (endpoint.AllowsAnonymous || !adminOnly)
                problems.Add($"{endpoint.Name} ({endpoint.Action}) is an admin route but does not require an admin role.");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void RoleNamesAreRealRoles()
    {
        // A typo in Roles = "Admn" compiles and silently locks everyone out.
        var known = new[] { AppRoles.Child, AppRoles.Parent, AppRoles.Admin, AppRoles.UniversityAdmin };
        var problems = Endpoints()
            .SelectMany(e => e.Authorize.Where(a => !string.IsNullOrWhiteSpace(a.Roles))
                .SelectMany(a => a.Roles!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                .Where(r => !known.Contains(r))
                .Select(r => $"{e.Name} ({e.Action}) names an unknown role '{r}'."))
            .Distinct()
            .ToList();

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void TheRulesSeeTheWholeApi()
    {
        // A rule over an empty list passes; make sure reflection still finds the API.
        Assert.True(Endpoints().Count > 100, $"Only {Endpoints().Count} endpoints found.");
        Assert.Contains(Endpoints(), e => e.Route.Split('/').Contains("admin"));
        Assert.Contains(Endpoints(), e => e.AllowsAnonymous);
    }

    [Fact]
    public void ControllersDependOnModuleLogicNotOnDataAccess()
    {
        var dataAssemblies = Repo.Projects.Where(p => p.EndsWith("DA")).ToHashSet();

        var problems = Controllers()
            .SelectMany(c => c.GetConstructors().SelectMany(ctor => ctor.GetParameters())
                .Where(p => dataAssemblies.Contains(p.ParameterType.Assembly.GetName().Name!)
                            || typeof(Microsoft.EntityFrameworkCore.DbContext).IsAssignableFrom(p.ParameterType))
                .Select(p => $"{c.Name} takes {p.ParameterType.Name}: controllers call a module's services, not its data access."))
            .ToList();

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void RoutesAreUniquePerVerb()
    {
        var duplicates = Endpoints()
            .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: {string.Join(", ", g.Select(e => e.Action))}")
            .ToList();

        Assert.True(duplicates.Count == 0, "Ambiguous routes:\n" + string.Join("\n", duplicates));
    }

    private static IEnumerable<Type> Controllers() =>
        Repo.AssemblyOf("ElectroWorld").GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t));

    private sealed record Endpoint(string Name, string Route, string Action, IReadOnlyList<AuthorizeAttribute> Authorize, bool AllowsAnonymous);

    private static IReadOnlyList<Endpoint> Endpoints()
    {
        var endpoints = new List<Endpoint>();

        foreach (var controller in Controllers())
        {
            var prefixes = controller.GetCustomAttributes<RouteAttribute>(inherit: true).Select(r => r.Template).DefaultIfEmpty("").ToList();
            var controllerAuthorize = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();
            var controllerAnonymous = controller.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any();

            foreach (var method in controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                var verbs = method.GetCustomAttributes<HttpMethodAttribute>(inherit: true).ToList();
                if (verbs.Count == 0 || method.IsDefined(typeof(NonActionAttribute)))
                    continue;

                var authorize = controllerAuthorize.Concat(method.GetCustomAttributes<AuthorizeAttribute>(inherit: true)).ToList();
                var anonymous = controllerAnonymous || method.IsDefined(typeof(AllowAnonymousAttribute), inherit: true);

                foreach (var verb in verbs)
                foreach (var prefix in prefixes)
                foreach (var httpMethod in verb.HttpMethods)
                {
                    var route = Combine(prefix, verb.Template);
                    endpoints.Add(new Endpoint($"{httpMethod} {route}", route, $"{controller.Name}.{method.Name}", authorize, anonymous));
                }
            }
        }

        return endpoints;
    }

    private static string Combine(string prefix, string? template)
    {
        if (string.IsNullOrEmpty(template))
            return prefix.Trim('/');
        if (template.StartsWith('/') || template.StartsWith("~/"))
            return template.TrimStart('~').Trim('/');
        return $"{prefix.Trim('/')}/{template.Trim('/')}".Trim('/');
    }
}
