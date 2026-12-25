using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using CsCheck;
using Xunit;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Counting the references to loaded assets, and unloading them at the safe point (docs/design/assets.md sections 2 and 3).
/// </summary>
public sealed class ReferenceCountTests : IDisposable
{
    // Rounds of the allocation windows: enough that one stray allocation per call can't hide.
    private const int AllocationRounds = 1_000;

    private const int ModelAssets = 10;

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
    public void LoadAsAnotherType_StaysPending()
    {
        Mount(Heroes(1));
        AssetHandle<Hero> hero = Load(1);
        _database.Release(hero);

        Assert.Equal(ErrorKind.InvalidData, _database.LoadNow<BytesAsset>(Id(1)).Error.Kind);

        Assert.Equal(0, _database.GetReferenceCount(hero));
        _database.ProcessCompletions();
        Assert.Equal(["1 Unloaded"], Released());
        AssertStale(hero);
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
    [InlineData("Load")]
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
                Assert.Equal(AssetState.Loaded, _database.GetState(hero));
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
                case "Load":
                    _database.Load<Hero>(default(AssetId)).ToResult().ThrowIfFailed();
                    break;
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

    [Fact]
    public void ReadsInsideRelease_SeeWhatIsLoadedThen()
    {
        Mount(Heroes(3));
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 3).Select(Load)];
        Array.ForEach(heroes, _database.Release);
        List<string> seen = [];
        _heroes.OnCall = () => seen.Add(string.Join(' ', heroes.Select(Read)));

        _database.ProcessCompletions();

        // What was unloaded just before is stale. The asset itself and the ones that still wait can be read.
        Assert.Equal(["1 2 3", "stale 2 3", "stale stale 3"], seen);

        string Read(AssetHandle<Hero> handle)
        {
            try
            {
                return _database.Get(handle).Name;
            }
            catch (StaleHandleException)
            {
                return "stale";
            }
        }
    }

    [Fact]
    public void ThrowingRelease_OthersStillUnload()
    {
        TestLoader broken = new("boss") { OnRelease = (_, _) => throw new TimeoutException("not ready") };
        _database.RegisterLoader(broken);
        PackEntry[] entries = Heroes(3);
        entries[1] = entries[1] with { Kind = "boss" };
        Mount(entries);
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 3).Select(Load)];
        Array.ForEach(heroes, _database.Release);

        _database.ProcessCompletions();

        Assert.All(heroes, AssertStale);
        Assert.Equal(["1 Unloaded", "3 Unloaded"], Released());
        Assert.Equal("2", Assert.Single(broken.Released).Asset.Name);
        string line = Assert.Single(_sink.Entries);
        Assert.StartsWith($"Error Assets: Asset {Id(2)}: its loader {typeof(TestLoader)} threw while releasing it", line, StringComparison.Ordinal);
        Assert.Contains("System.TimeoutException: not ready", line, StringComparison.Ordinal);
        Assert.Contains("   at ", line, StringComparison.Ordinal);

        // The asset is gone: it isn't released again, and it can be loaded again.
        _database.ProcessCompletions();
        Assert.Single(broken.Released);
        Assert.Equal(1, _database.GetReferenceCount(Load(2)));
    }

    [Theory]
    [InlineData(false, TextlessException.Throws)]
    [InlineData(true, TextlessException.Throws)]
    [InlineData(false, null)]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "a text")]
    public void ReleaseExceptionWithoutText_OthersStillUnload(bool dispose, string? text)
    {
        TestLoader loader = Streaming(hero =>
        {
            if (hero.Name == "2")
            {
                throw new TextlessException(message: "", text);
            }
        });
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 3).Select(Load)];
        Array.ForEach(heroes, _database.Release);

        if (dispose)
        {
            _database.Dispose();
        }
        else
        {
            _database.ProcessCompletions();
            Assert.All(heroes, AssertStale);
            Assert.Equal(1, _database.GetReferenceCount(Load(1)));
        }

        Assert.Equal(dispose ? ["3", "2", "1"] : ["1", "2", "3"], loader.Released.Select(released => released.Asset.Name));
        Assert.All(loader.Sources.Take(3), source => Assert.Equal(ErrorKind.Unavailable, source.OpenRead().Error.Kind));
        string inLog = text == "a text" ? text : typeof(TextlessException).ToString();
        Assert.Equal(
            [$"Error Assets: Asset {Id(2)}: its loader {typeof(TestLoader)} threw while releasing it; the other assets are still released: {inLog}"],
            _sink.Entries);
    }

    [Fact]
    public void LogFailsWhileUnloading_TheAssetIsGone()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [new FullSink()] });
        using AssetDatabase database = InlineDatabase.Create(new() { Logger = logger });
        bool thrown = false;
        TestLoader loader = Streaming(
            hero =>
            {
                if (hero.Name == "2" && !thrown)
                {
                    thrown = true;
                    throw new TimeoutException("not ready");
                }
            },
            database);
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 3).Select(LoadHere)];
        Array.ForEach(heroes, database.Release);

        Assert.Throws<InsufficientMemoryException>(database.ProcessCompletions);

        // The second asset is unloaded, and the third one still waits.
        Assert.Throws<StaleHandleException>(() => database.Get(heroes[1]));
        Assert.Equal(ErrorKind.Unavailable, loader.Sources[1].OpenRead().Error.Kind);
        Assert.Equal(("3", 0), (database.Get(heroes[2]).Name, database.GetReferenceCount(heroes[2])));

        // A new load makes a new object, and the next call unloads the third asset.
        AssetHandle<Hero> again = LoadHere(2);
        Assert.Same(loader.Loaded[3], database.Get(again));
        database.ProcessCompletions();
        Assert.Throws<StaleHandleException>(() => database.Get(heroes[2]));
        Assert.Equal(1, database.GetReferenceCount(again));
        database.Dispose();

        // Each of the four objects is released once.
        Assert.Equal(
            ["1 Unloaded", "2 Unloaded", "3 Unloaded", "2 DatabaseDisposed"],
            loader.Released.Select(released => $"{released.Asset.Name} {released.Reason}"));
        Assert.Same(loader.Loaded[1], loader.Released[1].Asset);
        Assert.Same(loader.Loaded[3], loader.Released[3].Asset);

        AssetHandle<Hero> LoadHere(int number) => database.LoadNow<Hero>(Id(number)).Value;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamAsset_SourceCloses(bool releaseThrows)
    {
        AssetContentSource? source = null;
        bool openedInRelease = false;
        TestLoader loader = Streaming(_ =>
        {
            openedInRelease = source!.OpenRead().IsSuccess;
            if (releaseThrows)
            {
                throw new TimeoutException("not ready");
            }
        });
        AssetHandle<Hero> hero = Load(2);
        source = Assert.Single(loader.Sources);
        using Stream before = source.OpenRead().Value;

        // Without references, the source works until the unload, and until the object is released.
        _database.Release(hero);
        using (Stream waiting = source.OpenRead().Value)
        {
            Assert.Equal(2, waiting.ReadByte());
        }

        _database.ProcessCompletions();

        Assert.True(openedInRelease);
        Assert.Equal(ErrorKind.Unavailable, source.OpenRead().Error.Kind);
        Assert.Equal(2, before.ReadByte());
        Assert.Equal(-1, before.ReadByte());
    }

    [Fact]
    public void Unmount_WaitsForTheUnload()
    {
        AssetPack pack = Mount(Heroes(3));
        AssetPack other = Mount(Heroes(1, first: 4));
        AssetHandle<Hero> kept = Load(4);
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 3).Select(Load)];

        // While one of its assets has references, the message names that one.
        _database.Release(heroes[0]);
        _database.Release(heroes[2]);
        AssertRefused(pack, $"{Id(2)} is loaded.");

        _database.Release(heroes[1]);
        AssertRefused(pack, $"{Id(1)} has no references left but isn't unloaded: call ProcessCompletions first.");
        Assert.Equal("1", _database.Get(heroes[0]).Name);

        _database.ProcessCompletions();
        _database.UnmountPack(pack);

        Assert.Equal([false, false, false, true], Enumerable.Range(1, 4).Select(number => _database.Contains(Id(number))));
        Assert.Equal("4", _database.Get(kept).Name);
        AssertRefused(other, $"{Id(4)} is loaded.");

        void AssertRefused(AssetPack refused, string reason) => Assert.Equal(
            $"Pack game.bepack can't be unmounted, because its asset {reason}",
            Assert.Throws<InvalidOperationException>(() => _database.UnmountPack(refused)).Message);
    }

    // Ten assets, and a model of them written from the design note: the counts, the handles, the objects, the order of the
    // unloads, and what the loader saw. Every step is compared, and so is the disposal at the end.
    [Fact]
    public void RandomSequences_MatchModel()
    {
        AssetPack pack = Open(Heroes(ModelAssets));
        int revived = 0;
        int reloaded = 0;
        int refused = 0;

        // Of ten calls: three loads, two additions, four releases and one safe point, each of a random asset.
        Gen.Select(Gen.Int[0, 9], Gen.Int[1, ModelAssets]).Array[1, 150].Sample(
            steps =>
            {
                TestLoader loader = new("hero");
                using AssetDatabase database = Create(loader);
                database.MountPack(pack).ThrowIfFailed();
                Model model = new(database, loader);
                foreach ((int call, int number) in steps)
                {
                    model.Step(call, number);
                    model.Compare();
                }

                model.DisposeAndCompare();
                revived += model.Revived;
                reloaded += model.Reloaded;
                refused += model.Refused;
            },
            iter: 200,
            threads: 1);

        // The sequences reach what the rows above are about: each happened over 200 times in every run that was counted.
        Assert.True(revived > 20 && reloaded > 20 && refused > 20, $"{revived} revived, {reloaded} loaded again, {refused} refused");
    }

    [Fact]
    public void SteadyCalls_DoNotAllocate()
    {
        const int Pending = 256;
        Mount(Heroes(Pending + 2));
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, Pending + 2).Select(Load)];
        AssetHandle<Hero> kept = heroes[Pending + 1];
        using AssetDatabase withWorkers = AssetDatabase.Create(new() { Logger = _logger }).Value;

        // Warms up every call of the windows: the last release and the unload of one asset, too.
        _ = Exercise(kept, 1);
        _ = ReadStatistics(_database, 1) + ReadStatistics(withWorkers, 1);
        ReleaseAll(heroes.AsSpan(Pending, 1));
        ProcessIdle(1);

        // A collection between warm-up and the windows rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long start = GC.GetAllocatedBytesForCurrentThread();
        long checksum = Exercise(kept, AllocationRounds);
        long counted = GC.GetAllocatedBytesForCurrentThread();
        ProcessIdle(AllocationRounds);
        long idle = GC.GetAllocatedBytesForCurrentThread();
        ReleaseAll(heroes.AsSpan(0, Pending));
        long released = GC.GetAllocatedBytesForCurrentThread();
        long live = ReadStatistics(_database, AllocationRounds) + ReadStatistics(withWorkers, AllocationRounds);
        long read = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal((0, 0, 0, 0), (counted - start, idle - counted, released - idle, read - released));

        // The released ones have their handles until the unloads. The other database has nothing.
        Assert.Equal(AllocationRounds * (Pending + 1L), live);

        // Per round, 2 references with the added one, 1 without it, and the state. And all of the last releases were noticed.
        Assert.Equal(AllocationRounds * (3L + (int)AssetState.Loaded), checksum);
        Assert.Single(_heroes.Released);
        _database.ProcessCompletions();
        Assert.Equal(Pending + 1, _heroes.Released.Count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private long Exercise(AssetHandle<Hero> handle, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            _database.AddReference(handle);
            checksum += _database.GetReferenceCount(handle);
            _database.Release(handle);
            checksum += _database.GetReferenceCount(handle);
            checksum += (int)_database.GetState(handle);
        }

        return checksum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long ReadStatistics(AssetDatabase database, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            AssetStatistics statistics = database.Statistics;
            checksum += statistics.Live + statistics.InFlightBytes;
        }

        return checksum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ProcessIdle(int rounds)
    {
        for (int i = 0; i < rounds; i++)
        {
            _database.ProcessCompletions();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReleaseAll(ReadOnlySpan<AssetHandle<Hero>> handles)
    {
        foreach (AssetHandle<Hero> handle in handles)
        {
            _database.Release(handle);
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
            () => _database.GetState(handle),
            () => _database.GetError(handle),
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
        AssetDatabase database = InlineDatabase.Create(new() { Logger = _logger });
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

    // Mounts heroes 1 to 3, whose loader, which this returns, takes its content as a stream.
    private TestLoader Streaming(Action<Hero> onRelease, AssetDatabase? database = null)
    {
        TestLoader loader = new("strm")
        {
            TraitsToGive = new() { Content = AssetContentMode.Stream },
            OnRelease = (hero, _) => onRelease(hero),
        };
        database ??= _database;
        database.RegisterLoader(loader);
        database.MountPack(Open([.. Heroes(3).Select(entry => entry with { Kind = "strm" })])).ThrowIfFailed();
        return loader;
    }

    // Heroes from a number on, each with its number as its name and its content.
    private static PackEntry[] Heroes(int count, int first = 1) =>
        [.. Enumerable.Range(first, count).Select(number => new PackEntry(Id(number).ToString(), "hero", [(byte)number]) { Path = $"{number}" })];

    // The ids sort by number, so a pack's entries are in the order of theirs.
    private static AssetId Id(int number) => AssetId.Parse($"0f8fad5b-d9cb-469f-a165-70867728{number:0000}");

    // Mirrors the calls of one database, with plain lists.
    private sealed class Model(AssetDatabase database, TestLoader loader)
    {
        private readonly Dictionary<int, Entry> _alive = [];
        private readonly Dictionary<int, AssetHandle<Hero>> _stale = [];
        private readonly HashSet<AssetHandle<Hero>> _handles = [];
        private readonly List<int> _pending = [];
        private readonly List<int> _loaded = [];
        private readonly List<string> _released = [];

        public int Revived { get; private set; }

        public int Reloaded { get; private set; }

        public int Refused { get; private set; }

        public void Step(int call, int number)
        {
            _ = _alive.TryGetValue(number, out Entry? entry);
            if (call < 3)
            {
                LoadNow(number, entry);
            }
            else if (call == 9)
            {
                database.ProcessCompletions();
                _pending.ForEach(Unload);
                _pending.Clear();
            }
            else if (entry is null)
            {
                Refuse<StaleHandleException>(call, number);
            }
            else if (entry.Count == 0)
            {
                Refuse<InvalidOperationException>(call, number);
            }
            else if (call < 5)
            {
                database.AddReference(entry.Handle);
                entry.Count++;
            }
            else
            {
                database.Release(entry.Handle);
                if (--entry.Count == 0)
                {
                    _pending.Add(number);
                }
            }
        }

        public void Compare()
        {
            for (int number = 1; number <= ModelAssets; number++)
            {
                Assert.Equal(_alive.TryGetValue(number, out Entry? entry), database.TryGetRecord(Id(number), out _));
                if (entry is not null)
                {
                    Assert.Equal(entry.Count, database.GetReferenceCount(entry.Handle));
                    Assert.Same(entry.Asset, database.Get(entry.Handle));
                    Assert.Equal(Id(number), database.GetId(entry.Handle));
                }
            }

            Assert.Equal(_loaded.Select(number => $"{number}"), loader.Loaded.Select(hero => hero.Name));
            Assert.Equal(_released, loader.Released.Select(released => $"{released.Asset.Name} {released.Reason}"));
        }

        public void DisposeAndCompare()
        {
            database.Dispose();

            // The last loaded first, whether an asset has references or not.
            _released.AddRange(_alive.OrderByDescending(pair => pair.Value.Order).Select(pair => $"{pair.Key} DatabaseDisposed"));
            Assert.Equal(_released, loader.Released.Select(released => $"{released.Asset.Name} {released.Reason}"));
        }

        private void LoadNow(int number, Entry? entry)
        {
            AssetHandle<Hero> handle = database.LoadNow<Hero>(Id(number)).Value;
            if (entry is not null)
            {
                Assert.Equal(entry.Handle, handle);
                Revived += _pending.Remove(number) ? 1 : 0;
                entry.Count++;
                return;
            }

            // No handle is given out twice.
            Assert.True(_handles.Add(handle));
            _loaded.Add(number);
            _alive.Add(number, new Entry(handle, loader.Loaded[^1], _loaded.Count) { Count = 1 });
            Reloaded += _stale.ContainsKey(number) ? 1 : 0;
        }

        private void Unload(int number)
        {
            _released.Add($"{number} Unloaded");
            _stale[number] = _alive[number].Handle;
            _alive.Remove(number);
        }

        // An asset that was never loaded has no handle to try.
        private void Refuse<TException>(int call, int number)
            where TException : Exception
        {
            AssetHandle<Hero> handle = _alive.TryGetValue(number, out Entry? entry) ? entry.Handle : _stale.GetValueOrDefault(number);
            if (!handle.IsNull)
            {
                Assert.IsType<TException>(
                    Xunit.Record.Exception(() => (call < 5 ? (Action<AssetHandle<Hero>>)database.AddReference : database.Release)(handle)));
                Refused++;
            }
        }

        private sealed record Entry(AssetHandle<Hero> Handle, Hero Asset, int Order)
        {
            public int Count { get; set; }
        }
    }
}
