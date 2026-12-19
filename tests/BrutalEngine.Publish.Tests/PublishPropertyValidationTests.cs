using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BrutalEngine.Publish.Tests.Harness;
using Xunit;

namespace BrutalEngine.Publish.Tests;

/// <summary>
/// The publish properties' validation (docs/design/publishing.md section 1, "The public MSBuild contract"): each
/// invalid value fails the build with its BEP code and message, logged against the project file, and validation stops
/// at the first bad property in the table's order.
/// </summary>
/// <remarks>
/// A value is set in the project body, as a game sets it. The empty value is passed as an empty global property
/// (<c>-property:Name=</c>) instead: a project can't override a global property, so the default can't replace it, while
/// an empty value in the body means "unset" to MSBuild and gets the default. A value written <c>c*n</c> stands for the
/// character c repeated n times.
/// </remarks>
[Trait("Category", "Publish")]
public sealed class PublishPropertyValidationTests
{
    private const string PublishDir = "out/publish/";
    private const string ArchiveNameRule = "must be 1 to 128 characters from A-Z, a-z, 0-9, '.', '_', '+' and '-'";

    [Theory]
    [InlineData("yes")] // an MSBuild comparison would take yes, on, no and off as booleans
    [InlineData("on")]
    [InlineData("1")]
    [InlineData("true\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEnginePublishSteps_FailsBEP0001(string value) =>
        AssertFailsAsync("BrutalEnginePublishSteps", value, "BEP0001", Boolean("BrutalEnginePublishSteps", value));

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    [InlineData("true\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEngineCook_FailsBEP0002(string value) =>
        AssertFailsAsync("BrutalEngineCook", value, "BEP0002", Boolean("BrutalEngineCook", value));

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    [InlineData("false\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEngineCookLocked_FailsBEP0003(string value) =>
        AssertFailsAsync("BrutalEngineCookLocked", value, "BEP0003", Boolean("BrutalEngineCookLocked", value));

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    [InlineData("true\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEngineCookWarningsAsErrors_FailsBEP0004(string value) =>
        AssertFailsAsync("BrutalEngineCookWarningsAsErrors", value, "BEP0004", Boolean("BrutalEngineCookWarningsAsErrors", value));

    [Theory]
    [InlineData("0")]
    [InlineData("65")]
    [InlineData("100")]
    [InlineData("-1")]
    [InlineData("+5")]
    [InlineData("01")]
    [InlineData("1.5")]
    [InlineData("four")]
    [InlineData("5\n")] // a line feed after a valid value
    public Task Invalid_BrutalEngineCookJobs_FailsBEP0005(string value) =>
        AssertFailsAsync("BrutalEngineCookJobs", value, "BEP0005", $"BrutalEngineCookJobs must be a whole number from 1 to 64, found '{value}'.");

    [Theory]
    [InlineData("zip")]
    [InlineData("auto\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEngineCookCompression_FailsBEP0006(string value) =>
        AssertFailsAsync(
            "BrutalEngineCookCompression", value, "BEP0006", $"BrutalEngineCookCompression must be auto, none, deflate or brotli, found '{value}'.");

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    [InlineData("true\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEngineLicenceFiles_FailsBEP0007(string value) =>
        AssertFailsAsync("BrutalEngineLicenceFiles", value, "BEP0007", Boolean("BrutalEngineLicenceFiles", value));

    [Theory]
    [InlineData("")]
    [InlineData("x*257")]
    [InlineData("Line one\nLine two")]
    [InlineData("Title\r")]
    [InlineData("Line one\u0085Line two")] // NEL
    [InlineData("Line one\u2028Line two")] // line separator
    [InlineData("Line one\u2029Line two")] // paragraph separator
    public Task Invalid_BrutalEngineCreditsTitle_FailsBEP0008(string value) =>
        AssertFailsAsync(
            "BrutalEngineCreditsTitle", value, "BEP0008",
            $"BrutalEngineCreditsTitle must be 1 to 256 characters with no line break, found '{Expand(value)}'.");

    [Theory]
    [InlineData("none")]
    [InlineData("separate\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEngineSymbols_FailsBEP0009(string value) =>
        AssertFailsAsync("BrutalEngineSymbols", value, "BEP0009", $"BrutalEngineSymbols must be separate, keep or delete, found '{value}'.");

    [Theory]
    [MemberData(nameof(DirectoriesInsideThePublishFolder))]
    public Task Invalid_BrutalEngineSymbolsDirectory_InsideThePublishFolder_FailsBEP0010(string value, string publishDir) =>
        AssertFailsAsync(
            "BrutalEngineSymbolsDirectory", value, "BEP0010", "BrutalEngineSymbolsDirectory must be outside the publish folder.",
            publishDir: publishDir);

    [Theory]
    [InlineData("rar")]
    [InlineData("tar")]
    [InlineData("tarXgz")] // the dot is literal
    [InlineData("zip\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEngineArchive_FailsBEP0011(string value) =>
        AssertFailsAsync("BrutalEngineArchive", value, "BEP0011", $"BrutalEngineArchive must be none, auto, zip or tar.gz, found '{value}'.");

    [Theory]
    [InlineData("a*129")]
    [InlineData("My Game")]
    [InlineData("game/build")]
    [InlineData("caf\u00e9")]
    [InlineData("game\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEngineArchiveName_FailsBEP0012(string value) =>
        AssertFailsAsync(
            "BrutalEngineArchiveName", value, "BEP0012", $"BrutalEngineArchiveName {ArchiveNameRule}, found '{Expand(value)}'.",
            archive: true);

    [Theory]
    [MemberData(nameof(DirectoriesInsideThePublishFolder))]
    public Task Invalid_BrutalEngineArchiveDirectory_InsideThePublishFolder_FailsBEP0013(string value, string publishDir) =>
        AssertFailsAsync(
            "BrutalEngineArchiveDirectory", value, "BEP0013", "BrutalEngineArchiveDirectory must be outside the publish folder.",
            publishDir: publishDir);

    [Theory]
    [InlineData("on")]
    [InlineData("no")] // equal to off in an MSBuild comparison
    [InlineData("off\n")] // a valid value followed by a line feed
    [InlineData("")]
    public Task Invalid_BrutalEngineSigning_FailsBEP0014(string value) =>
        AssertFailsAsync("BrutalEngineSigning", value, "BEP0014", $"BrutalEngineSigning must be auto, off or required, found '{value}'.");

    /// <summary>
    /// Inside, or equal to, the publish folder once both are full normalised paths. <c>$(MSBuildProjectDirectory)</c>
    /// makes a value fully qualified by the time the targets read it.
    /// </summary>
    public static TheoryData<string, string> DirectoriesInsideThePublishFolder() => new()
    {
        { "out/publish/", PublishDir }, // the publish folder itself
        { "out/publish", PublishDir }, // the same, without the trailing slash
        { "out/publish/extra/", PublishDir },
        { "./out/publish/extra", PublishDir },
        { "out/other/../publish/extra/", PublishDir }, // inside only once normalised
        { "$(MSBuildProjectDirectory)/out/publish/extra/", PublishDir }, // fully qualified
        { "out/publish/extra/", "$(MSBuildProjectDirectory)/out/publish/" }, // a fully qualified publish folder
        { "out/publish/extra/", "out/other/../publish" }, // a publish folder that needs normalising
    };

    [Theory]
    [InlineData("BrutalEngineSymbolsDirectory", "out/publish-symbols/")] // shares the publish folder's name as a prefix
    [InlineData("BrutalEngineSymbolsDirectory", "out/publish/../symbols")]
    [InlineData("BrutalEngineSymbolsDirectory", "$(MSBuildProjectDirectory)/symbols/")]
    [InlineData("BrutalEngineSymbolsDirectory", "out/game symbols, final/")]
    [InlineData("BrutalEngineArchiveDirectory", "out/publish-archives/")]
    [InlineData("BrutalEngineArchiveDirectory", "out/publish/..")]
    [InlineData("BrutalEngineArchiveDirectory", "$(MSBuildProjectDirectory)/archives/")]
    public async Task Accepts_DirectoriesOutsideThePublishFolder(string property, string value)
    {
        using var project = ScratchProject.Create([new("PublishDir", PublishDir), new(property, value)]);
        ScratchProject.AssertSucceeded(await project.MSBuildAsync(ScratchProject.BuildTargets));
    }

    [Theory]
    [InlineData("BrutalEngineSymbolsDirectory", "BEP0010")]
    [InlineData("BrutalEngineArchiveDirectory", "BEP0013")]
    public async Task DirectoryCheck_ComparesCaseAsTheFileSystemDoes(string property, string code)
    {
        // Linux file systems are case-sensitive, so OUT/PUBLISH is another folder there; Windows' aren't.
        using var project = ScratchProject.Create([new("PublishDir", PublishDir), new(property, "OUT/PUBLISH/extra/")]);
        ProcessResult result = await project.MSBuildAsync(ScratchProject.BuildTargets);

        if (OperatingSystem.IsLinux())
        {
            ScratchProject.AssertSucceeded(result);
        }
        else
        {
            project.AssertFailedWith(result, code, property + " must be outside the publish folder.");
        }
    }

    [Theory]
    [InlineData("BrutalEngineCookJobs", "1", false)]
    [InlineData("BrutalEngineCookJobs", "64", false)]
    [InlineData("BrutalEngineCreditsTitle", "x", false)]
    [InlineData("BrutalEngineCreditsTitle", "x*256", false)]
    [InlineData("BrutalEngineArchiveName", "a*128", true)]
    [InlineData("BrutalEngineArchiveName", "a", true)]
    public async Task Accepts_RangeEdges(string property, string value, bool archive)
    {
        Dictionary<string, string> properties = new() { [property] = Expand(value) };
        if (archive)
        {
            properties["BrutalEngineArchive"] = "zip";
        }

        using var project = ScratchProject.Create(properties);
        ScratchProject.AssertSucceeded(await project.MSBuildAsync(ScratchProject.PublishTargets));
    }

    /// <summary>
    /// Every valid value of every checked property is accepted in some row; booleans and names in any case, since
    /// MSBuild compares case-insensitively. Each row is one project with several properties set.
    /// </summary>
    [Theory]
    [InlineData(
        "BrutalEnginePublishSteps=TRUE", "BrutalEngineCook=False", "BrutalEngineCookLocked=true", "BrutalEngineCookWarningsAsErrors=false",
        "BrutalEngineLicenceFiles=True", "BrutalEngineCookCompression=auto", "BrutalEngineSymbols=separate", "BrutalEngineArchive=none",
        "BrutalEngineSigning=auto", "BrutalEngineCreditsTitle=Dev's Game, Part 2 (Remastered)")]
    [InlineData(
        "BrutalEnginePublishSteps=false", "BrutalEngineCook=TRUE", "BrutalEngineCookLocked=FALSE", "BrutalEngineCookWarningsAsErrors=True",
        "BrutalEngineLicenceFiles=false", "BrutalEngineCookCompression=none", "BrutalEngineSymbols=keep", "BrutalEngineArchive=zip",
        "BrutalEngineArchiveName=Game_1.0+build-X", "BrutalEngineSigning=off")]
    [InlineData(
        "BrutalEngineCookCompression=deflate", "BrutalEngineSymbols=delete", "BrutalEngineArchive=tar.gz",
        "BrutalEngineArchiveName=game", "BrutalEngineSigning=required")]
    [InlineData(
        "BrutalEngineCookCompression=BROTLI", "BrutalEngineSymbols=Keep", "BrutalEngineArchive=auto", "BrutalEngineSigning=Off")]
    [InlineData("BrutalEngineArchive=TAR.GZ", "BrutalEngineSigning=REQUIRED", "BrutalEngineCookJobs=32")]
    public async Task Accepts_ValidValues(params string[] assignments)
    {
        using var project = ScratchProject.Create(
            assignments.Select(a => a.Split('=', 2)).Select(p => new KeyValuePair<string, string>(p[0], p[1])));
        ScratchProject.AssertSucceeded(await project.MSBuildAsync(ScratchProject.PublishTargets, "-property:RuntimeIdentifier=linux-x64"));
    }

    [Fact]
    public async Task Accepts_TheDefaults()
    {
        using var project = ScratchProject.Create();
        _ = project.CreateFolder("Assets");
        ScratchProject.AssertSucceeded(await project.MSBuildAsync(ScratchProject.PublishTargets, "-property:RuntimeIdentifier=linux-x64"));
    }

    /// <summary>
    /// Each pair holds two invalid properties next to each other in the table, the later one first in the project
    /// body; only the earlier one's error is logged. Archiving is on, and the targets run as in a publish.
    /// </summary>
    [Theory]
    [InlineData("BrutalEngineCook=yes", "BrutalEnginePublishSteps=yes", "BEP0001")]
    [InlineData("BrutalEngineCookLocked=yes", "BrutalEngineCook=yes", "BEP0002")]
    [InlineData("BrutalEngineCookWarningsAsErrors=yes", "BrutalEngineCookLocked=yes", "BEP0003")]
    [InlineData("BrutalEngineCookJobs=0", "BrutalEngineCookWarningsAsErrors=yes", "BEP0004")]
    [InlineData("BrutalEngineCookCompression=zip", "BrutalEngineCookJobs=0", "BEP0005")]
    [InlineData("BrutalEngineLicenceFiles=yes", "BrutalEngineCookCompression=zip", "BEP0006")]
    [InlineData("BrutalEngineCreditsTitle=x*257", "BrutalEngineLicenceFiles=yes", "BEP0007")]
    [InlineData("BrutalEngineSymbols=none", "BrutalEngineCreditsTitle=x*257", "BEP0008")]
    [InlineData("BrutalEngineSymbolsDirectory=out/publish/s", "BrutalEngineSymbols=none", "BEP0009")]
    [InlineData("BrutalEngineArchive=rar", "BrutalEngineSymbolsDirectory=out/publish/s", "BEP0010")]
    [InlineData("BrutalEngineArchiveDirectory=out/publish/a", "BrutalEngineArchive=rar", "BEP0011")]
    [InlineData("BrutalEngineSigning=on", "BrutalEngineArchiveDirectory=out/publish/a", "BEP0013")]
    // The archive name is checked only when a publish writes an archive, after every other property, so a bad one never
    // hides another property's error (ArchiveName_CheckedOnlyWhenAnArchiveIsWritten).
    [InlineData("BrutalEngineArchiveName=My Game", "BrutalEngineSigning=on", "BEP0014")]
    [InlineData("BrutalEngineArchiveName=My Game", "BrutalEngineArchiveDirectory=out/publish/a", "BEP0013")]
    public async Task TwoInvalid_ReportsFirstInTableOrder(string later, string first, string code)
    {
        Dictionary<string, string> properties = new() { ["PublishDir"] = PublishDir, ["BrutalEngineArchive"] = "zip" };
        foreach (string assignment in (string[])[later, first])
        {
            string[] pair = assignment.Split('=', 2);
            properties[pair[0]] = Expand(pair[1]);
        }

        using var project = ScratchProject.Create(properties);
        ProcessResult result = await project.MSBuildAsync(ScratchProject.PublishTargets);

        string[] codes = [.. Regex.Matches(result.Output, @": error (BEP\d{4}): ").Select(m => m.Groups[1].Value)];
        Assert.True(codes is [var only] && only == code, $"Expected only {code}, got [{string.Join(", ", codes)}]:\n{result.Output}");
    }

    /// <summary>
    /// The archive name is checked only when a publish writes an archive, so a game whose default name is invalid (an
    /// assembly name with a space) still builds, and publishes without an archive.
    /// </summary>
    [Theory]
    [InlineData("none", "linux-x64", true, false)]
    [InlineData("zip", "linux-x64", false, false)] // a build writes no archive
    [InlineData("zip", "linux-x64", true, true)]
    [InlineData("Zip", "", true, true)]
    [InlineData("tar.gz", "osx-arm64", true, true)]
    [InlineData("auto", "linux-x64", true, true)] // tar.gz
    [InlineData("auto", "win-x64", true, true)] // zip
    [InlineData("auto", "osx-arm64", true, false)] // none
    [InlineData("auto", "", true, false)] // none
    public async Task ArchiveName_CheckedOnlyWhenAnArchiveIsWritten(string archive, string runtimeIdentifier, bool publish, bool fails)
    {
        using var project = ScratchProject.Create([new("AssemblyName", "My Game"), new("BrutalEngineArchive", archive)]);
        List<string> arguments = [publish ? ScratchProject.PublishTargets : ScratchProject.BuildTargets];
        if (runtimeIdentifier.Length > 0)
        {
            arguments.Add("-property:RuntimeIdentifier=" + runtimeIdentifier);
        }

        ProcessResult result = await project.MSBuildAsync([.. arguments]);

        if (fails)
        {
            string name = $"My Game-{ScratchProject.Version}-{runtimeIdentifier}";
            project.AssertFailedWith(result, "BEP0012", $"BrutalEngineArchiveName {ArchiveNameRule}, found '{name}'.");
        }
        else
        {
            ScratchProject.AssertSucceeded(result);
        }
    }

    /// <summary>
    /// A publish that never runs Build (without a build, or NativeAOT's optimized publish) still validates, before it
    /// resolves references: the validation also hooks BuildOnlySettings. No restore runs here, so a publish that got past
    /// the validation would fail with a different error.
    /// </summary>
    [Theory]
    [InlineData("-property:NoBuild=true")]
    [InlineData("-property:PublishAot=true", "-property:UseOptimizedPublish=true", "-property:RuntimeIdentifier=linux-x64")]
    public async Task Validation_RunsInAPublishThatSkipsBuild(params string[] arguments)
    {
        using var project = ScratchProject.Create([new("BrutalEngineCook", "yes")]);
        project.AssertFailedWith(
            await project.MSBuildAsync(["-target:Publish", .. arguments]), "BEP0002", Boolean("BrutalEngineCook", "yes"));
    }

    private static string Boolean(string property, string value) => $"{property} must be true or false, found '{value}'.";

    private static async Task AssertFailsAsync(
        string property, string value, string code, string message, string publishDir = PublishDir, bool archive = false)
    {
        Dictionary<string, string> properties = new() { ["PublishDir"] = publishDir };
        List<string> arguments = [ScratchProject.BuildTargets];
        if (archive)
        {
            properties["BrutalEngineArchive"] = "zip";
            arguments[0] = ScratchProject.PublishTargets;
        }

        if (value.Length == 0)
        {
            arguments.Add($"-property:{property}=");
        }
        else
        {
            properties[property] = Expand(value);
        }

        using var project = ScratchProject.Create(properties);
        project.AssertFailedWith(await project.MSBuildAsync([.. arguments]), code, message);
    }

    /// <summary>Expands <c>c*n</c> to the character c repeated n times; any other value is returned unchanged.</summary>
    private static string Expand(string value)
    {
        Match match = Regex.Match(value, @"^(.)\*([0-9]+)$");
        return match.Success ? new string(match.Groups[1].Value[0], int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)) : value;
    }
}
