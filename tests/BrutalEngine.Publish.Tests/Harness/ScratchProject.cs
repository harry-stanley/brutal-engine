using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace BrutalEngine.Publish.Tests.Harness;

/// <summary>
/// A game project in a fresh temporary folder that references the Runtime project and imports the Runtime props and
/// targets files the way a package reference does: the props from Directory.Build.props, before the project body and
/// the SDK's own defaults, and the targets from Directory.Build.targets, after the body. Both files sit next to the
/// project, so no Directory.Build file above the temporary folder applies. Deleting the folder is
/// <see cref="Dispose"/>'s job.
/// </summary>
internal sealed class ScratchProject : IDisposable
{
    /// <summary>The scratch project's assembly name unless a row sets another.</summary>
    public const string AssemblyName = "Scratch.Game";

    /// <summary>The scratch project's version unless a row sets another; not the SDK's 1.0.0 default.</summary>
    public const string Version = "2.3.4";

    /// <summary>Runs the targets an ordinary build runs before compiling, the validation among them.</summary>
    public const string BuildTargets = "-target:BeforeBuild";

    /// <summary>Also runs the first target of a publish, which only a publish runs.</summary>
    public const string PublishTargets = "-target:BeforeBuild;PrepareForPublish";

    private static readonly TimeSpan _timeout = TimeSpan.FromMinutes(3);

    private ScratchProject(string directory)
    {
        Directory = directory;
        ProjectPath = Path.Combine(directory, "Game.csproj");
    }

    /// <summary>The temporary folder holding the project.</summary>
    public string Directory { get; }

    /// <summary>The full path of the project file.</summary>
    public string ProjectPath { get; }

    /// <summary>
    /// Writes a project that sets <paramref name="properties"/> in its body, after <see cref="AssemblyName"/> and
    /// <see cref="Version"/> (a row's value for either wins), and adds <paramref name="itemGroup"/> when given.
    /// <paramref name="buildDirectory"/> holds the props and targets files to import; the repository's by default.
    /// Values are written as XML text, so MSBuild still reads <c>$</c>, <c>@</c>, <c>%</c> and <c>;</c> in them.
    /// </summary>
    public static ScratchProject Create(
        IEnumerable<KeyValuePair<string, string>>? properties = null,
        XElement? itemGroup = null,
        string? buildDirectory = null)
    {
        string directory = Path.Combine(Path.GetTempPath(), "BrutalEngine.Publish.Tests", Guid.NewGuid().ToString("N"));
        _ = System.IO.Directory.CreateDirectory(directory);
        ScratchProject project = new(directory);

        string build = buildDirectory ?? Repository.RuntimeBuildDirectory;
        WriteImport(Path.Combine(directory, "Directory.Build.props"), Path.Combine(build, Repository.RuntimeName + ".props"));
        WriteImport(Path.Combine(directory, "Directory.Build.targets"), Path.Combine(build, Repository.RuntimeName + ".targets"));

        Dictionary<string, string> body = new(StringComparer.OrdinalIgnoreCase)
        {
            ["OutputType"] = "Exe",
            ["TargetFramework"] = Repository.TargetFramework,
            ["AssemblyName"] = AssemblyName,
            ["Version"] = Version,
        };
        foreach ((string name, string value) in properties ?? [])
        {
            body[name] = value;
        }

        XElement root = new(
            "Project",
            new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement("PropertyGroup", body.Select(p => new XElement(p.Key, p.Value))),
            new XElement("ItemGroup", new XElement("ProjectReference", new XAttribute("Include", Repository.RuntimeProject))),
            itemGroup);
        new XDocument(root).Save(project.ProjectPath);
        return project;
    }

    /// <summary>Creates a folder inside the project folder and returns its full path.</summary>
    public string CreateFolder(string relativePath) => System.IO.Directory.CreateDirectory(Path.Combine(Directory, relativePath)).FullName;

    /// <summary>
    /// Runs <c>dotnet msbuild</c> on the project with <paramref name="arguments"/> (targets, <c>-property:</c> global
    /// properties). No restore runs: the rows only evaluate the project or run targets that don't need one.
    /// </summary>
    public Task<ProcessResult> MSBuildAsync(params string[] arguments) =>
        DotnetProcess.RunAsync(
            [
                "msbuild", ProjectPath, "-nologo", "-nodeReuse:false", "-terminalLogger:off", "-verbosity:minimal",
                "-consoleLoggerParameters:NoSummary", .. arguments,
            ],
            _timeout);

    /// <summary>
    /// Reads <paramref name="names"/> after evaluation, or after the targets <paramref name="arguments"/> name, and
    /// fails the test if MSBuild fails.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(IReadOnlyList<string> names, params string[] arguments)
    {
        // A second name makes MSBuild print JSON even for one requested property.
        ProcessResult result = await MSBuildAsync(
            [.. names.Prepend("MSBuildProjectName").Select(n => "-getProperty:" + n), .. arguments]);
        Assert.True(result.ExitCode == 0, $"dotnet msbuild exited with {result.ExitCode}:\n{result.Output}");

        using var json = JsonDocument.Parse(result.StandardOutput);
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach (string name in names)
        {
            values[name] = json.RootElement.GetProperty("Properties").GetProperty(name).GetString()!;
        }

        return values;
    }

    /// <summary>Reads one property; see <see cref="GetPropertiesAsync"/>.</summary>
    public async Task<string> GetPropertyAsync(string name, params string[] arguments) =>
        (await GetPropertiesAsync([name], arguments))[name];

    /// <summary>Asserts the run succeeded and logged no error.</summary>
    public static void AssertSucceeded(ProcessResult result)
    {
        Assert.True(result.ExitCode == 0, $"dotnet msbuild exited with {result.ExitCode}:\n{result.Output}");
        Assert.DoesNotContain(": error ", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Asserts the run failed with exactly one error, <paramref name="code"/> with <paramref name="message"/>, logged
    /// against this project file. MSBuild logs each line of a message that holds line breaks as a line of its own with
    /// the same prefix, so the lines are joined back together.
    /// </summary>
    public void AssertFailedWith(ProcessResult result, string code, string message)
    {
        Assert.True(result.ExitCode != 0, $"dotnet msbuild succeeded, expected {code}:\n{result.Output}");
        string prefix = $"{ProjectPath} : error {code}: ";
        string[] errors = [.. result.Output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Contains(": error ", StringComparison.Ordinal))];
        Assert.True(
            errors.Length > 0 && errors.All(l => l.StartsWith(prefix, StringComparison.Ordinal)),
            $"Expected only {code} against {ProjectPath}:\n{result.Output}");
        Assert.Equal(message.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), string.Join('\n', errors.Select(l => l[prefix.Length..])));
    }

    /// <inheritdoc/>
    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);

    private static void WriteImport(string path, string imported) =>
        new XDocument(new XElement("Project", new XElement("Import", new XAttribute("Project", imported)))).Save(path);
}
