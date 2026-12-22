using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace BrutalEngine.Architecture.Tests;

/// <summary>A project file in the repository, named by its file name (= assembly name).</summary>
internal sealed record ProjectFile(string Name, string Path)
{
    /// <summary>The project's ProjectReference items, as full paths.</summary>
    public IReadOnlyList<string> ProjectReferences()
    {
        string directory = System.IO.Path.GetDirectoryName(Path)!;
        return
        [
            .. XDocument.Load(Path)
                .Descendants()
                .Where(e => e.Name.LocalName == "ProjectReference")
                .Select(e => (string?)e.Attribute("Include"))
                .OfType<string>()
                .Select(include => System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, include))),
        ];
    }
}

/// <summary>Finds the repository and the engine projects in it.</summary>
internal static class Repository
{
    public const string SolutionFileName = "BrutalEngine.slnx";

    public static string Root()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException(
            $"No {SolutionFileName} found above {AppContext.BaseDirectory}. The architecture tests must run from a build inside the repository.");
    }

    /// <summary>Every src/*/*.csproj except Roslyn components: the engine libraries the rules apply to.</summary>
    public static IReadOnlyList<ProjectFile> EngineSourceProjects() => EngineSourceProjectsIn(Root());

    /// <summary>
    /// The projects the ship gate (ADR-0016) covers: the engine libraries, then every tools/*/*.csproj that declares a
    /// milestone, then every templates/*/*.csproj, each group in ordinal name order. A tool without a milestone never
    /// packs, so it isn't listed; a template without one is, because every template ships.
    /// </summary>
    public static IReadOnlyList<ProjectFile> ShippedProjects() => ShippedProjectsIn(Root());

    /// <summary><see cref="ShippedProjects"/> of the tree at <paramref name="root"/>, which has all three folders.</summary>
    public static IReadOnlyList<ProjectFile> ShippedProjectsIn(string root) =>
    [
        .. EngineSourceProjectsIn(root),
        .. Projects(root, "tools").Where(project => ShipGateRule.DeclaresMilestone(File.ReadAllText(project.Path))),
        .. Projects(root, "templates"),
    ];

    private static IReadOnlyList<ProjectFile> EngineSourceProjectsIn(string root) =>
        [.. Projects(root, "src").Where(project => !LayerMap.IsRoslynComponentName(project.Name))];

    /// <summary>Every <c>folder/*/*.csproj</c> under <paramref name="root"/>, in ordinal name order.</summary>
    private static IEnumerable<ProjectFile> Projects(string root, string folder) =>
        Directory.EnumerateDirectories(Path.Combine(root, folder))
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.csproj"))
            .Select(path => new ProjectFile(Path.GetFileNameWithoutExtension(path), Path.GetFullPath(path)))
            .OrderBy(project => project.Name, StringComparer.Ordinal);

    public static ProjectFile ArchitectureTestProject()
    {
        const string Name = "BrutalEngine.Architecture.Tests";
        return new ProjectFile(Name, Path.GetFullPath(Path.Combine(Root(), "tests", Name, Name + ".csproj")));
    }

    public static string ReadDoc(string relativePath) => File.ReadAllText(Path.Combine(Root(), "docs", relativePath));
}
