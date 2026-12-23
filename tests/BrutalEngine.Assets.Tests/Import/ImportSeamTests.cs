using System;
using System.Threading;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Assets.Tests.Import;

/// <summary>
/// The contract between the asset database and whoever imports source files for it (docs/design/assets.md, section 4).
/// </summary>
public sealed class ImportSeamTests
{
    private const string HeroText = "0f8fad5b-d9cb-469f-a165-70867728950e";

    private static readonly AssetSource _hero = new(AssetId.Parse(HeroText), AssetKind.Texture, VfsPath.Parse("res://hero.png"));

    private readonly VirtualFileSystem _files = new();

    [Fact]
    public void Records_DefaultsAndEquality()
    {
        Assert.Equal(_hero, new AssetSource(AssetId.Parse(HeroText), AssetKind.Texture, VfsPath.Parse("res://hero.png")));
        Assert.NotEqual(_hero, _hero with { SourcePath = VfsPath.Parse("res://Hero.png") });

        AssetImportRequest request = Request(_hero);
        Assert.Equal(CancellationToken.None, request.CancellationToken);
        Assert.Equal(request, Request(_hero));
        Assert.NotEqual(request, request with { Files = new VirtualFileSystem() });

        ReadOnlyMemory<byte> data = new byte[] { 1, 2, 3 };
        ImportedAsset asset = new() { Data = data };
        Assert.Empty(asset.Dependencies);
        Assert.Equal(asset, new ImportedAsset { Data = data });

        // By reference: the same content elsewhere is something else.
        Assert.NotEqual(asset, asset with { Data = data.ToArray() });
        Assert.NotEqual(asset with { Dependencies = new[] { _hero.Id } }, asset with { Dependencies = new[] { _hero.Id } });
    }

    [Fact]
    public void Request_ToString()
    {
        Assert.Equal(
            $"AssetImportRequest {{ Source = AssetSource {{ Id = {HeroText}, Kind = TXTR, SourcePath = res://hero.png }}, MetaPath = res://hero.png.meta }}",
            Request(_hero).ToString());
    }

    private AssetImportRequest Request(AssetSource source) =>
        new() { Source = source, MetaPath = VfsPath.Parse($"{source.SourcePath}.meta"), Files = _files };
}
