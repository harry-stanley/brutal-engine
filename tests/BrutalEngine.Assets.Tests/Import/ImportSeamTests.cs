using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BrutalEngine.Core;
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

    private static readonly AssetSource _map = new(
        AssetId.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"), AssetKind.Bytes, VfsPath.Parse("res://maps/one.tmj"));

    private static readonly VfsPath _tileset = VfsPath.Parse("res://maps/tiles.tsj");

    private readonly VirtualFileSystem _files = new();

    /// <summary>
    /// Both imports are inside the importer at once. One of them fails because a file is missing, and still names it.
    /// </summary>
    [Fact]
    public void FakeImporter_AnswersThroughTheInterface()
    {
        using Barrier both = new(2);
        FakeImporter importer = new(both);

        // Without a default body, an importer that leaves a member out doesn't compile.
        Assert.All(typeof(IAssetImporter).GetMethods(), m => Assert.True(m.IsAbstract, m.Name));

        Assert.Equal([_hero], Declared(importer, "res://hero.png.meta"));
        Assert.Empty(Declared(importer, "res://part-of-an-atlas.png.meta"));
        Assert.Equal(ErrorKind.Unsupported, Create(importer, "res://notes.txt").Error.Kind);

        (Result<ImportedAsset> Result, IReadOnlyList<VfsPath> ReadPaths)[] imported = ImportAtOnce(importer, Request(_hero), Request(_map));

        Assert.Equal([1, 2, 3], imported[0].Result.Value.Data.ToArray());
        Assert.Equal([_map.Id], imported[0].Result.Value.Dependencies);
        Assert.Empty(imported[0].ReadPaths);
        Assert.Equal(ErrorKind.NotFound, imported[1].Result.Error.Kind);
        Assert.Equal([_tileset], imported[1].ReadPaths);
    }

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

    private static IReadOnlyList<AssetSource> Declared<T>(T importer, string metaPath)
        where T : IAssetImporter => importer.ReadMeta(new VirtualFileSystem(), VfsPath.Parse(metaPath)).Value;

    private static Result<IReadOnlyList<AssetSource>> Create<T>(T importer, string sourcePath)
        where T : IAssetImporter => importer.CreateMeta(new VirtualFileSystem(), VfsPath.Parse(sourcePath));

    /// <summary>Makes each request on a thread of its own, and gives the answers in the order of the requests.</summary>
    private static (Result<ImportedAsset> Result, IReadOnlyList<VfsPath> ReadPaths)[] ImportAtOnce<T>(T importer, params AssetImportRequest[] requests)
        where T : IAssetImporter
    {
        var answers = new (Result<ImportedAsset> Result, IReadOnlyList<VfsPath> ReadPaths)[requests.Length];
        var thrown = new Exception?[requests.Length];
        Thread[] threads =
        [
            .. requests.Select((request, i) => new Thread(() => thrown[i] = Record.Exception(() =>
            {
                Result<ImportedAsset> result = importer.Import(request, out IReadOnlyList<VfsPath> readPaths);
                answers[i] = (result, readPaths);
            }))),
        ];
        Array.ForEach(threads, t => t.Start());

        // Longer than the importer waits, so that its own failure is the one that shows.
        Assert.All(threads, t => Assert.True(t.Join(TimeSpan.FromSeconds(60)), "An import didn't return."));
        Assert.All(thrown, Assert.Null);
        return answers;
    }

    private AssetImportRequest Request(AssetSource source) =>
        new() { Source = source, MetaPath = VfsPath.Parse($"{source.SourcePath}.meta"), Files = _files };

    /// <summary>Knows a texture and a map, and holds an import until another one has come.</summary>
    private sealed class FakeImporter(Barrier both) : IAssetImporter
    {
        private readonly CancellationToken _token = TestContext.Current.CancellationToken;

        public Result<IReadOnlyList<AssetSource>> ReadMeta(VirtualFileSystem files, VfsPath metaPath)
        {
            AssetSource[] declared = [.. new[] { _hero, _map }.Where(s => metaPath == VfsPath.Parse($"{s.SourcePath}.meta"))];
            return declared;
        }

        public Result<IReadOnlyList<AssetSource>> CreateMeta(VirtualFileSystem files, VfsPath sourcePath) =>
            new EngineError(ErrorKind.Unsupported, $"'{sourcePath}': no importer handles it");

        public Result<ImportedAsset> Import(AssetImportRequest request, out IReadOnlyList<VfsPath> readPaths)
        {
            Assert.True(both.SignalAndWait(TimeSpan.FromSeconds(30), _token), "The other import didn't come.");
            if (request.Source == _map)
            {
                readPaths = [_tileset];
                return new EngineError(ErrorKind.NotFound, $"'{request.Source.SourcePath}' names '{_tileset}', which doesn't exist");
            }

            readPaths = [];
            return new ImportedAsset { Data = new byte[] { 1, 2, 3 }, Dependencies = [_map.Id] };
        }
    }
}
