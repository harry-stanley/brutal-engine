using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>The asset database's packs and its catalogue queries (docs/design/assets.md section 3, "Packs").</summary>
public sealed class AssetDatabasePackTests : IDisposable
{
    // Rounds of the allocation window: enough that one stray allocation per call can't hide.
    private const int AllocationRounds = 1_000;

    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly List<AssetPack> _opened = [];
    private readonly AssetDatabase _database;

    public AssetDatabasePackTests() => _database = Create();

    public void Dispose()
    {
        _database.Dispose();
        _opened.ForEach(pack => pack.Dispose());
        _logger.Dispose();
    }

    [Fact]
    public void Mounted_IdsAreInTheCatalogue()
    {
        // Ids of the two packs alternate, and no two assets of a pack are of one kind.
        AssetPack first = Open("first.bepack", (1, "BLOB"), (3, "TXTR"), (5, "hero"));
        AssetPack second = Open("second.bepack", (2, "hero"), (4, "BLOB"));
        AssertCatalogue();

        Mount(first);
        AssertCatalogue((1, "BLOB"), (3, "TXTR"), (5, "hero"));

        Mount(second);
        AssertCatalogue((1, "BLOB"), (2, "hero"), (3, "TXTR"), (4, "BLOB"), (5, "hero"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(9)]
    public void DuplicateId_MountsNothing(int duplicate)
    {
        // The refused pack has the ids 1, 5 and 9, so the duplicate is its first, middle or last. The pack that has the id
        // already is neither the first mounted nor the last.
        AssetPack other = Open("other.bepack", (4, "BLOB"));
        AssetPack mounted = Open("mounted.bepack", (duplicate, "TXTR"), (7, "BLOB"));
        AssetPack later = Open("later.bepack", (3, "BLOB"));
        AssetPack refused = Open("refused.bepack", (1, "hero"), (5, "hero"), (9, "hero"));
        Mount(other);
        Mount(mounted);
        Mount(later);

        Assert.True(_database.MountPack(refused).TryGetError(out EngineError error));

        Assert.Equal(ErrorKind.InvalidData, error.Kind);
        Assert.Equal(
            $"refused.bepack: the pack can't be mounted, because asset {Id(duplicate)} is also in mounted.bepack, which is mounted",
            error.Message);
        AssertCatalogue((3, "BLOB"), (4, "BLOB"), (duplicate, "TXTR"), (7, "BLOB"));
        Assert.Throws<InvalidOperationException>(() => _database.UnmountPack(refused));

        _database.UnmountPack(mounted);
        Mount(refused);
        AssertCatalogue((1, "hero"), (3, "BLOB"), (4, "BLOB"), (5, "hero"), (9, "hero"));
    }

    [Fact]
    public void AnotherPackOverTheSameBytes_IsADuplicate()
    {
        Mount(Open("game.bepack", (1, "BLOB")));
        AssetPack copy = Open("game.bepack", (1, "BLOB"));

        Assert.True(_database.MountPack(copy).TryGetError(out EngineError error));

        Assert.Equal(ErrorKind.InvalidData, error.Kind);
        Assert.Equal(
            $"game.bepack: the pack can't be mounted, because asset {Id(1)} is also in game.bepack, which is mounted",
            error.Message);
    }

    [Theory]
    [InlineData("mount null", null)]
    [InlineData("mount twice", "Pack mounted.bepack is already mounted in this asset database.")]
    [InlineData("unmount null", null)]
    [InlineData("unmount without mounting", "Pack other.bepack isn't mounted in this asset database.")]
    [InlineData("unmount twice", "Pack other.bepack isn't mounted in this asset database.")]
    [InlineData("unmount from another database", "Pack other.bepack isn't mounted in this asset database.")]
    public void Misuse_Throws(string misuse, string? message)
    {
        AssetPack mounted = Open("mounted.bepack", (1, "BLOB"), (2, "TXTR"));
        AssetPack other = Open("other.bepack", (3, "BLOB"));
        Mount(mounted);
        using AssetDatabase another = Create();
        another.MountPack(other).ThrowIfFailed();
        Action call = misuse switch
        {
            "mount null" => () => _database.MountPack(null!).ThrowIfFailed(),
            "mount twice" => () => _database.MountPack(mounted).ThrowIfFailed(),
            "unmount null" => () => _database.UnmountPack(null!),
            "unmount twice" => UnmountOther,
            _ => () => _database.UnmountPack(other),
        };
        if (misuse == "unmount twice")
        {
            Mount(other);
            UnmountOther();
        }

        Exception? thrown = Record.Exception(call);

        if (message is null)
        {
            Assert.Equal("pack", Assert.IsType<ArgumentNullException>(thrown).ParamName);
        }
        else
        {
            Assert.Equal(message, Assert.IsType<InvalidOperationException>(thrown).Message);
        }

        // Neither database has changed.
        AssertCatalogue((1, "BLOB"), (2, "TXTR"));
        Assert.True(another.Contains(Id(3)));

        void UnmountOther() => _database.UnmountPack(other);
    }

    [Fact]
    public void EmptyPack_Mounts()
    {
        AssetPack empty = Open("empty.bepack");
        AssetPack alsoEmpty = Open("also-empty.bepack");
        Mount(Open("game.bepack", (1, "BLOB")));

        Mount(empty);
        Mount(alsoEmpty);
        Assert.Throws<InvalidOperationException>(() => _database.MountPack(empty).ThrowIfFailed());

        _database.UnmountPack(empty);
        Assert.Throws<InvalidOperationException>(() => _database.UnmountPack(empty));
        _database.UnmountPack(alsoEmpty);
        AssertCatalogue((1, "BLOB"));
    }

    [Fact]
    public void Unmount_RemovesOwnIds()
    {
        AssetPack first = Open("first.bepack", (1, "BLOB"), (4, "TXTR"));
        AssetPack second = Open("second.bepack", (2, "hero"), (5, "BLOB"), (7, "TXTR"));
        AssetPack third = Open("third.bepack", (3, "TXTR"), (6, "hero"));
        Mount(first);
        Mount(second);
        Mount(third);

        _database.UnmountPack(second);
        AssertCatalogue((1, "BLOB"), (3, "TXTR"), (4, "TXTR"), (6, "hero"));

        // The pack is still open, and can be mounted again.
        byte[] content = new byte[1];
        second.ReadContent(0, content).ThrowIfFailed();
        Assert.Equal([2], content);
        Mount(second);
        _database.UnmountPack(first);
        AssertCatalogue((2, "hero"), (3, "TXTR"), (5, "BLOB"), (6, "hero"), (7, "TXTR"));
    }

    [Fact]
    public void Unmount_WithLoadedAsset_Throws()
    {
        // The loaded asset is neither the first nor the last of its pack, and the pack is the second mounted. An asset of
        // another pack is loaded before it, and one after it.
        AssetPack unused = Open("unused.bepack", (1, "BLOB"));
        AssetPack used = Open("used.bepack", (2, "BLOB"), (3, "BLOB"), (4, "BLOB"));
        Mount(unused);
        Mount(used);
        Mount(Open("other.bepack", (5, "BLOB"), (6, "BLOB")));
        _ = _database.LoadNow<BytesAsset>(Id(5)).Value;
        AssetHandle<BytesAsset> handle = _database.LoadNow<BytesAsset>(Id(3)).Value;
        _ = _database.LoadNow<BytesAsset>(Id(6)).Value;

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => _database.UnmountPack(used));

        Assert.Equal($"Pack used.bepack can't be unmounted, because its asset {Id(3)} is loaded.", refused.Message);
        AssertCatalogue((1, "BLOB"), (2, "BLOB"), (3, "BLOB"), (4, "BLOB"), (5, "BLOB"), (6, "BLOB"));
        Assert.Throws<InvalidOperationException>(() => _database.MountPack(used).ThrowIfFailed());
        Assert.Equal([3], _database.Get(handle).Data.ToArray());

        _database.UnmountPack(unused);
        AssertCatalogue((2, "BLOB"), (3, "BLOB"), (4, "BLOB"), (5, "BLOB"), (6, "BLOB"));
    }

    [Theory]
    [InlineData(false, "is still loading.")]
    [InlineData(true, "has failed to load, but still has references.")]
    public void UnmountPack_WithQueuedOrFailedAsset_Throws(bool failed, string state)
    {
        AssetPack pack = Open("used.bepack", (1, "BLOB"), (2, "BLOB"));
        Mount(pack);
        AssetHandle<BytesAsset> handle = _database.Load<BytesAsset>(Id(2)).Value;
        if (failed)
        {
            pack.Dispose();
            _database.ProcessCompletions();
        }

        AssertRefused(state);
        _database.Release(handle);
        AssertRefused("has no references left but isn't unloaded: call ProcessCompletions first.");
        AssertCatalogue((1, "BLOB"), (2, "BLOB"));

        _database.ProcessCompletions();
        _database.UnmountPack(pack);
        AssertCatalogue();

        void AssertRefused(string reason) => Assert.Equal(
            $"Pack used.bepack can't be unmounted, because its asset {Id(2)} {reason}",
            Assert.Throws<InvalidOperationException>(() => _database.UnmountPack(pack)).Message);
    }

    [Fact]
    public void DisposedPack_StaysInTheCatalogue()
    {
        AssetPack before = Open("before.bepack", (1, "BLOB"));
        AssetPack after = Open("after.bepack", (2, "hero"));

        before.Dispose();
        Mount(before);
        Mount(after);
        after.Dispose();
        AssertCatalogue((1, "BLOB"), (2, "hero"));

        _database.UnmountPack(before);
        _database.UnmountPack(after);
        AssertCatalogue();
    }

    [Fact]
    public void Queries_DoNotAllocate()
    {
        Mount(Open("first.bepack", (1, "BLOB"), (3, "TXTR")));
        Mount(Open("second.bepack", (2, "hero")));

        // A hit in each pack, an unknown id and the none id, in ids made before the window.
        AssetId[] ids = [Id(1), Id(2), Id(8), default];
        _ = Exercise(ids, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = Exercise(ids, AllocationRounds);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Per round: both queries find two ids, and the two kinds.
        Assert.Equal(AllocationRounds * (4L + AssetKind.Bytes.Value + AssetKind.FromCode("hero").Value), checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private long Exercise(AssetId[] ids, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            foreach (AssetId id in ids)
            {
                checksum += _database.Contains(id) ? 1 : 0;
                checksum += _database.TryGetKind(id, out AssetKind kind) ? 1 : 0;
                checksum += kind.Value;
            }
        }

        return checksum;
    }

    // Asserts that the catalogue has exactly the given ids, of all the ids the packs here use, each with its kind.
    private void AssertCatalogue(params (int Id, string Kind)[] expected)
    {
        Dictionary<int, string> kinds = expected.ToDictionary(e => e.Id, e => e.Kind);
        for (int number = 0; number < 12; number++)
        {
            // Number 0 is the none id.
            AssetId id = number == 0 ? default : Id(number);
            bool found = _database.TryGetKind(id, out AssetKind kind);

            Assert.Equal(kinds.ContainsKey(number), found);
            Assert.Equal(found, _database.Contains(id));
            Assert.Equal(kinds.GetValueOrDefault(number, "none"), kind.ToString());
        }
    }

    private void Mount(AssetPack pack) => _database.MountPack(pack).ThrowIfFailed();

    private AssetDatabase Create() => AssetDatabase.Create(new() { Logger = _logger }).Value;

    // Opens a pack with one uncompressed asset per id, which the test disposes.
    private AssetPack Open(string name, params (int Id, string Kind)[] assets)
    {
        byte[] bytes = PackWriter.Write([.. assets.Select(a => new PackEntry(Id(a.Id).ToString(), a.Kind, [(byte)a.Id]))]);
        AssetPack pack = AssetPack.Open(new MemoryStream(bytes), name).Value;
        _opened.Add(pack);
        return pack;
    }

    // The ids sort by number, so a pack's entries are in the order of theirs.
    private static AssetId Id(int number) => AssetId.Parse($"0f8fad5b-d9cb-469f-a165-7086772895{number:00}");
}
