using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Counting the references to loaded assets, and unloading them at the safe point (docs/design/assets.md sections 2 and 3).
/// </summary>
public sealed class ReferenceCountTests : IDisposable
{
    private readonly RecordingSink _sink = new();
    private readonly Logger _logger;
    private readonly List<AssetPack> _opened = [];
    private readonly AssetDatabase _database;
    private readonly TestLoader _heroes = new("hero");

    public ReferenceCountTests()
    {
        _logger = new(new LoggerOptions { Sinks = [_sink] });
        _database = Create(_heroes);
    }

    public void Dispose()
    {
        _database.Dispose();
        _opened.ForEach(pack => pack.Dispose());
        _logger.Dispose();
    }

    [Fact]
    public void Count_FollowsCalls()
    {
        Mount(Heroes(2));
        AssetHandle<Hero> other = Load(2);
        AssetHandle<Hero> hero = Load(1);
        Assert.Equal(1, _database.GetReferenceCount(hero));

        Assert.Equal(hero, Load(1));
        Assert.Equal(2, _database.GetReferenceCount(hero));
        _database.AddReference(hero);
        Assert.Equal(3, _database.GetReferenceCount(hero));

        // Stays readable at 0, until the unload.
        foreach (int left in (int[])[2, 1, 0])
        {
            _database.Release(hero);
            Assert.Equal(left, _database.GetReferenceCount(hero));
        }

        // Each asset has its own count, up to int.MaxValue.
        Assert.Equal(1, _database.GetReferenceCount(other));
        Record(2).References = int.MaxValue - 1;
        _database.AddReference(other);
        Assert.Equal(int.MaxValue, _database.GetReferenceCount(other));
    }

    [Fact]
    public void Unload_AtTheSafePoint()
    {
        Mount(Heroes(2));
        AssetHandle<Hero> other = Load(2);
        AssetHandle<Hero> hero = Load(1);
        _database.AddReference(hero);
        AssetHandle<Hero> copy = hero;
        Hero asset = _database.Get(hero);

        // One reference is left: nothing to unload.
        _database.Release(hero);
        _database.ProcessCompletions();
        Assert.Empty(_heroes.Released);

        // None is left, but the asset stays until the safe point.
        _database.Release(copy);
        Assert.Same(asset, _database.Get(hero));
        Assert.True(_database.TryGet(copy, out Hero? read));
        Assert.Same(asset, read);
        Assert.Equal(Id(1), _database.GetId(hero));
        Assert.Empty(_heroes.Released);

        _database.ProcessCompletions();

        (Hero released, AssetReleaseReason reason) = Assert.Single(_heroes.Released);
        Assert.Same(asset, released);
        Assert.Equal(AssetReleaseReason.Unloaded, reason);
        Assert.False(_database.TryGetRecord(Id(1), out _));
        AssertStale(hero);
        AssertStale(copy);

        // The other asset is untouched, and the unload isn't repeated, by a disposal either.
        _database.ProcessCompletions();
        Assert.Equal("2", _database.Get(other).Name);
        Assert.Equal(1, _database.GetReferenceCount(other));
        _database.Dispose();
        Assert.Equal(["1 Unloaded", "2 DatabaseDisposed"], Released());
    }

    [Fact]
    public void LoadNow_BeforeTheSafePoint_Revives()
    {
        Mount(Heroes(1));
        AssetHandle<Hero> hero = Load(1);
        Hero asset = _database.Get(hero);
        _database.Release(hero);

        Assert.Equal(hero, Load(1));

        Assert.Equal(1, _database.GetReferenceCount(hero));
        _database.ProcessCompletions();
        Assert.Same(asset, _database.Get(hero));
        Assert.Single(_heroes.Calls);
        Assert.Empty(_heroes.Released);

        // Its next last release unloads it.
        _database.Release(hero);
        _database.ProcessCompletions();
        Assert.Equal(["1 Unloaded"], Released());
    }

    [Fact]
    public void LoadNow_AfterIt_LoadsAgain()
    {
        Mount(Heroes(1));
        AssetHandle<Hero> before = Load(1);
        Hero first = _database.Get(before);
        _database.Release(before);
        _database.ProcessCompletions();

        AssetHandle<Hero> after = Load(1);

        Assert.NotEqual(before, after);
        Assert.NotSame(first, _database.Get(after));
        Assert.Equal(1, _database.GetReferenceCount(after));
        AssertStale(before);

        // The content was read from the pack again.
        Assert.Equal(["01", "01"], _heroes.Calls.Select(call => call.Data));
    }

    [Fact]
    public void Unloads_InOrder()
    {
        Mount(Heroes(5));
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 5).Select(Load)];
        foreach (int number in (int[])[3, 1, 4, 2])
        {
            _database.Release(heroes[number - 1]);
        }

        // The second of the four is needed again, and then released for the second time.
        _ = Load(1);
        _database.Release(heroes[0]);

        _database.ProcessCompletions();

        Assert.Equal(["3 Unloaded", "4 Unloaded", "2 Unloaded", "1 Unloaded"], Released());
        Assert.Equal("5", _database.Get(heroes[4]).Name);
    }

    [Fact]
    public void ReusedSlot_KeepsHandlesAndLoadOrder()
    {
        Mount(Heroes(5));
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 3).Select(Load)];
        _database.Release(heroes[1]);
        _database.ProcessCompletions();

        // The fourth asset takes the slot of the second, between two assets that were loaded before it.
        AssetHandle<Hero> fourth = Load(4);
        AssetHandle<Hero> fifth = Load(5);

        Assert.Equal(heroes[1].Value.Index, fourth.Value.Index);
        AssertStale(heroes[1]);
        AssetHandle<Hero>[] loaded = [heroes[0], heroes[2], fourth, fifth];
        Assert.Equal(["1", "3", "4", "5"], loaded.Select(handle => _database.Get(handle).Name));
        Assert.Equal([Id(1), Id(3), Id(4), Id(5)], loaded.Select(_database.GetId));
        _database.Dispose();
        string[] expected = ["2 Unloaded", "5 DatabaseDisposed", "4 DatabaseDisposed", "3 DatabaseDisposed", "1 DatabaseDisposed"];
        Assert.Equal(expected, Released());
    }

    [Theory]
    [InlineData("AddReference", "null")]
    [InlineData("AddReference", "stale")]
    [InlineData("AddReference", "foreign")]
    [InlineData("AddReference", "at 0")]
    [InlineData("AddReference", "at the most")]
    [InlineData("LoadNow", "at the most")]
    [InlineData("Release", "null")]
    [InlineData("Release", "stale")]
    [InlineData("Release", "foreign")]
    [InlineData("Release", "at 0")]
    [InlineData("GetReferenceCount", "null")]
    [InlineData("GetReferenceCount", "stale")]
    [InlineData("GetReferenceCount", "foreign")]
    public void Misuse_ThrowsAndChangesNothing(string member, string misuse)
    {
        // The third hero is loaded in the slot of the second, whose handle is stale.
        Mount(Heroes(3));
        AssetHandle<Hero> hero = Load(1);
        AssetHandle<Hero> stale = Load(2);
        _database.Release(stale);
        _database.ProcessCompletions();
        AssetHandle<Hero> other = Load(3);
        int count = misuse switch { "at 0" => 0, "at the most" => int.MaxValue, _ => 1 };
        if (count == 0)
        {
            _database.Release(hero);
        }

        Record(1).References = count;

        // As another database's first asset: here, the first handle is a hero's.
        AssetHandle<BytesAsset> foreign = new(hero.Value);
        Exception? thrown = Xunit.Record.Exception(() =>
        {
            switch (misuse)
            {
                case "null":
                    Call(default(AssetHandle<Hero>));
                    break;
                case "stale":
                    Call(stale);
                    break;
                case "foreign":
                    Call(foreign);
                    break;
                default:
                    Call(hero);
                    break;
            }
        });

        switch (misuse)
        {
            case "null":
                Assert.StartsWith("The handle is default(AssetHandle<Hero>), which names no asset.", Assert.IsType<ArgumentException>(thrown).Message, StringComparison.Ordinal);
                break;
            case "stale":
                Assert.Equal(stale.Value, Assert.IsType<StaleHandleException>(thrown).Handle);
                break;
            case "foreign":
                Assert.StartsWith($"{foreign} is a handle from another asset database", Assert.IsType<ArgumentException>(thrown).Message, StringComparison.Ordinal);
                break;
            default:
                string expected = (member, count) switch
                {
                    ("AddReference", 0) => $"Asset {Id(1)} has no references left, so none can be added: its handle was kept past the last Release.",
                    ("Release", 0) => $"Asset {Id(1)} has no references left, so none can be released: Release was called more often than its references were taken.",
                    _ => $"Asset {Id(1)} has 2147483647 references, the most an asset can have, so none can be added.",
                };
                Assert.Equal(expected, Assert.IsType<InvalidOperationException>(thrown).Message);
                break;
        }

        // Nothing changed: the counts, and what the next safe point unloads.
        Assert.Equal((count, 1), (_database.GetReferenceCount(hero), _database.GetReferenceCount(other)));
        _database.ProcessCompletions();
        Assert.Equal(count == 0 ? ["2 Unloaded", "1 Unloaded"] : ["2 Unloaded"], Released());

        void Call<T>(AssetHandle<T> handle)
            where T : class
        {
            switch (member)
            {
                case "AddReference":
                    _database.AddReference(handle);
                    break;
                case "LoadNow":
                    _ = _database.LoadNow<T>(Id(1));
                    break;
                case "Release":
                    _database.Release(handle);
                    break;
                default:
                    _ = _database.GetReferenceCount(handle);
                    break;
            }
        }
    }

    // The arguments are wrong as well: the loader's mistake is reported before them.
    [Theory]
    [InlineData("LoadNow")]
    [InlineData("AddReference")]
    [InlineData("Release")]
    [InlineData("ProcessCompletions")]
    [InlineData("RegisterLoader")]
    [InlineData("MountPack")]
    [InlineData("UnmountPack")]
    [InlineData("Dispose")]
    public void ReleaseUsingTheDatabase_ReadsOnly(string member)
    {
        AssetPack pack = Mount(Heroes(2));
        AssetHandle<Hero> hero = Load(1);
        AssetHandle<Hero> other = Load(2);
        Hero asset = _database.Get(hero);
        _database.Release(hero);
        Exception? thrown = null;
        Exception? read = null;
        _heroes.OnCall = () =>
        {
            thrown = Xunit.Record.Exception(Change);

            // The handle of the asset that is being released works until its loader is done.
            read = Xunit.Record.Exception(() =>
            {
                Assert.True(_database.Contains(Id(1)));
                Assert.True(_database.TryGetKind(Id(1), out _));
                Assert.True(_database.TryGet(hero, out Hero? given));
                Assert.Same(asset, given);
                Assert.Same(asset, _database.Get(hero));
                Assert.Equal(Id(1), _database.GetId(hero));
                Assert.Equal((0, 1), (_database.GetReferenceCount(hero), _database.GetReferenceCount(other)));
            });
        };

        _database.ProcessCompletions();

        Assert.Equal(
            $"AssetDatabase.{member} was called by a loader, but a loader can't change the asset database that is calling it.",
            Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Null(read);
        AssertStale(hero);
        Assert.Equal(1, _database.GetReferenceCount(other));
        Assert.Empty(_sink.Entries);

        // Once the unload is over, the database can be changed again.
        _heroes.OnCall = null;
        Assert.Equal(other, Load(2));

        void Change()
        {
            switch (member)
            {
                case "LoadNow":
                    _database.LoadNow<Hero>(default).ToResult().ThrowIfFailed();
                    break;
                case "AddReference":
                    _database.AddReference(default(AssetHandle<Hero>));
                    break;
                case "Release":
                    _database.Release(default(AssetHandle<Hero>));
                    break;
                case "ProcessCompletions":
                    _database.ProcessCompletions();
                    break;
                case "RegisterLoader":
                    _database.RegisterLoader<Hero>(null!);
                    break;
                case "MountPack":
                    _database.MountPack(pack).ThrowIfFailed();
                    break;
                case "UnmountPack":
                    _database.UnmountPack(null!);
                    break;
                default:
                    _database.Dispose();
                    break;
            }
        }
    }

    // Every member that takes a handle refuses this one.
    private void AssertStale(AssetHandle<Hero> handle)
    {
        Action[] calls =
        [
            () => _database.TryGet(handle, out _),
            () => _database.Get(handle),
            () => _database.GetId(handle),
            () => _database.AddReference(handle),
            () => _database.Release(handle),
            () => _database.GetReferenceCount(handle),
        ];
        Assert.All(calls, call => Assert.Equal(handle.Value, Assert.Throws<StaleHandleException>(call).Handle));
    }

    private AssetHandle<Hero> Load(int number) => _database.LoadNow<Hero>(Id(number)).Value;

    private AssetRecord Record(int number)
    {
        Assert.True(_database.TryGetRecord(Id(number), out AssetRecord? record));
        return record;
    }

    // What the loader released so far, in order: "1 Unloaded".
    private IEnumerable<string> Released() => _heroes.Released.Select(released => $"{released.Asset.Name} {released.Reason}");

    private AssetDatabase Create(TestLoader loader)
    {
        AssetDatabase database = AssetDatabase.Create(new() { Logger = _logger }).Value;
        database.RegisterLoader(loader);
        return database;
    }

    private AssetPack Mount(params PackEntry[] entries)
    {
        AssetPack pack = Open(entries);
        _database.MountPack(pack).ThrowIfFailed();
        return pack;
    }

    // Opens a pack of the entries over game.bepack, which the test disposes.
    private AssetPack Open(PackEntry[] entries)
    {
        AssetPack pack = AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack").Value;
        _opened.Add(pack);
        return pack;
    }

    // Heroes 1 to count, each with its number as its name and its content.
    private static PackEntry[] Heroes(int count) =>
        [.. Enumerable.Range(1, count).Select(number => new PackEntry(Id(number).ToString(), "hero", [(byte)number]) { Path = $"{number}" })];

    // The ids sort by number, so a pack's entries are in the order of theirs.
    private static AssetId Id(int number) => AssetId.Parse($"0f8fad5b-d9cb-469f-a165-70867728{number:0000}");
}
