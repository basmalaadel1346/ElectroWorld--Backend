namespace Architecture.Tests;

/// <summary>
/// The modular monolith only stays modular if the modules cannot reach into each other.
/// They talk through interfaces in Shared; each owns its DA project and database schema;
/// only the API host sees them all. These rules are what makes that true.
/// </summary>
public sealed class ModuleBoundaryTests
{
    /// <summary>
    /// Every project reference the application has, and nothing else. A new one is a design
    /// decision — make it here, on purpose, next to the reason.
    /// </summary>
    private static readonly Dictionary<string, string[]> AllowedReferences = new()
    {
        // Contracts every module shares: it depends on no module.
        ["Shared"] = [],

        // Data access is the bottom layer: entities, DbContext, repositories.
        ["UsersDA"] = ["Shared"],
        ["ContentDA"] = ["Shared"],
        ["AssessmentDA"] = ["Shared"],
        ["GamificationDA"] = ["Shared"],
        ["TutoringDA"] = ["Shared"],

        // A module's logic sees its own data and the shared contracts — never another module.
        ["UsersBL"] = ["UsersDA", "Shared"],
        ["ContentBL"] = ["ContentDA", "Shared"],
        ["AssessmentBL"] = ["AssessmentDA", "Shared"],
        ["GamificationBL"] = ["GamificationDA", "Shared"],
        // The tutor IS an AI feature: it uses the AI clients directly. Every other module
        // reaches AI through a Shared interface that AIIntegration implements.
        ["TutoringBL"] = ["TutoringDA", "AIIntegration", "Shared"],

        // The AI providers, behind Shared interfaces.
        ["AIIntegration"] = ["Shared"],

        // The host wires every module; it calls their logic, never their data access.
        ["ElectroWorld"] = ["UsersBL", "ContentBL", "AssessmentBL", "GamificationBL", "TutoringBL", "AIIntegration", "Shared"]
    };

    public static TheoryData<string> Projects() => Repo.Theory(Repo.Projects);

    [Theory]
    [MemberData(nameof(Projects))]
    public void ProjectReferencesStayInsideTheAllowedGraph(string project)
    {
        var unexpected = Repo.ProjectReferences(project).Except(AllowedReferences[project]).ToList();

        Assert.True(unexpected.Count == 0,
            $"{project} references {string.Join(", ", unexpected)}, which the architecture does not allow. " +
            "Modules talk through interfaces in Shared; see ModuleBoundaryTests.AllowedReferences.");
    }

    [Fact]
    public void TheAllowedGraphItselfKeepsModulesApart()
    {
        // A guard on the table above: whatever is added to it, no module may reach another
        // module's logic or data, and data access may never call up into logic.
        foreach (var (project, references) in AllowedReferences)
        {
            var module = ModuleOf(project);

            foreach (var reference in references)
            {
                var other = ModuleOf(reference);
                Assert.False(module is not null && other is not null && other != module,
                    $"{project} → {reference} crosses from the {module} module into the {other} module.");

                Assert.False(project.EndsWith("DA") && reference.EndsWith("BL"),
                    $"{project} → {reference}: data access cannot depend on business logic.");
            }
        }

        Assert.Empty(AllowedReferences["Shared"]);
        Assert.DoesNotContain(AllowedReferences["ElectroWorld"], r => r.EndsWith("DA"));
        Assert.Equal(Repo.Projects.OrderBy(p => p), AllowedReferences.Keys.OrderBy(p => p));
    }

    /// <summary>
    /// The compiler only records an assembly reference for an assembly whose types the code
    /// actually uses — so this sees what a project file cannot: the host using a DbContext
    /// it can only reach transitively, for instance.
    /// </summary>
    [Theory]
    [MemberData(nameof(Projects))]
    public void CompiledCodeUsesOnlyItsDirectReferences(string project)
    {
        var ours = Repo.Projects.ToHashSet();
        var used = Repo.AssemblyOf(project).GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(ours.Contains)
            .ToList();

        var unexpected = used.Except(AllowedReferences[project]).ToList();

        Assert.True(unexpected.Count == 0,
            $"{project} uses types from {string.Join(", ", unexpected)} without being allowed to reference it.");
    }

    /// <summary>
    /// Third-party libraries stay where they belong, so replacing one touches one project:
    /// the AI SDK in AIIntegration, Drive and PDF parsing in Content, EF Core in data access.
    /// </summary>
    [Theory]
    [InlineData("Anthropic", new[] { "AIIntegration" })]
    [InlineData("Google.Apis.Drive.v3", new[] { "ContentBL" })]
    [InlineData("PdfPig", new[] { "ContentBL" })]
    [InlineData("Microsoft.EntityFrameworkCore", new[] { "UsersDA", "ContentDA", "AssessmentDA", "GamificationDA", "TutoringDA" })]
    [InlineData("Swashbuckle.AspNetCore", new[] { "ElectroWorld" })]
    [InlineData("Microsoft.AspNetCore.Authentication.JwtBearer", new[] { "ElectroWorld" })]
    public void APackageLivesOnlyWhereItBelongs(string packagePrefix, string[] allowedIn)
    {
        var offenders = Repo.Projects
            .Where(p => !allowedIn.Contains(p))
            .Where(p => Repo.PackageReferences(p).Any(r => r == packagePrefix || r.StartsWith(packagePrefix + ".", StringComparison.Ordinal)))
            .ToList();

        Assert.True(offenders.Count == 0, $"{packagePrefix} is referenced by {string.Join(", ", offenders)}; it belongs in {string.Join(", ", allowedIn)} only.");
    }

    [Fact]
    public void EveryModuleHasItsLogicAndDataProjects()
    {
        foreach (var (module, _) in Repo.Modules)
        {
            Assert.Contains($"{module}BL", Repo.Projects);
            Assert.Contains($"{module}DA", Repo.Projects);
            Assert.Contains($"{module}DA", AllowedReferences[$"{module}BL"]);
        }
    }

    private static string? ModuleOf(string project) =>
        Repo.Modules.Select(m => m.Module).FirstOrDefault(m => project == $"{m}BL" || project == $"{m}DA");
}
