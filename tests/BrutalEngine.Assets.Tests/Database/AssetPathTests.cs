using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>Finding and loading assets by their paths (docs/design/assets.md section 3, "References and paths").</summary>
public sealed class AssetPathTests : IDisposable
{
    private readonly SourceRig _rig = new();
    private readonly List<AssetPack> _packs = [];
    private AssetDatabase? _created;

    private AssetDatabase Database => _created!;

    public void Dispose()
    {
        _created?.Dispose();
        _packs.ForEach(pack => pack.Dispose());
        _rig.Dispose();
    }

    // The number of the asset that has the path, or 0. Of a sidecar's assets it's the first, not the lowest: a.png declares 5 and
    // then 2, and z.png declares 3, as b.png does too, and then 4.
    [Theory]
    [InlineData("res://a.png", 5)]
    [InlineData("res://ui/b.png", 3)]
    [InlineData("res://z.png", 3)]
    [InlineData("res://A.png", 0)]
    [InlineData("res://ui/B.png", 0)]
    [InlineData("res://UI/b.png", 0)]
    [InlineData("user://a.png", 0)]
    [InlineData("res://b.png", 0)]
    [InlineData("res://ui", 0)]
    [InlineData("res://", 0)]
    [InlineData("res://a.png.meta", 0)]
    [InlineData("res://nothing.png", 0)]
    [InlineData("res://no-sidecar.png", 0)]
    [InlineData("res://declares-none.png", 0)]
    [InlineData("res://broken.png", 0)]
    public void Sources(string path, int expected)
    {
        _rig.AddSource("a.png", (Id(5), "BLOB"), (Id(2), "BLOB")).AddSource("ui/b.png", (Id(3), "BLOB")).AddSource("z.png", (Id(3), "BLOB"), (Id(4), "BLOB"));
        _rig.AddSource("declares-none.png").AddSource("broken.png", (Id(9), "BLOB")).Add("no-sidecar.png");
        _rig.Importer.Sidecars["broken.png.meta"] = () => new EngineError(ErrorKind.InvalidData, "broken");
        Create();

        AssertPath(path, expected);
    }

    [Fact]
    public void SharedFirstId_FailsToLoad()
    {
        _rig.AddSource("a.png", (Id(3), "BLOB")).AddSource("b.png", (Id(3), "BLOB"), (Id(4), "BLOB"));
        Create();
        AssetHandle<BytesAsset> handle = Database.Load<BytesAsset>(SourceRig.Path("b.png")).Value;

        Database.ProcessCompletions();

        Assert.Equal(new EngineError(ErrorKind.InvalidData, $"asset {Id(3)}: it is declared 2 times: in res://a.png.meta, res://b.png.meta"), Database.GetError(handle));
    }

    // Asset 2 has no path.
    [Theory]
    [InlineData("res://ui/a.png", 1)]
    [InlineData("res://b.bin", 3)]
    [InlineData("res://ui/c.png", 4)]
    [InlineData("res://ui/A.png", 0)]
    [InlineData("res://UI/a.png", 0)]
    [InlineData("user://ui/a.png", 0)]
    [InlineData("res://ui", 0)]
    [InlineData("res://", 0)]
    [InlineData("res://a.png", 0)]
    [InlineData("res://nothing.png", 0)]
    public void Packs(string path, int expected)
    {
        Create(isDevelopment: false);
        Mount("first.bepack", At(1, "ui/a.png"), At(2, null), At(3, "b.bin"));
        Mount("second.bepack", At(4, "ui/c.png"));

        AssertPath(path, expected);
    }

    // a.png is a source of asset 1 and the path of asset 2 in the pack. Asset 4 has the source d.png and the path e.png in the
    // pack. Asset 3 is only in the pack, where a sidecar that declares nothing has its path too.
    [Theory]
    [InlineData("res://a.png", 1, 1)]
    [InlineData("res://d.png", 4, 4)]
    [InlineData("res://e.png", 0, 0)]
    [InlineData("res://f.png", 3, 0)]
    public void SourceBeforePack(string path, int expected, int expectedWithoutPack)
    {
        _rig.AddSource("a.png", (Id(1), "BLOB")).AddSource("d.png", (Id(4), "BLOB")).AddSource("f.png");
        Create();
        AssetPack pack = Mount("game.bepack", At(2, "a.png"), At(3, "f.png"), At(4, "e.png"));

        AssertPath(path, expected);
        Database.ProcessCompletions();
        Database.UnmountPack(pack);
        AssertPath(path, expectedWithoutPack);
    }

    [Fact]
    public void DefaultPath_Throws()
    {
        Create();
        ArgumentException expected = Assert.Throws<ArgumentException>(() => _rig.Files.Exists(default));

        ArgumentException resolve = Assert.Throws<ArgumentException>(() => Database.TryResolve(default, out _));
        ArgumentException load = Assert.Throws<ArgumentException>(() => Database.Load<BytesAsset>(default(VfsPath), (AssetPriority)9));

        Assert.Equal((expected.Message, "path"), (resolve.Message, resolve.ParamName));
        Assert.Equal((expected.Message, "path"), (load.Message, load.ParamName));
    }

    // The arguments come before what the catalogue has, and every failure but the unknown path is the one of a load by id.
    [Fact]
    public void Load_FailsAsById()
    {
        Create(isDevelopment: false);
        Mount("game.bepack", At(1, "a.png"), new PackEntry(Id(2).ToString(), "none", []) { Path = "b.png" });

        Assert.Equal("priority", Assert.Throws<ArgumentOutOfRangeException>(() => Database.Load<BytesAsset>(SourceRig.Path("nothing"), (AssetPriority)9)).ParamName);
        Assert.Equal(Database.Load<Hero>(Id(1)).Error, Database.Load<Hero>(SourceRig.Path("a.png")).Error);
        Assert.Equal(Database.Load<Hero>(Id(2)).Error, Database.Load<Hero>(SourceRig.Path("b.png")).Error);
        Assert.Equal(0, Database.Statistics.Live);
    }

    // Without workers the assets are loaded in the order of their priority.
    [Fact]
    public void Load_PassesThePriorityOn()
    {
        Create(isDevelopment: false);
        TestLoader heroes = new("hero");
        Database.RegisterLoader(heroes);
        Mount("game.bepack", [.. ((int[])[1, 2, 3]).Select(number => Entry(number, "hero") with { Path = $"{number}" })]);
        _ = Database.Load<Hero>(SourceRig.Path("1"), AssetPriority.Low).Value;
        _ = Database.Load<Hero>(SourceRig.Path("2")).Value;
        _ = Database.Load<Hero>(SourceRig.Path("3"), AssetPriority.High).Value;

        Database.ProcessCompletions();

        Assert.Equal([Id(3), Id(2), Id(1)], heroes.Calls.Select(call => call.Id));
    }

    // Asset 1 has a source and asset 2 is in a pack. No warm-up: the first calls count too.
    [Fact]
    public void Load_OfALoadedAsset_DoesNotAllocate()
    {
        _rig.AddImport("a.png", Id(1), "BLOB", new byte[1]);
        Create();
        Mount("game.bepack", At(2, "b.bin"));
        VfsPath[] paths = [SourceRig.Path("a.png"), SourceRig.Path("b.bin")];
        AssetHandle<BytesAsset>[] loaded = [Database.LoadNow<BytesAsset>(Id(1)).Value, Database.LoadNow<BytesAsset>(Id(2)).Value];

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            foreach (VfsPath path in paths)
            {
                _ = Database.Load<BytesAsset>(path).Value;
            }
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((0, 1_001, 1_001), (allocated, Database.GetReferenceCount(loaded[0]), Database.GetReferenceCount(loaded[1])));
    }

    // Asset 5 of the refused pack has the path of asset 8. With sources, neither of the two packs' entries is what the path leads to,
    // and asset 7 of the refused pack would be hidden.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedPath_IsNotMounted(bool hasSource)
    {
        if (hasSource)
        {
            _rig.AddSource("elsewhere.png", (Id(8), "BLOB")).AddSource("ui/b.png", (Id(7), "BLOB"));
        }

        Create();
        Mount("other.bepack", At(10, null), At(11, "ui/z.png"));
        AssetPack mounted = Mount("mounted.bepack", At(8, "ui/b.png"));
        Mount("later.bepack", At(12, "later.png"));
        int count = Database.CatalogueCount;
        int logged = _rig.Sink.Entries.Count;
        AssetPack refused = Open("refused.bepack", At(1, "new.png"), At(2, null), At(5, "ui/b.png"), At(6, "ui/z.png"), At(7, null));

        // The first in the order of the ids is named. An id that is there already comes before any path.
        AssertRefused(refused, "refused.bepack: the pack can't be mounted, because path res://ui/b.png is also in mounted.bepack, which is mounted");
        AssertRefused(
            Open("both.bepack", At(3, "ui/b.png"), At(12, "both.png")),
            $"both.bepack: the pack can't be mounted, because asset {Id(12)} is also in later.bepack, which is mounted");

        // With sources, the only asset of this one would be hidden itself.
        AssertRefused(
            Open("hidden.bepack", At(7, "ui/z.png")),
            "hidden.bepack: the pack can't be mounted, because path res://ui/z.png is also in other.bepack, which is mounted");
        Assert.Equal((count, logged), (Database.CatalogueCount, _rig.Sink.Entries.Count));
        Assert.False(Database.Contains(Id(1)) || Database.TryResolve(SourceRig.Path("new.png"), out _));
        Assert.Throws<InvalidOperationException>(() => Database.UnmountPack(refused));

        // Another case is another path, and a file can have the name of a folder in another pack.
        Mount("case.bepack", At(20, "ui/B.png"), At(22, null));
        Mount("file.bepack", At(21, "ui"));

        Database.UnmountPack(mounted);
        Database.UnmountPack(_packs[0]);
        Database.MountPack(refused).ThrowIfFailed();
        AssertPath("res://ui/b.png", hasSource ? 7 : 5);
        AssertPath("res://new.png", 1);
    }

    private static PackEntry At(int number, string? path) => Entry(number, "BLOB") with { Path = path };

    // Looks a path up, and loads it: that gives the same handle as by id, with a reference of its own, or takes none.
    private void AssertPath(string text, int expected)
    {
        var path = VfsPath.Parse(text);
        int live = Database.Statistics.Live;

        Assert.Equal((expected > 0, expected > 0 ? Id(expected) : default), (Database.TryResolve(path, out AssetId id), id));
        Result<AssetHandle<BytesAsset>> loaded = Database.Load<BytesAsset>(path);

        if (expected == 0)
        {
            Assert.Equal(new EngineError(ErrorKind.NotFound, $"{text}: no asset has this path"), loaded.Error);
            Assert.Equal(live, Database.Statistics.Live);
            return;
        }

        Assert.Equal(1, Database.GetReferenceCount(loaded.Value));
        Assert.Equal(loaded.Value, Database.Load<BytesAsset>(Id(expected)).Value);
        Assert.Equal(2, Database.GetReferenceCount(loaded.Value));
        Database.Release(loaded.Value);
        Database.Release(loaded.Value);
    }

    private void AssertRefused(AssetPack pack, string message) =>
        Assert.Equal(new EngineError(ErrorKind.InvalidData, message), Database.MountPack(pack).Error);

    private void Create(bool isDevelopment = true) =>
        _created = AssetDatabase.Create(isDevelopment ? _rig.Options : _rig.Options with { Importer = null, Files = null }).Value;

    private AssetPack Open(string name, params PackEntry[] entries)
    {
        _packs.Add(AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), name).Value);
        return _packs[^1];
    }

    private AssetPack Mount(string name, params PackEntry[] entries)
    {
        AssetPack pack = Open(name, entries);
        Database.MountPack(pack).ThrowIfFailed();
        return pack;
    }
}
