using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BrutalEngine.Publish.Tests.Harness;
using Xunit;

namespace BrutalEngine.Publish.Tests;

/// <summary>
/// LT-DEF: each property of the public MSBuild contract has the documented default when the game leaves it unset
/// (docs/design/publishing.md section 1, "The public MSBuild contract").
/// </summary>
[Trait("Category", "Publish")]
public sealed class PublishPropertyDefaultsTests
{
    [Fact]
    public Task Default_BrutalEnginePublishSteps() => AssertDefaultAsync("BrutalEnginePublishSteps", "true");

    [Fact]
    public Task Default_BrutalEngineAssetsDirectory() => AssertDefaultAsync("BrutalEngineAssetsDirectory", "Assets/");

    [Fact]
    public Task Default_BrutalEngineCookCommand() => AssertDefaultAsync("BrutalEngineCookCommand", "");

    [Fact]
    public Task Default_BrutalEngineCookLocked() => AssertDefaultAsync("BrutalEngineCookLocked", "false");

    [Fact]
    public Task Default_BrutalEngineCookWarningsAsErrors() => AssertDefaultAsync("BrutalEngineCookWarningsAsErrors", "false");

    [Fact]
    public Task Default_BrutalEngineCookJobs() => AssertDefaultAsync("BrutalEngineCookJobs", "");

    [Fact]
    public Task Default_BrutalEngineCookCompression() => AssertDefaultAsync("BrutalEngineCookCompression", "auto");

    [Fact]
    public Task Default_BrutalEngineLicenceFiles() => AssertDefaultAsync("BrutalEngineLicenceFiles", "true");

    [Fact]
    public Task Default_BrutalEngineSymbols() => AssertDefaultAsync("BrutalEngineSymbols", "separate");

    [Fact]
    public Task Default_BrutalEngineArchive() => AssertDefaultAsync("BrutalEngineArchive", "none");

    [Fact]
    public Task Default_BrutalEngineSigning() => AssertDefaultAsync("BrutalEngineSigning", "auto");

    [Fact]
    public Task Default_BrutalEngineSignCommand() => AssertDefaultAsync("BrutalEngineSignCommand", "");

    [Fact]
    public async Task Default_BrutalEngineCook_TrueWhenTheAssetsFolderExists()
    {
        using var project = ScratchProject.Create();
        _ = project.CreateFolder("Assets");

        Assert.Equal("true", await project.GetPropertyAsync("BrutalEngineCook"));
    }

    [Fact]
    public async Task Default_BrutalEngineCook_FalseWithoutTheAssetsFolder()
    {
        using var project = ScratchProject.Create();

        Assert.Equal("false", await project.GetPropertyAsync("BrutalEngineCook"));
    }

    [Theory]
    [InlineData("Content", "Content/", "true")] // the game's own folder, relative to the project
    [InlineData("Assets", "Content/", "false")] // only the folder the property names counts
    [InlineData("Content", "Content", "true")] // no trailing slash
    public async Task Default_BrutalEngineCook_FollowsTheAssetsDirectory(string folder, string assetsDirectory, string expected)
    {
        using var project = ScratchProject.Create([new("BrutalEngineAssetsDirectory", assetsDirectory)]);
        _ = project.CreateFolder(folder);

        Assert.Equal(expected, await project.GetPropertyAsync("BrutalEngineCook"));
    }

    [Fact]
    public async Task Default_BrutalEngineCook_TrueForAFullyQualifiedAssetsDirectory()
    {
        using var project = ScratchProject.Create();
        string assets = project.CreateFolder(Path.Combine("elsewhere", "GameAssets"));

        Assert.Equal("true", await project.GetPropertyAsync("BrutalEngineCook", "-property:BrutalEngineAssetsDirectory=" + assets));
    }

    [Fact]
    public async Task Default_BrutalEngineCreditsTitle_IsTheAssemblyNameWithoutAProduct()
    {
        using var project = ScratchProject.Create();

        Assert.Equal(ScratchProject.AssemblyName, await project.GetPropertyAsync("BrutalEngineCreditsTitle"));
    }

    [Fact]
    public async Task Default_BrutalEngineCreditsTitle_IsTheProduct()
    {
        using var project = ScratchProject.Create([new("Product", "Space Game")]);

        Assert.Equal("Space Game", await project.GetPropertyAsync("BrutalEngineCreditsTitle"));
    }

    [Fact]
    public async Task Default_BrutalEngineSymbolsDirectory_IsBesideThePublishFolder()
    {
        using var project = ScratchProject.Create();

        IReadOnlyDictionary<string, string> values = await project.GetPropertiesAsync(
            ["PublishDir", "BrutalEngineSymbolsDirectory"], "-property:RuntimeIdentifier=linux-x64");

        Assert.EndsWith("publish" + '\\', values["PublishDir"].Replace('/', '\\'), System.StringComparison.Ordinal);
        Assert.Equal(values["PublishDir"] + "../symbols/", values["BrutalEngineSymbolsDirectory"]);
    }

    [Fact]
    public async Task Default_BrutalEngineSymbolsDirectory_FollowsTheGamesPublishDir()
    {
        using var project = ScratchProject.Create();

        Assert.Equal("out/game/../symbols/", await project.GetPropertyAsync("BrutalEngineSymbolsDirectory", "-property:PublishDir=out/game/"));
    }

    [Fact]
    public async Task Default_BrutalEngineArchiveName_IsAssemblyNameVersionAndRuntimeIdentifier()
    {
        using var project = ScratchProject.Create();

        Assert.Equal(
            $"{ScratchProject.AssemblyName}-{ScratchProject.Version}-win-x64",
            await project.GetPropertyAsync("BrutalEngineArchiveName", "-property:RuntimeIdentifier=win-x64"));
    }

    [Fact]
    public async Task Default_BrutalEngineArchiveDirectory_IsAboveThePublishFolder()
    {
        using var project = ScratchProject.Create();

        IReadOnlyDictionary<string, string> values = await project.GetPropertiesAsync(["PublishDir", "BrutalEngineArchiveDirectory"]);

        Assert.Equal(values["PublishDir"] + "../", values["BrutalEngineArchiveDirectory"]);
        Assert.Equal("out/game/../", await project.GetPropertyAsync("BrutalEngineArchiveDirectory", "-property:PublishDir=out/game/"));
    }

    [Fact]
    public async Task Defaults_KeepTheGamesValues()
    {
        // A valid, non-default value for every property, set in the project body: the defaults are read after it.
        Dictionary<string, string> game = new()
        {
            ["BrutalEnginePublishSteps"] = "false",
            ["BrutalEngineAssetsDirectory"] = "Content/",
            ["BrutalEngineCook"] = "true",
            ["BrutalEngineCookCommand"] = "my-cooker --fast",
            ["BrutalEngineCookLocked"] = "true",
            ["BrutalEngineCookWarningsAsErrors"] = "true",
            ["BrutalEngineCookJobs"] = "3",
            ["BrutalEngineCookCompression"] = "brotli",
            ["BrutalEngineLicenceFiles"] = "false",
            ["BrutalEngineCreditsTitle"] = "Dev's Game",
            ["BrutalEngineSymbols"] = "keep",
            ["BrutalEngineSymbolsDirectory"] = "out/symbols/",
            ["BrutalEngineArchive"] = "zip",
            ["BrutalEngineArchiveName"] = "game-build",
            ["BrutalEngineArchiveDirectory"] = "out/archives/",
            ["BrutalEngineSigning"] = "off",
            ["BrutalEngineSignCommand"] = "sign-tool --key k",
        };
        using var project = ScratchProject.Create(game);

        IReadOnlyDictionary<string, string> values = await project.GetPropertiesAsync([.. game.Keys]);

        foreach ((string name, string value) in game)
        {
            Assert.True(values[name] == value, $"{name} is '{values[name]}', expected the game's '{value}'.");
        }
    }

    private static async Task AssertDefaultAsync(string property, string expected)
    {
        using var project = ScratchProject.Create();

        Assert.Equal(expected, await project.GetPropertyAsync(property));
    }
}
