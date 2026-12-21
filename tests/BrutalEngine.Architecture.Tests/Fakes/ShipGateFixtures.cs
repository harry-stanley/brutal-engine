using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace BrutalEngine.Architecture.Tests.Fakes;

/// <summary>Project file text in the shape of src/*/*.csproj, for the ship-gate rule's unit tests.</summary>
internal static class ShipGateFixtures
{
    /// <summary>A library project whose first property group holds <paramref name="properties"/>.</summary>
    public static string Library(string properties) =>
        $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <Description>A fixture library.</Description>
            {properties}
          </PropertyGroup>
        </Project>
        """;

    /// <summary>A library project that declares <paramref name="milestone"/> as its <c>BrutalEngineMilestone</c>.</summary>
    public static string WithMilestone(string milestone) =>
        Library($"<BrutalEngineMilestone>{milestone}</BrutalEngineMilestone>");

    /// <summary>A library with a valid milestone that also sets <c>IsPackable</c> itself, in a property group of its own.</summary>
    public const string SettingIsPackable =
        """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <BrutalEngineMilestone>1</BrutalEngineMilestone>
          </PropertyGroup>
          <PropertyGroup Condition="'$(Configuration)' == 'Release'">
            <IsPackable>false</IsPackable>
          </PropertyGroup>
        </Project>
        """;

    /// <summary>
    /// A library with a valid milestone that sets <c>IsPackable</c> spelled <paramref name="elementName"/>, which MSBuild
    /// reads as IsPackable because property names are case-insensitive.
    /// </summary>
    public static string SettingIsPackableAs(string elementName, bool conditioned)
    {
        string condition = conditioned ? " Condition=\"'$(Configuration)' == 'Release'\"" : "";
        return $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <BrutalEngineMilestone>1</BrutalEngineMilestone>
                <{elementName}{condition}>false</{elementName}>
              </PropertyGroup>
            </Project>
            """;
    }

    /// <summary>
    /// A library with a valid milestone that sets <c>BrutalEngineReleaseMilestone</c> to 0, spelled
    /// <paramref name="elementName"/>. MSBuild reads any case, and the csproj's value overrides src/Directory.Build.props
    /// for this library alone, so it would stop packing.
    /// </summary>
    public static string SettingReleaseMilestoneAs(string elementName, bool conditioned)
    {
        string condition = conditioned ? " Condition=\"'$(Configuration)' == 'Release'\"" : "";
        return $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <BrutalEngineMilestone>1</BrutalEngineMilestone>
                <{elementName}{condition}>0</{elementName}>
              </PropertyGroup>
            </Project>
            """;
    }

    /// <summary>
    /// The milestone declared twice, the second time in lower camel case: MSBuild evaluates the last one, 2, while a
    /// case-sensitive reader sees only the first, 1.
    /// </summary>
    public const string MixedCaseMilestones =
        """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <BrutalEngineMilestone>1</BrutalEngineMilestone>
            <brutalEngineMilestone>2</brutalEngineMilestone>
          </PropertyGroup>
        </Project>
        """;

    /// <summary>The milestone declared once, spelled in upper case.</summary>
    public const string UpperCaseMilestone =
        """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <BRUTALENGINEMILESTONE>1</BRUTALENGINEMILESTONE>
          </PropertyGroup>
        </Project>
        """;

    /// <summary>A milestone declared only under a condition, so its value depends on how the project is built.</summary>
    public const string ConditionalMilestone =
        """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup Condition="'$(Configuration)' == 'Release'">
            <BrutalEngineMilestone>1</BrutalEngineMilestone>
          </PropertyGroup>
        </Project>
        """;

    /// <summary>A milestone element that carries its own condition.</summary>
    public const string ConditionalMilestoneElement =
        """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <BrutalEngineMilestone Condition="'$(Configuration)' == 'Release'">1</BrutalEngineMilestone>
          </PropertyGroup>
        </Project>
        """;

    /// <summary>The milestone declared twice, in two property groups.</summary>
    public const string TwoMilestones =
        """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <BrutalEngineMilestone>1</BrutalEngineMilestone>
          </PropertyGroup>
          <PropertyGroup>
            <BrutalEngineMilestone>2</BrutalEngineMilestone>
          </PropertyGroup>
        </Project>
        """;

    /// <summary>Text that isn't XML.</summary>
    public const string NotXml = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>";
}

/// <summary>
/// A repository tree in a fresh temporary folder, with empty src/, tools/ and templates/ folders, for the ship gate's
/// discovery and for evaluating the repository's own build files over fixture projects.
/// </summary>
internal sealed class ShipGateTree : IDisposable
{
    /// <summary>The build files that decide what packs, except src/Directory.Build.props.</summary>
    private static readonly string[] _buildFiles =
    [
        "Directory.Build.props",
        "src/Directory.Build.targets",
        "src/BrutalEngine.ShipGate.targets",
        "tools/Directory.Build.props",
        "tools/Directory.Build.targets",
        "templates/Directory.Build.props",
        "templates/Directory.Build.targets",
    ];

    private static readonly TimeSpan _timeout = TimeSpan.FromMinutes(3);

    public ShipGateTree()
    {
        Root = Path.Combine(Path.GetTempPath(), "BrutalEngine.Architecture.Tests", "ship-gate-" + Guid.NewGuid().ToString("N"));
        foreach (string folder in (string[])["src", "tools", "templates"])
        {
            _ = Directory.CreateDirectory(Path.Combine(Root, folder));
        }
    }

    /// <summary>The full path of the tree's root.</summary>
    public string Root { get; }

    /// <summary>Writes <c>folder/name/name.csproj</c> and returns it.</summary>
    public ProjectFile Add(string folder, string name, string text)
    {
        string directory = Path.Combine(Root, folder, name);
        _ = Directory.CreateDirectory(directory);
        ProjectFile project = new(name, Path.GetFullPath(Path.Combine(directory, name + ".csproj")));
        File.WriteAllText(project.Path, text);
        return project;
    }

    /// <summary>
    /// Copies the repository's build files into the tree, with src/Directory.Build.props' BrutalEngineReleaseMilestone
    /// element replaced by <paramref name="releaseMilestone"/>, any XML that fits in a property group.
    /// </summary>
    public void CopyBuildFiles(string releaseMilestone)
    {
        foreach (string file in _buildFiles)
        {
            File.Copy(Path.Combine(Repository.Root(), file), Path.Combine(Root, file));
        }

        const string PropsFile = "src/Directory.Build.props";
        string props = File.ReadAllText(Path.Combine(Repository.Root(), PropsFile));
        int current = ShipGateRule.ReadReleaseMilestone(PropsFile, props);
        string element = $"<{ShipGateRule.ReleaseMilestoneProperty}>{current}</{ShipGateRule.ReleaseMilestoneProperty}>";
        Assert.Contains(element, props, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(Root, PropsFile), props.Replace(element, releaseMilestone, StringComparison.Ordinal));
    }

    /// <summary>Evaluates <paramref name="project"/> and returns the value of <paramref name="property"/>.</summary>
    public static async Task<string> GetPropertyAsync(ProjectFile project, string property)
    {
        (int exitCode, string output) = await MSBuildAsync(project, "-getProperty:" + property);
        Assert.True(exitCode == 0, output);
        return output.Trim();
    }

    /// <summary>
    /// Runs <c>dotnet msbuild</c> on <paramref name="project"/> and returns its exit code and output. No restore runs:
    /// the tests only evaluate a project or run the gate's own target. It runs from the repository root, so the SDK that
    /// global.json pins is the one that runs. A run that outlives the timeout, or a cancelled test, kills the whole
    /// process tree and fails the test.
    /// </summary>
    public static async Task<(int ExitCode, string Output)> MSBuildAsync(ProjectFile project, params string[] arguments)
    {
        ProcessStartInfo start = new("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Repository.Root(),
        };
        foreach (string argument in (IEnumerable<string>)["msbuild", project.Path, "-nologo", "-nodeReuse:false", "-terminalLogger:off", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        // MSBuild starts no node or server that outlives the run (and keeps files in the temporary folder open).
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";

        using Process process = Process.Start(start)!;
        CancellationToken token = TestContext.Current.CancellationToken;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(token);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(_timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            token.ThrowIfCancellationRequested();
            Assert.Fail($"dotnet {string.Join(' ', start.ArgumentList)} didn't finish in {_timeout}.");
        }

        return (process.ExitCode, await stdout + await stderr);
    }

    /// <summary>Deletes the tree.</summary>
    public void Dispose() => Directory.Delete(Root, recursive: true);
}
