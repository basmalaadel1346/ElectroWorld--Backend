using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Architecture.Tests;

/// <summary>The repository on disk and the application's own projects and assemblies.</summary>
internal static class Repo
{
    public static string Root { get; } = FindRoot();

    public static string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>The application's projects — everything that ships, nothing under Tests or db/tools.</summary>
    public static readonly string[] Projects =
    [
        "Shared", "AIIntegration", "ElectroWorld",
        "UsersBL", "UsersDA", "ContentBL", "ContentDA", "AssessmentBL", "AssessmentDA",
        "GamificationBL", "GamificationDA", "TutoringBL", "TutoringDA"
    ];

    /// <summary>The business modules: each a BL project over its own DA project and database schema.</summary>
    public static readonly (string Module, string Schema)[] Modules =
    [
        ("Users", "Users"), ("Content", "LearningContent"), ("Assessment", "Assessment"),
        ("Gamification", "Gamification"), ("Tutoring", "Tutoring")
    ];

    public static TheoryData<string> Theory(IEnumerable<string> items)
    {
        var data = new TheoryData<string>();
        foreach (var item in items)
            data.Add(item);
        return data;
    }

    public static XDocument ProjectFile(string project) => XDocument.Load(PathOf(project, $"{project}.csproj"));

    public static IReadOnlyList<string> ProjectReferences(string project) =>
        ProjectFile(project).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/')))
            .ToList();

    public static IReadOnlyList<string> PackageReferences(string project) =>
        ProjectFile(project).Descendants("PackageReference")
            .Select(e => e.Attribute("Include")!.Value)
            .ToList();

    public static Assembly AssemblyOf(string project) => Assembly.Load(project);

    /// <summary>Production C# sources: generated and build output folders left out.</summary>
    public static IEnumerable<(string Path, string Text)> Sources() =>
        Projects.SelectMany(p => Directory.EnumerateFiles(PathOf(p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(f => (Path.GetRelativePath(Root, f), File.ReadAllText(f)));

    /// <summary>The code of a C# or SQL file with its comments blanked out, so a rule never trips on prose.</summary>
    public static string WithoutComments(string text, bool sql = false)
    {
        var block = new Regex(@"/\*.*?\*/", RegexOptions.Singleline);
        var line = new Regex(sql ? @"--[^\n]*" : @"//[^\n]*");
        return line.Replace(block.Replace(text, m => new string('\n', m.Value.Count(c => c == '\n'))), "");
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "db", "migrations")))
                return dir.FullName;

        throw new InvalidOperationException("Could not find the repository root (a folder containing db/migrations).");
    }
}
