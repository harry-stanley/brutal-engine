using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Queueing assets, loading them in ProcessCompletions, and their states (docs/design/assets.md sections 2 and 3). Graphs are
/// written as in <see cref="DependencyWalkTests"/>.
/// </summary>
public sealed class LoadQueueTests : IDisposable
{
    // Rounds of the allocation window: enough that one stray allocation per call can't hide.
    private const int AllocationRounds = 1_000;

    private static readonly EngineError _broken = new(ErrorKind.Io, "no disk", 7);

    private readonly RecordingSink _sink = new();
    private readonly Logger _logger;
    private readonly List<AssetPack> _packs = [];
    private readonly TestLoader _heroes = new("hero");
    private readonly HashSet<int> _failing = [];
    private readonly LoadGate _gate = new();
    private readonly AssetDatabase _database;
    private AssetDatabase? _threaded;

    public LoadQueueTests()
    {
        _logger = new(new LoggerOptions { Sinks = [_sink] });
        _heroes.OnLoad = (in AssetLoadContext context) => _failing.Contains(Number(context.Id)) ? _broken : null;
        _database = InlineDatabase.Create(new() { Logger = _logger, MaxAssetBytes = 4 });
        _database.RegisterLoader(_heroes);
    }

    // The gate first: a loader that is still held would keep the Dispose of its database waiting.
    public void Dispose()
    {
        _gate.Open();
        _threaded?.Dispose();
        _database.Dispose();
        _packs.ForEach(pack => pack.Dispose());
        _logger.Dispose();
        _gate.Dispose();
    }

    [Fact]
    public void Load_CompletesInProcessCompletions()
    {
        AssetPack pack = Mount(Entry(1, "hero") with { Content = [1] });

        AssetHandle<Hero> hero = Load(1);

        Assert.Equal(AssetState.Loading, _database.GetState(hero));
        Assert.False(_database.TryGet(hero, out Hero? early));
        Assert.Null(early);
        Assert.Equal(Id(1), _database.GetId(hero));
        Assert.Equal(1, _database.GetReferenceCount(hero));
        Assert.Equal(hero, Load(1));
        Assert.Equal(2, _database.GetReferenceCount(hero));
        Assert.Empty(_heroes.Calls);
        Assert.Equal(0, pack.ReadLockHolds);

        _database.ProcessCompletions();

        Assert.Equal(AssetState.Loaded, _database.GetState(hero));
        Assert.Equal("01", Assert.Single(_heroes.Calls).Data);
        Assert.Same(_heroes.Loaded[0], _database.Get(hero));
        Assert.True(_database.TryGet(hero, out Hero? asset));
        Assert.Same(_heroes.Loaded[0], asset);

        // It is loaded, so neither load runs it again.
        Assert.Equal(hero, Load(1));
        Assert.Equal(hero, _database.LoadNow<Hero>(Id(1)).Value);
        Assert.Equal(4, _database.GetReferenceCount(hero));
        _database.ProcessCompletions();
        Assert.Single(_heroes.Calls);
    }

    [Theory]
    [InlineData("unknown", ErrorKind.NotFound)]
    [InlineData("no loader", ErrorKind.Unsupported)]
    [InlineData("another type", ErrorKind.InvalidData)]
    public void Load_RefusedAtOnce(string refusal, ErrorKind kind)
    {
        Mount("1: 2!:");

        EngineError error = Request(now: false);

        Assert.Equal(kind, error.Kind);
        Assert.Equal(Request(now: true), error);
        Assert.All(Enumerable.Range(1, 9), number => Assert.False(_database.TryGetRecord(Id(number), out _)));
        _database.ProcessCompletions();
        Assert.Empty(_heroes.Calls);

        EngineError Request(bool now) => refusal switch
        {
            "unknown" => now ? _database.LoadNow<Hero>(Id(9)).Error : _database.Load<Hero>(Id(9)).Error,
            "no loader" => now ? _database.LoadNow<Hero>(Id(2)).Error : _database.Load<Hero>(Id(2)).Error,
            _ => now ? _database.LoadNow<BytesAsset>(Id(1)).Error : _database.Load<BytesAsset>(Id(1)).Error,
        };
    }

    [Fact]
    public void Requests_RunByPriorityThenOrder()
    {
        Mount("1: 2: 3: 4: 5: 6:");

        // The last one asks for an asset that is queued already, which keeps its place.
        LoadAll("5L 2N 6H 1L 4H 3N 6L");
        _database.ProcessCompletions();

        Assert.Equal([6, 4, 2, 3, 5, 1], Calls());
    }

    // The last loads ask for assets that are queued already.
    [Theory]
    [InlineData("the last one", "1N 2N 3N 3H", "3 1 2")]
    [InlineData("among the others of the priority", "5L 2N 6H 1L 4H 3N 1H", "6 1 4 2 3 5")]
    [InlineData("two, in the other order", "1L 2N 3N 2H 1H", "1 2 3")]
    [InlineData("in two steps", "1L 2N 3H 1N 1H", "1 3 2")]
    [InlineData("to the same priority", "1N 2N 3N 3N", "1 2 3")]
    [InlineData("to a lower one", "1N 2N 1L", "1 2")]
    [InlineData("and then to a lower one", "1N 2N 3N 3H 3L", "3 1 2")]
    [InlineData("one released before", "1N 2N 3N 3- 3H", "3 1 2")]
    [InlineData("one released after", "1N 2N 3N 3H 3-", "3 1 2")]
    public void HigherLoad_RaisesTheRequest(string raise, string requests, string expected)
    {
        _ = raise;
        Mount("1: 2: 3: 4: 5: 6:");

        LoadAll(requests);
        _database.ProcessCompletions();

        Assert.Equal(expected, string.Join(' ', Calls()));
    }

    [Fact]
    public void LoadThatThrows_RaisesNothing()
    {
        Mount("1: 2:");
        LoadAll("1N 2N");
        Assert.True(_database.TryGetRecord(Id(2), out Internal.AssetRecord? full));
        full.References = int.MaxValue;

        Assert.Throws<InvalidOperationException>(() => _database.Load<Hero>(Id(2), AssetPriority.High));

        full.References = 1;
        _database.ProcessCompletions();
        Assert.Equal([1, 2], Calls());
    }

    // The worker has asset 9 all the while, so what is handed over waits for it. Each step ends with a ProcessCompletions. The
    // calls are those of what was handed over: what depends on one of these can only run after the next ProcessCompletions.
    [Theory]
    [InlineData("handed over", "1: 2:", "1N 2N | 2H", "2 1")]
    [InlineData("handed over, in two steps", "1: 2: 3:", "1H 2N 3L | 3N | 3H", "1 3 2")]
    [InlineData("two, whose lookup was the other way round", "1: 2: 3:", "1L 2N 3N | 2H 1H", "1 2 3")]
    [InlineData("a dependency", "1:2 2: 3:", "1L 3N | 1H", "2 3")]
    [InlineData("two levels down", "1:2 2:3 3: 4:", "1L 4N | 1H", "3 4")]
    [InlineData("a shared dependency", "1:2,3 2:4 3:4 4: 5:", "1L 5N | 1H", "4 5")]
    [InlineData("beside one that has started", "1:2,9 2: 3:", "1L 3N | 1H", "2 3")]
    [InlineData("for a later request", "1:3 2:3 3: 4:", "1L 4N | 2H", "3 4")]
    [InlineData("for a later request, through another asset", "1:3 2:1 3: 4:", "1L 4N | 2H", "3 4")]
    [InlineData("for a later request, two levels down", "1:3 2:1 3:5 4: 5:", "1L 4N | 2H", "5 4")]
    [InlineData("for a later request that brings another asset", "1:3 2:5 3: 4: 5:3", "1L 4N | 2H", "3 4")]
    [InlineData("for a later request, as its second dependency", "1:5 2:3,5 3: 4: 5:", "1L 4N | 2H", "5 3 4")]
    [InlineData("the number of an earlier request", "1:3 2:3 3: 4:", "1L 4N 2N", "3 4")]
    [InlineData("the number of its own request", "1: 2: 3:1", "1L 2H 3H", "1 2")]
    [InlineData("the priority of its own request", "1: 2: 3:1", "3L 2N 1H", "1 2")]
    [InlineData("not to a lower one", "1:2 2: 3:", "1N 3N | 1L", "2 3")]
    [InlineData("not lowered by a release", "1:2 2: 3:", "2L 1L 3N | 1H | 1- 1-", "2 3")]
    [InlineData("released before it counts", "1:2 2: 3:", "2L 1L 3N | 1H 1- 1-", "3 2")]
    public void Raise_ReachesDependencies(string raise, string assets, string steps, string expected)
    {
        _ = raise;
        AssetDatabase database = HoldAWorker(9, ReadPack(assets + " 9:"));

        foreach (string requests in steps.Split(" | "))
        {
            LoadAll(requests, database);
            database.ProcessCompletions();
        }

        int count = expected.Split(' ').Length;
        _gate.Open();
        LoadGate.WaitUntil(() => database.Workers!.ArrivedCount == count + 1);
        Assert.Equal(expected, string.Join(' ', Calls().Skip(1)));
    }

    // Assets 1 to n in rows, of which each asset depends on all of the next row: a chain, and one with two ways at each step,
    // which a walk that visits an asset once for each way to it never comes to the end of.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Raise_DeepChain(int width)
    {
        const int Count = 100_000;
        AssetDatabase database = HoldAWorker(Count + 2,
        [
            .. Enumerable.Range(1, Count).Select(number => Entry(
                number, "hero", [.. Enumerable.Range((((number - 1) / width) + 1) * width + 1, width).Where(next => next <= Count)])),
            Entry(Count + 1, "hero"),
            Entry(Count + 2, "hero"),
        ]);
        _ = database.Load<Hero>(Id(1), AssetPriority.Low).Value;
        _ = database.Load<Hero>(Id(Count + 1)).Value;
        database.ProcessCompletions();

        _ = database.Load<Hero>(Id(1), AssetPriority.High).Value;
        database.ProcessCompletions();

        _gate.Open();
        LoadGate.WaitUntil(() => database.Workers!.ArrivedCount == width + 2);
        Assert.Equal([Count + 2, .. Enumerable.Range(Count - width + 1, width), Count + 1], Calls());
    }

    // Assets 3 and 5 can run at once, and their content is refused then. Asset 3 is looked up for 6, and then for 1 too, whose
    // request comes before that of 4. So it is handed over before 5, and 6 fails before 4.
    [Fact]
    public void RaisedInTheSameCall_IsHandedOverSooner()
    {
        AssetDatabase database = HoldAWorker(9,
        [
            .. ReadPack("1:3 3: 4:5 5: 6:3 9:").Select(entry => entry with { Content = new byte[Number(AssetId.Parse(entry.Id)) is 3 or 5 ? 5 : 1] }),
        ]);
        AssetHandle<Hero>[] heroes = LoadAll("1L 4N 6N", database);
        List<string> seen = [];
        database.BeforeFailure = () => seen.Add(string.Join(' ', heroes.Select(database.GetState)));

        database.ProcessCompletions();

        // Before the failures of 1 and 6, in the order of their lookups, and of 4.
        Assert.Equal(["Loading Loading Loading", "Loading Loading Failed", "Failed Loading Failed"], seen);
    }

    [Theory]
    [InlineData("a graph", "1:2,3 2:4 3:4 4:", "1N", "4 2 3 1")]
    [InlineData("queued earlier at Low", "1:2 2: 3:", "2L 3N 1H", "2 1 3")]
    [InlineData("queued later at High", "1:2 2: 3:", "1N 3N 2H", "2 1 3")]
    [InlineData("shared by two", "1:3 2:3 3:", "2N 1N", "3 2 1")]
    [InlineData("across packs", "1:2 3: | 2:", "3N 1N", "3 2 1")]
    public void Dependencies_RunFirst(string graph, string assets, string requests, string expected)
    {
        _ = graph;
        Mount(assets);

        AssetHandle<Hero>[] heroes = LoadAll(requests);
        _database.ProcessCompletions();

        Assert.Equal(expected, string.Join(' ', Calls()));
        Assert.All(heroes, hero => Assert.Equal(AssetState.Loaded, _database.GetState(hero)));
        Assert.Empty(_heroes.Released);
    }

    [Theory]
    [InlineData("corrupt", "1:", ErrorKind.InvalidData, "game.bepack: entry 0 DataCrc32 ")]
    [InlineData("too long", "1:", ErrorKind.Unsupported, "asset {1}: its content is 5 bytes, but AssetDatabaseOptions.MaxAssetBytes is 4")]
    [InlineData("error", "1:", ErrorKind.Io, "no disk")]
    [InlineData("throws", "1:", ErrorKind.Unspecified, "asset {1}: its loader BrutalEngine.Assets.Tests.Database.TestLoader threw: not ready")]
    [InlineData("cycle", "1:2 2:1", ErrorKind.InvalidData, "asset {1}: it depends on itself: {1} -> {2} -> {1}")]
    [InlineData("missing", "1:9", ErrorKind.NotFound, "dependency {9} failed: asset {9}: no mounted pack has it")]
    [InlineData("no loader", "1:2 2!:", ErrorKind.Unsupported, "dependency {2} failed: asset {2}: no loader is registered for its kind lost")]
    public void LoadTimeFailure_KeepsAFailedHandle(string failure, string assets, ErrorKind kind, string message)
    {
        // The pack reads this array, whose last byte is the content of the last asset.
        byte[] content = failure == "too long" ? new byte[5] : [1];
        byte[] file = PackWriter.Write([.. ReadPack(assets).Select(entry => entry with { Content = content })]);
        _database.MountPack(Open(new MemoryStream(file))).ThrowIfFailed();
        file[^1] ^= (byte)(failure == "corrupt" ? 0xFF : 0);
        _heroes.OnCall = failure == "throws" ? () => throw new TimeoutException("not ready") : null;
        if (failure == "error")
        {
            _failing.Add(1);
        }

        AssetHandle<Hero> hero = Load(1);
        Assert.Equal(AssetState.Loading, _database.GetState(hero));
        _database.ProcessCompletions();

        AssertFailed();
        Assert.Equal(1, _database.GetReferenceCount(hero));
        int calls = _heroes.Calls.Count;
        Assert.Equal(failure is "error" or "throws" ? 1 : 0, calls);

        // With the cause gone, the asset still stays failed, and the loader isn't called again.
        file[^1] = 1;
        _heroes.OnCall = null;
        _failing.Clear();
        Assert.Equal(hero, Load(1));
        _database.ProcessCompletions();
        AssertFailed();
        Assert.Equal(2, _database.GetReferenceCount(hero));
        Assert.Equal(calls, _heroes.Calls.Count);

        void AssertFailed()
        {
            Assert.Equal(AssetState.Failed, _database.GetState(hero));
            Assert.False(_database.TryGet(hero, out _));
            EngineError error = _database.GetError(hero);
            Assert.Equal((kind, failure == "error" ? 7 : 0), (error.Kind, error.NativeCode));
            Assert.StartsWith(Text(message), error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FailedAsset_ReloadsAfterItsUnload()
    {
        Mount("1:2,3 2: 3:");
        _failing.Add(1);
        AssetHandle<Hero> failed = Load(1);
        _database.ProcessCompletions();

        // It kept nothing of what it depends on: that is unloaded in the same call.
        Assert.Equal([2, 3, 1], Calls());
        Assert.Equal(["2 Unloaded", "3 Unloaded"], Released());

        // Released and needed again before its unload, it is still the failed asset.
        _failing.Clear();
        _database.Release(failed);
        Assert.Equal(failed, Load(1));
        _database.ProcessCompletions();
        Assert.Equal((AssetState.Failed, 1), (_database.GetState(failed), _database.GetReferenceCount(failed)));

        // Its unload calls no loader.
        _database.Release(failed);
        _database.ProcessCompletions();
        Assert.Equal(2, _heroes.Released.Count);
        Assert.Empty(_sink.Entries);
        Assert.Throws<StaleHandleException>(() => _database.GetState(failed));

        AssetHandle<Hero> hero = Load(1);
        Assert.NotEqual(failed, hero);
        _database.ProcessCompletions();
        Assert.Same(_heroes.Loaded[^1], _database.Get(hero));
        Assert.Equal([2, 3, 1, 2, 3, 1], Calls());
    }

    [Fact]
    public void FailedDependency_IsNotRunAgain()
    {
        Mount("1:4,3 2:3 3: 4:");
        _failing.Add(3);
        AssetHandle<Hero> failed = Load(3);
        _database.ProcessCompletions();
        _failing.Clear();

        AssetHandle<Hero> queued = Load(1);
        _database.ProcessCompletions();
        EngineError error = _database.LoadNow<Hero>(Id(2)).Error;

        // Nothing is loaded for an asset whose dependency has failed already.
        EngineError nested = new(ErrorKind.Io, Text("dependency {3} failed: no disk"), 7);
        Assert.Equal((nested, nested), (_database.GetError(queued), error));
        Assert.Equal([3], Calls());
        Assert.False(_database.TryGetRecord(Id(2), out _));
        Assert.Equal((_broken, 1), (_database.GetError(failed), _database.GetReferenceCount(failed)));

        // Once it is unloaded, it is loaded again.
        _database.Release(failed);
        _database.ProcessCompletions();
        Assert.True(_database.LoadNow<Hero>(Id(2)).IsSuccess);
        Assert.Equal([3, 3, 2], Calls());
    }

    [Fact]
    public void FailedDependency_NobodyHolds_FailsAllAndGoes()
    {
        Mount("1:3 2:3 3:");
        _failing.Add(3);

        AssetHandle<Hero>[] heroes = LoadAll("1N 2N");
        _database.ProcessCompletions();

        EngineError nested = new(ErrorKind.Io, Text("dependency {3} failed: no disk"), 7);
        Assert.Equal([nested, nested], heroes.Select(_database.GetError));
        Assert.Equal([3], Calls());
        Assert.False(_database.TryGetRecord(Id(3), out _));
        Assert.Empty(_heroes.Released);
    }

    // Each asset of a chain depends on the next one, and the last one fails. The last one is queued first, then every
    // so-manyth one, and asset 1. So each meets the stored error of the one queued before it.
    [Theory]
    [InlineData(17, 1)]
    [InlineData(18, 1)]
    [InlineData(60, 1)]
    [InlineData(60, 7)]
    [InlineData(60, 25)]
    public void StoredErrors_NestAsInOneLoad(int count, int step)
    {
        Mount(Chain(count));
        _failing.Add(count);
        EngineError inOneLoad = _database.LoadNow<Hero>(Id(1)).Error;

        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, count).Reverse().Where(number => (count - number) % step == 0 || number == 1).Select(number => Load(number))];
        _database.ProcessCompletions();

        Assert.Equal(inOneLoad, _database.GetError(heroes[^1]));
        Assert.Equal([count, count], Calls());
    }

    // As above, with every asset queued. That takes 7 MB. An error that nested the whole one before it would take 55 MB,
    // and one that only kept every id of its path 15 MB.
    [Fact]
    public void StoredErrors_OfALongChain_StayShort()
    {
        const int Count = 1_000;
        Mount(Chain(Count));
        _failing.Add(Count);
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, Count).Reverse().Select(number => Load(number))];

        long before = GC.GetAllocatedBytesForCurrentThread();
        _database.ProcessCompletions();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.All(heroes, hero => Assert.InRange(_database.GetError(hero).Message.Length, 1, 4_095));
        Assert.InRange(allocated, 1, 10_000_000);
    }

    [Theory]
    [InlineData("Get", AssetState.Loading, "Asset {1} can't be read, because it is Loading, not Loaded.")]
    [InlineData("Get", AssetState.Failed, "Asset {1} can't be read, because it is Failed, not Loaded: no disk")]
    [InlineData("GetError", AssetState.Loading, "Asset {1} has no error, because it is Loading, not Failed.")]
    [InlineData("GetError", AssetState.Loaded, "Asset {1} has no error, because it is Loaded, not Failed.")]
    [InlineData("Load at -2", AssetState.Loading, null)]
    [InlineData("Load at 2", AssetState.Loading, null)]
    public void WrongStateOrPriority_Throws(string call, AssetState state, string? message)
    {
        Mount("1:");
        AssetHandle<Hero> hero = Load(1);
        if (state == AssetState.Failed)
        {
            _failing.Add(1);
        }

        if (state != AssetState.Loading)
        {
            _database.ProcessCompletions();
        }

        // The priority is reported before an unknown id.
        Exception? thrown = Record.Exception(() => _ = call switch
        {
            "Get" => _database.Get(hero),
            "GetError" => _database.GetError(hero),
            "Load at 2" => _database.Load<Hero>(Id(9), (AssetPriority)2),
            _ => (object)_database.Load<Hero>(Id(9), (AssetPriority)(-2)),
        });

        if (message is null)
        {
            Assert.Equal("priority", Assert.IsType<ArgumentOutOfRangeException>(thrown).ParamName);
        }
        else
        {
            Assert.Equal(Text(message), Assert.IsType<InvalidOperationException>(thrown).Message);
        }

        Assert.Equal((state, 1), (_database.GetState(hero), _database.GetReferenceCount(hero)));
    }

    // Before the object exists, a handle is checked against the type that the loader is registered with.
    [Fact]
    public void HandleOfAnotherType_IsRefusedWithoutAnObject()
    {
        Mount("1:");
        AssetHandle<Hero> hero = Load(1);
        AssetHandle<BytesAsset> foreign = new(hero.Value);
        AssetHandle<object> asBase = new(hero.Value);

        ArgumentException refused = Assert.Throws<ArgumentException>(() => _database.GetState(foreign));

        Assert.StartsWith($"{foreign} is a handle from another asset database: here, it is the handle of asset {Id(1)}", refused.Message, StringComparison.Ordinal);
        Assert.Equal(AssetState.Loading, _database.GetState(asBase));
        Assert.False(_database.TryGet(asBase, out _));
    }

    [Fact]
    public void PackMountedAfterLoad_Counts()
    {
        AssetPack unmounted = Mount(ReadPack("4:"));
        Mount("1:2 3:4");
        AssetHandle<Hero> found = Load(1);
        AssetHandle<Hero> lost = Load(3);

        Mount("2:");
        _database.UnmountPack(unmounted);
        _database.ProcessCompletions();

        Assert.Equal(AssetState.Loaded, _database.GetState(found));
        Assert.Equal(
            new EngineError(ErrorKind.NotFound, Text("dependency {4} failed: asset {4}: no mounted pack has it")), _database.GetError(lost));
    }

    [Fact]
    public void ReleasedRequest_NeverReads()
    {
        AssetPack pack = Mount(Entry(1, "hero") with { Content = [1] });
        AssetHandle<Hero> hero = Load(1);

        _database.Release(hero);
        Assert.Equal((AssetState.Loading, 0), (_database.GetState(hero), _database.GetReferenceCount(hero)));
        _database.ProcessCompletions();

        Assert.Empty(_heroes.Calls);
        Assert.Empty(_heroes.Released);
        Assert.Equal(0, pack.ReadLockHolds);
        Assert.Throws<StaleHandleException>(() => _database.GetState(hero));
        Assert.False(_database.TryGetRecord(Id(1), out _));
    }

    [Fact]
    public void ReleasedAndLoadedAgain_LoadsOnce()
    {
        Mount("1: 2:");
        AssetHandle<Hero>[] heroes = LoadAll("1N 2N");

        // It keeps its place in the queue too.
        _database.Release(heroes[0]);
        Assert.Equal(heroes[0], Load(1));
        _database.ProcessCompletions();

        Assert.Equal([1, 2], Calls());
        Assert.Equal((AssetState.Loaded, 1), (_database.GetState(heroes[0]), _database.GetReferenceCount(heroes[0])));
    }

    // Asset 2 has lost its last reference, but asset 1, whose turn comes later, depends on it.
    [Fact]
    public void ReleasedRequest_NeededByAnother_Loads()
    {
        Mount("1:2 2:");
        AssetHandle<Hero>[] heroes = LoadAll("2H 1N");

        _database.Release(heroes[0]);
        _database.ProcessCompletions();

        Assert.Equal([2, 1], Calls());
        Assert.Equal([1, 1], heroes.Select(_database.GetReferenceCount));
        Assert.Empty(_heroes.Released);
    }

    [Fact]
    public void LoadNow_TakesQueuedRequests()
    {
        Mount("1:2,3 2: 3: 4:");
        AssetHandle<Hero>[] queued = LoadAll("4H 1L 2N");

        AssetHandle<Hero> hero = _database.LoadNow<Hero>(Id(1)).Value;

        Assert.Equal(queued[1], hero);
        Assert.Equal([2, 3, 1], Calls());
        Assert.Equal([AssetState.Loading, AssetState.Loaded, AssetState.Loaded], queued.Select(_database.GetState));
        Assert.Equal([1, 2, 2], queued.Select(_database.GetReferenceCount));

        // They have left the queue.
        _database.ProcessCompletions();
        Assert.Equal([2, 3, 1, 4], Calls());
    }

    // Asset 1 depends on 2. The game has queued asset 1, or 2, or both.
    [Theory]
    [InlineData("1N")]
    [InlineData("2N")]
    [InlineData("1N 2N")]
    public void LoadNow_OfAFailedAsset(string requests)
    {
        Mount("1:2 2:");
        _failing.Add(2);
        AssetHandle<Hero>[] queued = LoadAll(requests);
        EngineError nested = new(ErrorKind.Io, Text("dependency {2} failed: no disk"), 7);

        Assert.Equal(nested, _database.LoadNow<Hero>(Id(1)).Error);

        // Whoever has a handle sees the failure. Nothing is kept of the other asset.
        Assert.All(queued, hero => Assert.Equal((AssetState.Failed, 1), (_database.GetState(hero), _database.GetReferenceCount(hero))));
        Assert.All(queued, hero => Assert.Equal(_database.GetId(hero) == Id(1) ? nested : _broken, _database.GetError(hero)));
        Assert.Equal(requests.Contains('1', StringComparison.Ordinal), _database.TryGetRecord(Id(1), out _));
        Assert.Equal(requests.Contains('2', StringComparison.Ordinal), _database.TryGetRecord(Id(2), out _));

        // A failed asset gives its error, and no reference, without a call to its loader.
        _failing.Clear();
        Assert.Equal(nested, _database.LoadNow<Hero>(Id(1)).Error);
        _database.ProcessCompletions();
        Assert.Equal([2], Calls());
        Assert.All(queued, hero => Assert.Equal(1, _database.GetReferenceCount(hero)));
    }

    // The walk finds the failure, before any loader runs.
    [Theory]
    [InlineData("1:9", ErrorKind.NotFound)]
    [InlineData("1:2 2:1", ErrorKind.InvalidData)]
    public void LoadNow_FailsInTheWalk_FailsTheQueuedAsset(string assets, ErrorKind kind)
    {
        Mount(assets);
        AssetHandle<Hero> hero = Load(1);

        EngineError error = _database.LoadNow<Hero>(Id(1)).Error;

        Assert.Equal(kind, error.Kind);
        Assert.Equal((AssetState.Failed, 1), (_database.GetState(hero), _database.GetReferenceCount(hero)));
        Assert.Equal(error, _database.GetError(hero));
        Assert.Equal(error, _database.LoadNow<Hero>(Id(1)).Error);

        // Another type is refused before the error that the asset has.
        Assert.Contains("it can't be loaded as a ", _database.LoadNow<BytesAsset>(Id(1)).Error.Message, StringComparison.Ordinal);
        Assert.Empty(_heroes.Calls);
    }

    // Assets 1 to 4 are queued, and 5 waits for its unload. Asset 2 throws, in its turn or in a LoadNow before that.
    [Theory]
    [InlineData("the log", false)]
    [InlineData("the log", true)]
    [InlineData("the stream of the pack", false)]
    [InlineData("the stream of the pack", true)]
    public void ExceptionInARun_LeavesTheRestQueued(string cause, bool now)
    {
        using Logger logger = new(new LoggerOptions { Sinks = [new FullSink()] });
        using AssetDatabase database = InlineDatabase.Create(new() { Logger = logger });
        database.RegisterLoader(_heroes);

        // Only asset 2 has content, so only its load reads.
        TrackingStream stream = new(PackWriter.Write([.. ReadPack("1: 2: 3: 4: 5:").Select((entry, i) => entry with { Content = i == 1 ? [2] : [] })]));
        database.MountPack(Open(stream)).ThrowIfFailed();
        database.Release(database.LoadNow<Hero>(Id(5)).Value);
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 4).Select(number => database.Load<Hero>(Id(number)).Value)];
        stream.BeforeRead = cause == "the log" ? null : (_, _) => throw new NotSupportedException("no reads today");
        _heroes.OnLoad = (in AssetLoadContext context) => Number(context.Id) == 2 ? throw new TimeoutException("not ready") : null;

        Exception? thrown = now
            ? Record.Exception(() => database.LoadNow<Hero>(Id(2)).ToResult().ThrowIfFailed())
            : Record.Exception(database.ProcessCompletions);

        Assert.IsType(cause == "the log" ? typeof(InsufficientMemoryException) : typeof(NotSupportedException), thrown);
        Assert.Equal(
            [now ? AssetState.Loading : AssetState.Loaded, AssetState.Failed, AssetState.Loading, AssetState.Loading],
            heroes.Select(database.GetState));
        Assert.Equal(new EngineError(ErrorKind.Unspecified, Text($"asset {{2}}: loading it threw: {thrown!.Message}")), database.GetError(heroes[1]));
        Assert.Empty(_heroes.Released);

        // The next call goes on with the others and with the unloads.
        database.ProcessCompletions();
        Assert.Equal([AssetState.Loaded, AssetState.Failed, AssetState.Loaded, AssetState.Loaded], heroes.Select(database.GetState));
        Assert.Equal(["5 Unloaded"], Released());
        Assert.Equal([1, 1, 1, 1], heroes.Select(database.GetReferenceCount));
    }

    // Asset 1 depends on 2 and 3, and asset 3 throws.
    [Fact]
    public void ExceptionInADependency_FailsBoth()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [new FullSink()] });
        using AssetDatabase database = InlineDatabase.Create(new() { Logger = logger });
        database.RegisterLoader(_heroes);
        database.MountPack(Open(new MemoryStream(PackWriter.Write(ReadPack("1:2,3 2: 3: 4:3"))))).ThrowIfFailed();
        AssetHandle<Hero>[] heroes = [database.Load<Hero>(Id(1)).Value, database.Load<Hero>(Id(4)).Value];
        _heroes.OnLoad = (in AssetLoadContext context) => Number(context.Id) == 3 ? throw new TimeoutException("not ready") : null;

        Exception? thrown = Record.Exception(database.ProcessCompletions);
        Assert.Equal([AssetState.Failed, AssetState.Loading], heroes.Select(database.GetState));
        database.ProcessCompletions();

        // The other asset that depends on it fails without another call to its loader. Nobody holds 2 and 3.
        EngineError nested = new(ErrorKind.Unspecified, Text($"dependency {{3}} failed: asset {{3}}: loading it threw: {thrown!.Message}"));
        Assert.Equal([nested, nested], heroes.Select(database.GetError));
        Assert.Equal([2, 3], Calls());
        Assert.Equal(["2 Unloaded"], Released());
        Assert.False(database.TryGetRecord(Id(3), out _));
    }

    // The game has a handle of asset 1, which it loads now, and none of asset 2, which throws.
    [Fact]
    public void LoadNow_ExceptionInADependency_FailsTheQueuedAsset()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [new FullSink()] });
        using AssetDatabase database = InlineDatabase.Create(new() { Logger = logger });
        database.RegisterLoader(_heroes);
        database.MountPack(Open(new MemoryStream(PackWriter.Write(ReadPack("1:2 2:"))))).ThrowIfFailed();
        AssetHandle<Hero> hero = database.Load<Hero>(Id(1)).Value;
        _heroes.OnLoad = (in AssetLoadContext context) => Number(context.Id) == 2 ? throw new TimeoutException("not ready") : null;

        Exception? thrown = Record.Exception(() => database.LoadNow<Hero>(Id(1)).ToResult().ThrowIfFailed());

        Assert.IsType<InsufficientMemoryException>(thrown);
        Assert.Equal((AssetState.Failed, 1), (database.GetState(hero), database.GetReferenceCount(hero)));
        Assert.Equal(
            new EngineError(ErrorKind.Unspecified, Text($"dependency {{2}} failed: asset {{2}}: loading it threw: {thrown.Message}")),
            database.GetError(hero));
        Assert.False(database.TryGetRecord(Id(2), out _));
    }

    // Asset 1 is raised and released, so its turn passes without a load. Then asset 2 throws, before the unloads could free
    // asset 1. What the queue still has of the first request of 1 doesn't count for the second one, which is at Low.
    [Fact]
    public void RequestPassedOverBeforeAnException_IsQueuedAgain()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [new FullSink()] });
        using AssetDatabase database = InlineDatabase.Create(new() { Logger = logger });
        database.RegisterLoader(_heroes);
        database.MountPack(Open(new MemoryStream(PackWriter.Write(ReadPack("1: 2: 3:"))))).ThrowIfFailed();
        AssetHandle<Hero> hero = database.Load<Hero>(Id(1)).Value;
        _ = database.Load<Hero>(Id(1), AssetPriority.High).Value;
        _ = database.Load<Hero>(Id(2), AssetPriority.High).Value;
        database.Release(hero);
        database.Release(hero);
        _heroes.OnLoad = (in AssetLoadContext context) => Number(context.Id) == 2 ? throw new TimeoutException("not ready") : null;
        Assert.IsType<InsufficientMemoryException>(Record.Exception(database.ProcessCompletions));
        Assert.Equal((AssetState.Loading, 0), (database.GetState(hero), database.GetReferenceCount(hero)));

        Assert.Equal(hero, database.Load<Hero>(Id(1), AssetPriority.Low).Value);
        _ = database.Load<Hero>(Id(3)).Value;
        database.ProcessCompletions();

        Assert.Equal((AssetState.Loaded, 1), (database.GetState(hero), database.GetReferenceCount(hero)));
        Assert.Equal([2, 3, 1], Calls());
    }

    [Fact]
    public void ExceptionWhoseMessageThrows_FailsTheAsset()
    {
        TrackingStream stream = new(PackWriter.Write([Entry(1, "hero") with { Content = [1] }]));
        _database.MountPack(Open(stream)).ThrowIfFailed();
        AssetHandle<Hero> hero = Load(1);
        TextlessException failure = new(TextlessException.Throws, text: null);
        stream.BeforeRead = (_, _) => throw failure;

        // Neither Assert.Throws nor Record.Exception, because both read the message.
        bool reached = false;
        try
        {
            _database.ProcessCompletions();
        }
        catch (TextlessException thrown)
        {
            reached = ReferenceEquals(failure, thrown);
        }

        Assert.True(reached);
        Assert.Equal(AssetState.Failed, _database.GetState(hero));
        Assert.Equal(
            new EngineError(ErrorKind.Unspecified, Text($"asset {{1}}: loading it threw: {typeof(TextlessException)}")), _database.GetError(hero));
    }

    [Fact]
    public void LoaderInProcessCompletions_CantChangeTheDatabase()
    {
        Mount("1: 2:");
        AssetHandle<Hero> hero = Load(1);
        AssetState seen = default;
        Exception? thrown = null;
        _heroes.OnCall = () =>
        {
            seen = _database.GetState(hero);
            thrown = Record.Exception(() => _database.Load<Hero>(Id(2)));
        };

        _database.ProcessCompletions();

        Assert.Equal(AssetState.Loading, seen);
        Assert.Equal(
            "AssetDatabase.Load was called by a loader, but a loader can't change the asset database that is calling it.",
            Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.False(_database.TryGetRecord(Id(2), out _));
        Assert.Equal(AssetState.Loading, _database.GetState(Load(2)));
    }

    [Fact]
    public void StateReads_DoNotAllocate()
    {
        Mount("1: 2: 3:");
        _failing.Add(2);
        AssetHandle<Hero>[] finished = LoadAll("1N 2N");
        _database.ProcessCompletions();
        AssetHandle<Hero>[] heroes = [.. finished, Load(3)];
        AssetId[] ids = [Id(1), Id(2), Id(3)];
        _ = Exercise(heroes, ids, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = Exercise(heroes, ids, AllocationRounds);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Per round: the states 2, 3 and 1, one object, the error's code 7, and three more loads.
        Assert.Equal(AllocationRounds * (6L + 1L + 7L + 3L), checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private long Exercise(AssetHandle<Hero>[] heroes, AssetId[] ids, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            for (int hero = 0; hero < heroes.Length; hero++)
            {
                checksum += (int)_database.GetState(heroes[hero]);
                checksum += _database.TryGet(heroes[hero], out _) ? 1 : 0;
                checksum += _database.Load<Hero>(ids[hero]).IsSuccess ? 1 : 0;
                _database.Release(heroes[hero]);
            }

            checksum += _database.GetError(heroes[1]).NativeCode;
        }

        return checksum;
    }

    private static int Number(AssetId id) => int.Parse(id.ToString()[^12..], CultureInfo.InvariantCulture);

    private AssetHandle<Hero> Load(int number, AssetPriority priority = AssetPriority.Normal) =>
        _database.Load<Hero>(Id(number), priority).Value;

    // "5L 2N 6H 5-": asset 5 at Low, then 2 at Normal, then 6 at High, and then a release of asset 5. The handles in this order.
    private AssetHandle<Hero>[] LoadAll(string requests, AssetDatabase? database = null)
    {
        database ??= _database;
        return [.. requests.Split(' ').Select(request =>
        {
            AssetId id = Id(int.Parse(request[..^1], CultureInfo.InvariantCulture));
            if (request[^1] != '-')
            {
                return database.Load<Hero>(id, request[^1] switch { 'L' => AssetPriority.Low, 'H' => AssetPriority.High, _ => AssetPriority.Normal }).Value;
            }

            Assert.True(database.TryGetRecord(id, out Internal.AssetRecord? record));
            AssetHandle<Hero> released = new(record.Handle);
            database.Release(released);
            return released;
        })];
    }

    // A database with one worker, which has that asset until the gate opens.
    private AssetDatabase HoldAWorker(int number, PackEntry[] entries)
    {
        _heroes.OnLoad = (in AssetLoadContext context) =>
        {
            if (Number(context.Id) == number)
            {
                _gate.Hold();
            }

            return null;
        };
        _threaded = AssetDatabase.Create(new() { Logger = _logger, MaxAssetBytes = 4 }).Value;
        _threaded.RegisterLoader(_heroes);
        _threaded.MountPack(Open(new MemoryStream(PackWriter.Write(entries)))).ThrowIfFailed();
        _ = _threaded.Load<Hero>(Id(number)).Value;
        _threaded.ProcessCompletions();
        _gate.WaitUntilHeld();
        return _threaded;
    }

    // The assets whose loader was called so far, in order.
    private IEnumerable<int> Calls() => _heroes.Calls.Select(call => Number(call.Id));

    private IEnumerable<string> Released() =>
        _heroes.Released.Select(released => $"{int.Parse(released.Asset.Name[^12..], CultureInfo.InvariantCulture)} {released.Reason}");

    private void Mount(string assets) => Array.ForEach(assets.Split('|'), pack => Mount(ReadPack(pack)));

    private AssetPack Mount(params PackEntry[] entries)
    {
        AssetPack pack = Open(new MemoryStream(PackWriter.Write(entries)));
        _database.MountPack(pack).ThrowIfFailed();
        return pack;
    }

    // The test disposes the pack.
    private AssetPack Open(Stream stream)
    {
        AssetPack pack = AssetPack.Open(stream, "game.bepack").Value;
        _packs.Add(pack);
        return pack;
    }
}
