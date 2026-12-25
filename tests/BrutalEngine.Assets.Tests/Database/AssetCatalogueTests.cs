using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Platform.Vfs;
using CsCheck;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>What the asset database says about assets that aren't loaded (docs/design/assets.md section 3, "Catalogue queries").</summary>
public sealed class AssetCatalogueTests : IDisposable
{
    private readonly SourceRig _rig = new();
    private readonly AssetDatabase _database;
    private readonly AssetPack _pack = Open(At(2, "BLOB", "2.bin"), At(3, "BLOB", "a.png"), At(4, "hero", null), At(6, "none", "ui/6"));

    // Asset 2 has a source and is in the pack too. Asset 7 is declared by two sidecars, and is the second asset of the first one.
    public AssetCatalogueTests()
    {
        _rig.AddSource("a.png", (Id(5), "anim"), (Id(2), "hero")).AddSource("b.png", (Id(8), "BLOB"), (Id(7), "hero")).AddSource("c.png", (Id(7), "BLOB"));
        _database = AssetDatabase.Create(_rig.Options).Value;
        _database.RegisterLoader(new TestLoader("hero"));
        _database.MountPack(_pack).ThrowIfFailed();
    }

    public void Dispose()
    {
        _database.Dispose();
        _pack.Dispose();
        _rig.Dispose();
    }

    [Fact]
    public void GetCatalogue_AppendsInIdOrder()
    {
        AssetSource first = new(Id(9), AssetKind.FromCode("mine"), SourceRig.Path("mine"));
        AssetSource[] sources = [Source(2, "hero", "a.png"), Source(5, "anim", "a.png"), Source(7, "hero", "b.png"), Source(8, "BLOB", "b.png")];
        AssetSource[] all = [sources[0], Source(3, "BLOB", "a.png"), Source(4, "hero", null), sources[1], Source(6, "none", "ui/6"), .. sources[2..]];
        List<AssetSource> list = [first];

        _database.GetCatalogue(list);
        Assert.Equal([first, .. all], list);
        Assert.Equal(7, _database.CatalogueCount);

        _database.GetCatalogue(list);
        Assert.Equal([first, .. all, .. all], list);

        // A refused unmount changes nothing.
        AssetHandle<BytesAsset> used = _database.LoadNow<BytesAsset>(Id(3)).Value;
        Assert.Throws<InvalidOperationException>(() => _database.UnmountPack(_pack));
        Assert.Equal(7, _database.CatalogueCount);
        _database.Release(used);
        _database.ProcessCompletions();

        _database.UnmountPack(_pack);
        list.Clear();
        _database.GetCatalogue(list);
        Assert.Equal(sources, list);
        Assert.Equal(4, _database.CatalogueCount);
        Assert.Equal(0, _database.Statistics.Live);
        Assert.Equal("destination", Assert.Throws<ArgumentNullException>(() => _database.GetCatalogue(null!)).ParamName);
    }

    [Theory]
    [InlineData(2, "res://a.png")]
    [InlineData(3, "res://a.png")]
    [InlineData(4, null)]
    [InlineData(5, "res://a.png")]
    [InlineData(6, "res://ui/6")]
    [InlineData(7, "res://b.png")]
    [InlineData(1, null)]
    [InlineData(0, null)]
    public void TryGetSourcePath(int number, string? expected)
    {
        bool found = _database.TryGetSourcePath(number == 0 ? default : Id(number), out VfsPath path);

        Assert.Equal((expected is not null, expected ?? ""), (found, path.ToString()));
    }

    // Asset 2's kind in the pack, whose loader makes something else, doesn't count. Asset 7 can be asked for, but fails.
    [Theory]
    [InlineData(2, nameof(Hero), true)]
    [InlineData(2, nameof(BytesAsset), false)]
    [InlineData(2, nameof(Object), false)]
    [InlineData(3, nameof(BytesAsset), true)]
    [InlineData(3, nameof(Hero), false)]
    [InlineData(5, nameof(Hero), false)]
    [InlineData(6, nameof(BytesAsset), false)]
    [InlineData(7, nameof(Hero), true)]
    [InlineData(1, nameof(Hero), false)]
    [InlineData(0, nameof(Hero), false)]
    public void CanLoad(int number, string type, bool expected)
    {
        AssetId id = number == 0 ? default : Id(number);

        (bool can, bool isTaken) = type switch
        {
            nameof(Hero) => (_database.CanLoad<Hero>(id), _database.Load<Hero>(id).IsSuccess),
            nameof(BytesAsset) => (_database.CanLoad<BytesAsset>(id), _database.Load<BytesAsset>(id).IsSuccess),
            _ => (_database.CanLoad<object>(id), _database.Load<object>(id).IsSuccess),
        };

        Assert.Equal((expected, expected), (can, isTaken));
    }

    [Fact]
    public void CanLoad_OnceTheKindHasALoader()
    {
        Assert.False(_database.CanLoad<Hero>(Id(5)));
        _database.RegisterLoader(new TestLoader("anim"));
        Assert.True(_database.CanLoad<Hero>(Id(5)));
    }

    // No warm-up: the first calls count too. Asset 3's path is the pack's, so making it allocates, and only that.
    [Fact]
    public void Lookups_DoNotAllocate()
    {
        VfsPath[] paths = [SourceRig.Path("a.png"), SourceRig.Path("2.bin"), SourceRig.Path("ui/6"), SourceRig.Path("ui"), VfsPath.Parse("user://a.png")];
        AssetId[] ids = [Id(5), Id(4), Id(7), Id(1), default];
        int resolved = 0;
        int found = 0;
        int loadable = 0;

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            foreach (VfsPath path in paths)
            {
                resolved += _database.TryResolve(path, out _) ? 1 : 0;
            }

            foreach (AssetId id in ids)
            {
                found += _database.TryGetSourcePath(id, out _) ? 1 : 0;
                loadable += _database.CanLoad<Hero>(id) ? 1 : 0;
            }

            found += _database.CatalogueCount == 7 && _database.Graphics is null ? 1 : 0;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((0, 2_000, 3_000, 2_000), (allocated, resolved, found, loadable));
    }

    // The first round makes what the sorting needs. After it, only the paths of a pack's assets are made: 3 and 6 have one.
    [Fact]
    public void GetCatalogue_AllocatesThePacksPaths()
    {
        List<AssetSource> list = new(100);
        (AssetId first, AssetId second) = (Id(3), Id(6));
        long paths = 0;
        long withPack = 0;
        for (int round = 0; round < 2; round++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            _ = _database.TryGetSourcePath(first, out _) && _database.TryGetSourcePath(second, out _);
            long between = GC.GetAllocatedBytesForCurrentThread();
            _database.GetCatalogue(list);
            withPack = GC.GetAllocatedBytesForCurrentThread() - between;
            paths = between - start;
        }

        _database.UnmountPack(_pack);
        long before = GC.GetAllocatedBytesForCurrentThread();
        _database.GetCatalogue(list);
        long withoutPack = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(paths > 0 && withPack == paths, $"The two paths take {paths} bytes, and the call {withPack}.");
        Assert.Equal((0, 7 + 7 + 4), (withoutPack, list.Count));
    }

    // The table of a random catalogue against one that is made here: up to 5 sidecars with up to 3 ids each, repeats included,
    // and up to 4 packs, some of which clash. Then the first pack goes again.
    [Fact]
    public void RandomCatalogue_IsComplete()
    {
        Gen<int[]> sidecar = Gen.Int[1, 12].Array[0, 3];
        Gen<(int Id, int Path)[]> pack = Gen.Select(Gen.Int[1, 12], Gen.Int[-3, 9]).Array[0, 4];
        int clashes = 0;
        int hidden = 0;
        Gen.Select(sidecar.Array[0, 5], pack.Array[0, 4]).Sample(
            (sidecars, packs) =>
            {
                using SourceRig rig = new();
                for (int i = 0; i < sidecars.Length; i++)
                {
                    rig.AddSource($"p{i}", [.. sidecars[i].Select(id => (Id(id), $"s{i:000}"))]);
                }

                using AssetDatabase database = AssetDatabase.Create(rig.Options).Value;
                List<(AssetPack Pack, (int Id, int Path)[] Entries)> mounted = [];
                foreach ((int Id, int Path)[] random in packs)
                {
                    // Ids and paths are unique in a pack. A negative number stands for no path.
                    (int Id, int Path)[] entries = [.. random.DistinctBy(e => e.Id).DistinctBy(e => e.Path < 0 ? -e.Id - 10 : e.Path)];
                    AssetPack opened = Open([.. entries.Select(e => At(e.Id, "BLOB", e.Path < 0 ? null : $"p{e.Path}"))]);
                    bool isClash = mounted.SelectMany(m => m.Entries).Any(m => entries.Any(e => e.Id == m.Id || (e.Path >= 0 && e.Path == m.Path)));
                    Assert.Equal(!isClash, database.MountPack(opened).IsSuccess);
                    if (isClash)
                    {
                        Interlocked.Increment(ref clashes);
                        opened.Dispose();
                    }
                    else
                    {
                        mounted.Add((opened, entries));
                    }
                }

                AssertCatalogue();
                if (mounted.Count > 0)
                {
                    database.UnmountPack(mounted[0].Pack);
                    mounted[0].Pack.Dispose();
                    mounted.RemoveAt(0);
                    AssertCatalogue();
                }

                mounted.ForEach(m => m.Pack.Dispose());

                void AssertCatalogue()
                {
                    SortedDictionary<int, AssetSource> expected = [];
                    int?[] first = new int?[10];
                    for (int i = 0; i < sidecars.Length; i++)
                    {
                        first[i] = sidecars[i].Length > 0 ? sidecars[i][0] : null;
                        foreach (int id in sidecars[i])
                        {
                            expected.TryAdd(id, Source(id, $"s{i:000}", $"p{i}"));
                        }
                    }

                    foreach ((int id, int path) in mounted.SelectMany(m => m.Entries))
                    {
                        if (!expected.TryAdd(id, Source(id, "BLOB", path < 0 ? null : $"p{path}")))
                        {
                            Interlocked.Increment(ref hidden);
                        }
                        else if (path >= 0)
                        {
                            first[path] ??= id;
                        }
                    }

                    List<AssetSource> all = [];
                    database.GetCatalogue(all);
                    Assert.Equal(expected.Values, all);
                    Assert.Equal(all.Count, database.CatalogueCount);
                    Assert.All(all, asset => Assert.Equal((!asset.SourcePath.IsDefault, asset.SourcePath), (database.TryGetSourcePath(asset.Id, out VfsPath path), path)));
                    for (int i = 0; i < first.Length; i++)
                    {
                        AssetId? id = database.TryResolve(SourceRig.Path($"p{i}"), out AssetId found) ? found : null;
                        Assert.Equal(first[i] is int number ? Id(number) : null, id);
                    }
                }
            },
            iter: 1_000);

        Assert.True(clashes > 100 && hidden > 100, $"{clashes} packs clashed and {hidden} entries were hidden.");
    }

    private static AssetSource Source(int number, string kind, string? path) =>
        new(Id(number), AssetKind.FromCode(kind), path is null ? default : SourceRig.Path(path));

    private static PackEntry At(int number, string kind, string? path) => Entry(number, kind) with { Path = path };

    private static AssetPack Open(params PackEntry[] entries) => AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack").Value;
}
