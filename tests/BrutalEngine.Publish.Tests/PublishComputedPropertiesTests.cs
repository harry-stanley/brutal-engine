using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using BrutalEngine.Publish.Tests.Harness;
using Xunit;

namespace BrutalEngine.Publish.Tests;

/// <summary>
/// The computed properties a game reads: BrutalEngineVersion and BrutalEngineDevelopmentBuild (section 1, "The public
/// MSBuild contract"), and the PublishDocumentationFiles default the props file sets (section 4).
/// </summary>
[Trait("Category", "Publish")]
public sealed class PublishComputedPropertiesTests
{
    private const string VersionFile = "BrutalEngine.Runtime.Version.props";

    [Fact]
    public async Task Version_EmptyInRepo()
    {
        using var project = ScratchProject.Create();

        Assert.Equal("", await project.GetPropertyAsync("BrutalEngineVersion"));
    }

    [Fact]
    public async Task Version_FromPackedPackage()
    {
        using RuntimePackage package = await RuntimePackage.PackAsync();
        Assert.True(package.ReadEntry("buildTransitive/" + VersionFile) is not null, "No buildTransitive/" + VersionFile + " in the package.");
        Assert.Matches(new Regex(@"^[0-9]+\.[0-9]+\.[0-9]+"), package.Version);

        // The project imports the package's own props and targets, as NuGet does from buildTransitive/.
        using var project = ScratchProject.Create(buildDirectory: package.ExtractBuildTransitive());

        Assert.Equal(package.Version, await project.GetPropertyAsync("BrutalEngineVersion"));
    }

    /// <summary>
    /// BrutalEngineDevelopmentBuild is false exactly when a RuntimeHostConfigurationOption item
    /// BrutalEngine.Runtime.DevelopmentBuild has the value false. Items are evaluated after properties, so a target
    /// sets it before BeforeBuild, and the row reads it after that target.
    /// </summary>
    [Theory]
    [InlineData("Release", "", "false")] // the props file's item
    [InlineData("Debug", "", "true")] // no item
    [InlineData("Release", "true", "true")] // the switch turned on: the game replaces the item
    [InlineData("Debug", "false", "false")] // the switch turned off in a Debug build
    [InlineData("Debug", "False", "false")] // MSBuild compares case-insensitively, as the runtime parses the value
    [InlineData("Debug", "no", "true")] // only false turns it off
    public async Task DevelopmentBuild_ReleaseFalse_DebugTrue_SwitchOn(string configuration, string switchValue, string expected)
    {
        XElement? items = null;
        if (switchValue.Length > 0)
        {
            // An unrelated option with the value false comes first: only the switch's own item counts.
            items = new XElement(
                "ItemGroup",
                new XElement("RuntimeHostConfigurationOption", new XAttribute("Include", "Some.Other.Switch"), new XAttribute("Value", "false")),
                new XElement("RuntimeHostConfigurationOption", new XAttribute("Remove", "BrutalEngine.Runtime.DevelopmentBuild")),
                new XElement(
                    "RuntimeHostConfigurationOption",
                    new XAttribute("Include", "BrutalEngine.Runtime.DevelopmentBuild"),
                    new XAttribute("Value", switchValue),
                    new XAttribute("Trim", "true")));
        }

        using var project = ScratchProject.Create(itemGroup: items);

        Assert.Equal(
            expected,
            await project.GetPropertyAsync("BrutalEngineDevelopmentBuild", ScratchProject.BuildTargets, "-property:Configuration=" + configuration));
    }

    /// <summary>
    /// A publish that never runs Build runs BuildOnlySettings before it resolves references, and the computation hooks
    /// it too.
    /// </summary>
    [Fact]
    public async Task DevelopmentBuild_ComputedWithoutBeforeBuild()
    {
        using var project = ScratchProject.Create();

        Assert.Equal(
            "false",
            await project.GetPropertyAsync("BrutalEngineDevelopmentBuild", "-target:BuildOnlySettings", "-property:Configuration=Release"));
    }

    [Fact]
    public async Task PublishDocumentationFiles_DefaultsToFalse()
    {
        using var project = ScratchProject.Create();

        Assert.Equal("false", await project.GetPropertyAsync("PublishDocumentationFiles"));
    }

    [Fact]
    public async Task PublishDocumentationFiles_TheGameCanTurnItOn()
    {
        using var project = ScratchProject.Create([new("PublishDocumentationFiles", "true")]);

        Assert.Equal("true", await project.GetPropertyAsync("PublishDocumentationFiles"));
    }
}
