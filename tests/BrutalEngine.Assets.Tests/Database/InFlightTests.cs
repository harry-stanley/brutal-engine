using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using CsCheck;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;
using PackCompression = BrutalEngine.Assets.Tests.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// The bound on the bytes of the loads on their way (docs/design/assets.md section 5). Assets are written as "number=size".
/// One of n bytes counts 2n, because its content is stored uncompressed and both lengths count. A row holds loaders on gates,
/// and waits until every other worker is idle: what hasn't started by then doesn't start by itself.
/// </summary>
public sealed class InFlightTests : IDisposable
{
    private readonly Dictionary<int, LoadGate> _gates = [];
    private readonly RecordingSink _log = new();
    private readonly FullSink _fullLog = new();

    // What the loader does for an asset, after its gate.
    private readonly Dictionary<int, LoadScript> _scripts = [];
    private Action<int>? _onRelease;
    private TestLoader _heroes = new("hero");
    private Logger? _logger;
    private AssetPack? _pack;
    private AssetDatabase? _created;
    private int _workerCount;

    private AssetDatabase Database => _created!;

    private AssetWorkers Workers => Database.Workers!;

    // The gates first: a loader that is still held would keep Dispose waiting.
    public void Dispose()
    {
        foreach (LoadGate gate in _gates.Values)
        {
            gate.Open();
        }

        _onRelease = null;
        _created?.Dispose();
        _pack?.Dispose();
        _logger?.Dispose();
        foreach (LoadGate gate in _gates.Values)
        {
            gate.Dispose();
        }
    }

    // Two of the four meet the bound exactly. Each worker looks at its own start whether that makes three.
    [Fact]
    public void Bound_LimitsStartedRequests()
    {
        Create("1=5 2=5 3=5 4=5", max: 20, workers: 8);
        int started = 0;
        int applied = 0;
        ConcurrentQueue<int> tooMany = [];
        Workers.BeforeLoad = () =>
        {
            int now = Interlocked.Increment(ref started) - Volatile.Read(ref applied);
            if (now > 2)
            {
                tooMany.Enqueue(now);
            }
        };
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 4).Select(number => Load(number))];
        Database.ProcessCompletions();

        foreach (int half in (int[])[2, 4])
        {
            LoadGate.WaitUntil(() => _heroes.CallCount >= half);
            WaitUntilIdle();

            // Their results have arrived, and count until the call that takes them.
            Assert.Equal((half, 20), (_heroes.CallCount, Workers.InFlightBytes));
            Volatile.Write(ref applied, half);
            Database.ProcessCompletions();
        }

        Assert.Empty(tooMany);
        Assert.All(heroes, hero => Assert.Equal(AssetState.Loaded, Database.GetState(hero)));
        Assert.Equal(0, Workers.InFlightBytes);
    }

    // Asset 3 has no bytes at all, and still waits: asset 2 is alone.
    [Fact]
    public void LargerThanTheBound_LoadsAlone()
    {
        Create("1=2 2=30 3=0", max: 10, workers: 3, held: [1, 2]);
        AssetHandle<Hero>[] heroes = [Load(1), Load(2), Load(3)];
        Database.ProcessCompletions();
        _gates[1].WaitUntilHeld();
        WaitUntilIdle(held: 1);
        Assert.Equal([1], Calls());

        _gates[1].Open();
        LoadGate.WaitUntil(() => Workers.ArrivedCount == 1);
        Database.ProcessCompletions();
        _gates[2].WaitUntilHeld();
        WaitUntilIdle(held: 1);
        Assert.Equal([1, 2], Calls());
        Assert.Equal(60, Workers.InFlightBytes);

        _gates[2].Open();
        ProcessUntil(() => heroes.All(hero => Database.GetState(hero) == AssetState.Loaded));
        Assert.Equal([1, 2, 3], Calls());
        Assert.Equal(0, Workers.InFlightBytes);
    }

    // Assets 3 and 4 would fit beside asset 1, and asset 2, which is before them, doesn't.
    [Fact]
    public void SmallerRequest_DoesNotOvertake()
    {
        Create("1=3 2=4 3=1 4=1", max: 10, workers: 4, held: [1, 2, 3, 4]);
        _ = Enumerable.Range(1, 4).Select(number => Load(number)).ToArray();
        Database.ProcessCompletions();
        _gates[1].WaitUntilHeld();
        WaitUntilIdle(held: 1);
        Assert.Equal([1], Calls());

        // A result that waits still has its bytes.
        _gates[1].Open();
        LoadGate.WaitUntil(() => Workers.ArrivedCount == 1);
        WaitUntilIdle();
        Assert.Equal([1], Calls());
        Assert.Equal(6, Workers.InFlightBytes);

        Database.ProcessCompletions();
        _gates[2].WaitUntilHeld();
        _gates[3].WaitUntilHeld();
        WaitUntilIdle(held: 2);
        Assert.Equal([1, 2, 3], Calls().Order());
        Assert.Equal(10, Workers.InFlightBytes);

        // Asset 3 is still held.
        _gates[2].Open();
        LoadGate.WaitUntil(() => Workers.ArrivedCount == 1);
        Database.ProcessCompletions();
        _gates[4].WaitUntilHeld();
        Assert.Equal(4, Workers.InFlightBytes);
    }

    // Asset 1 is held, and asset 2 doesn't fit beside it. Assets 3 and 4 both do, once nothing larger is before them.
    [Theory]
    [InlineData("released", 0)]
    [InlineData("loaded at once", 1)]
    [InlineData("behind the others", 0)]
    public void LargeRequestThatGoes_LetsTheNextOnesStart(string way, int callsForIt)
    {
        Create("1=3 2=4 3=1 4=1", max: 10, workers: 3, held: [1, 3, 4]);
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 4).Select(number => Load(number))];
        Database.ProcessCompletions();
        _gates[1].WaitUntilHeld();
        WaitUntilIdle(held: 1);

        switch (way)
        {
            case "released":
                Database.Release(heroes[1]);
                Database.ProcessCompletions();
                break;

            case "loaded at once":
                // The workers don't wait for the end of this call either. The asset fails if they do.
                _scripts[2] = (in AssetLoadContext _) =>
                {
                    LoadGate.WaitUntil(() => Calls().Contains(3) && Calls().Contains(4));
                    return null;
                };
                Assert.Equal(heroes[1], Database.LoadNow<Hero>(Id(2)).Value);
                Assert.Equal(AssetState.Loaded, Database.GetState(heroes[1]));
                break;

            default:
                _ = Load(3, AssetPriority.High);
                _ = Load(4, AssetPriority.High);
                Database.ProcessCompletions();
                break;
        }

        _gates[3].WaitUntilHeld();
        _gates[4].WaitUntilHeld();
        Assert.Equal((callsForIt, 10), (Calls().Count(number => number == 2), Workers.InFlightBytes));

        // Asset 1 is still held. A worker that gave up waiting at its gate would have started the others.
        Assert.Equal(0, Workers.ArrivedCount);
    }

    // Asset 2 is raised, so it starts while its older entry is still in the queue. Behind that come 3 and 4, which go as well, and
    // 5. Each of the three would be too large for what asset 2 leaves, and 5 meets the bound exactly.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EntryOfALoadThatHasGone_HoldsNothingUp(bool isDroppedLast)
    {
        Create("1=3 2=4 3=4 4=4 5=1", max: 10, workers: 2, held: [1, 2, 5]);
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 5).Select(number => Load(number))];
        Database.ProcessCompletions();
        _gates[1].WaitUntilHeld();
        _ = Load(2, AssetPriority.High);
        Database.ProcessCompletions();
        _gates[1].Open();
        LoadGate.WaitUntil(() => Workers.ArrivedCount == 1);
        Database.ProcessCompletions();
        _gates[2].WaitUntilHeld();

        Action drop = () =>
        {
            Database.Release(heroes[2]);
            Database.ProcessCompletions();
        };
        Action takeBack = () => _ = Database.LoadNow<Hero>(Id(4)).Value;
        (isDroppedLast ? takeBack : drop)();
        WaitUntilIdle(held: 1);
        Assert.DoesNotContain(5, Calls());
        (isDroppedLast ? drop : takeBack)();

        // In any order: asset 5 can start while the owner thread still loads asset 4.
        _gates[5].WaitUntilHeld();
        Assert.Equal([1, 2, 4, 5], Calls().Order());
        Assert.Equal(10, Workers.InFlightBytes);
    }

    // Asset 1 uses up the bound: its result has arrived, and no call has taken it. Asset 2 is queued behind it, and 3 is new.
    [Fact]
    public void LoadNow_IgnoresTheBound()
    {
        Create("1=5 2=5 3=5", max: 10, workers: 1);
        List<long> seen = [];
        _scripts[2] = _scripts[3] = (in AssetLoadContext _) =>
        {
            seen.Add(Workers.InFlightBytes);
            return null;
        };
        AssetHandle<Hero> first = Load(1);
        _ = Load(2);
        Database.ProcessCompletions();
        LoadGate.WaitUntil(() => Workers.ArrivedCount == 1);
        WaitUntilIdle();
        Assert.Equal([1], Calls());

        Assert.Equal(AssetState.Loaded, Database.GetState(Database.LoadNow<Hero>(Id(2)).Value));
        Assert.Equal(AssetState.Loaded, Database.GetState(Database.LoadNow<Hero>(Id(3)).Value));

        // What it runs itself never counts.
        Assert.Equal([10, 10], seen);
        Assert.Equal((AssetState.Loading, 10), (Database.GetState(first), Workers.InFlightBytes));
        Assert.Equal(first, Database.LoadNow<Hero>(Id(1)).Value);
        Assert.Equal((AssetState.Loaded, 0), (Database.GetState(first), Workers.InFlightBytes));
    }

    // Asset 1 uses up the bound, so asset 2 starts only once the bytes are back. The worker is held with asset 1 inside a loader
    // that runs there, and before the read for one that runs on the owner thread. Asset 2 has another size, so that it can't
    // stand in for bytes that came back too early.
    [Theory]
    [InlineData("applied", AssetLoadThread.Worker)]
    [InlineData("applied", AssetLoadThread.OwnerThread)]
    [InlineData("failed", AssetLoadThread.Worker)]
    [InlineData("failed", AssetLoadThread.OwnerThread)]
    [InlineData("released", AssetLoadThread.Worker)]
    [InlineData("released", AssetLoadThread.OwnerThread)]
    [InlineData("cancelled", AssetLoadThread.Worker)]
    [InlineData("cancelled", AssetLoadThread.OwnerThread)]
    [InlineData("loaded at once", AssetLoadThread.Worker)]
    [InlineData("loaded at once", AssetLoadThread.OwnerThread)]
    [InlineData("the log throws", AssetLoadThread.Worker)]
    [InlineData("the log throws", AssetLoadThread.OwnerThread)]
    [InlineData("cancelled, and the log throws", AssetLoadThread.Worker)]
    public void EveryEnd_GivesTheBytesBack(string end, AssetLoadThread thread)
    {
        bool isCancelled = end.StartsWith("cancelled", StringComparison.Ordinal);
        bool logThrows = end.EndsWith("the log throws", StringComparison.Ordinal);
        bool onOwner = thread == AssetLoadThread.OwnerThread;
        Create("1=5 2=4", max: 10, workers: 1, held: onOwner ? [] : [1], traits: new() { Thread = thread }, sink: logThrows ? _fullLog : _log);
        LoadGate gate = onOwner ? _gates[0] = new() : _gates[1];
        Workers.BeforeLoad = onOwner ? gate.Hold : null;

        // What still counts while the owner thread calls the loader of asset 1: that call belongs to taking the result.
        List<long> seen = [];
        _scripts[1] = (in AssetLoadContext _) =>
        {
            if (onOwner)
            {
                seen.Add(Workers.InFlightBytes);
            }

            return logThrows ? throw new TimeoutException("not ready") : end == "failed" ? new EngineError(ErrorKind.Io, "no disk") : null;
        };
        _onRelease = _ => seen.Add(isCancelled ? Workers.InFlightBytes : 10);
        (AssetHandle<Hero> hero, AssetHandle<Hero> next) = (Load(1), Load(2));
        Database.ProcessCompletions();
        gate.WaitUntilHeld();
        Assert.Equal(10, Workers.InFlightBytes);
        if (isCancelled || end == "released")
        {
            Database.Release(hero);
        }

        if (isCancelled)
        {
            Database.ProcessCompletions();
            Assert.Equal((1, 10), (Database.CancelledCount, Workers.InFlightBytes));
        }

        gate.Open();
        LoadGate.WaitUntil(() => Workers.ArrivedCount == 1);
        WaitUntilIdle();
        Assert.Equal(10, Workers.InFlightBytes);
        Assert.DoesNotContain(2, Calls());

        Action take = end == "loaded at once" ? () => _ = Database.LoadNow<Hero>(Id(1)).Value : Database.ProcessCompletions;
        Exception? thrown = Xunit.Record.Exception(take);

        Assert.Same(logThrows ? Assert.Single(_fullLog.Thrown) : null, thrown);
        ProcessUntil(() => Database.GetState(next) == AssetState.Loaded);
        Assert.Equal((0, 0), (Workers.InFlightBytes, Database.CancelledCount));
        Assert.All(seen, bytes => Assert.Equal(10, bytes));

        // Asset 2, and asset 1 unless it was dropped: cancelled, or released before its loader was called. One whose loader had
        // made its object by then is loaded, and unloaded in the same call.
        Assert.Equal(isCancelled || (end == "released" && onOwner) ? 1 : 2, Database.Statistics.LoadsCompleted);

        // The loader's call on the owner thread, or the release of the object that a cancelled load or a released asset had.
        Assert.Equal(end is "released" or "cancelled" ? !onOwner : onOwner, seen.Count == 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InFlightBytes_CountsBothLengths(bool isCompressed)
    {
        Create("1=400", max: 1, workers: 1, held: [1], compression: isCompressed ? PackCompression.Deflate : PackCompression.None);
        AssetPackEntry entry = _pack!.GetEntry(0);
        Assert.Equal((400, isCompressed), (entry.Length, entry.StoredLength < 400));

        _ = Load(1);
        Database.ProcessCompletions();
        _gates[1].WaitUntilHeld();

        Assert.Equal(400 + entry.StoredLength, Workers.InFlightBytes);
    }

    // With the smallest bound, and all at the same time.
    [Fact]
    public void StreamAssets_CountNothing()
    {
        Create("1=400 2=400 3=400", max: 1, workers: 3, held: [1, 2, 3], traits: new() { Content = AssetContentMode.Stream });
        _ = Enumerable.Range(1, 3).Select(number => Load(number)).ToArray();
        Database.ProcessCompletions();

        foreach (LoadGate gate in _gates.Values)
        {
            gate.WaitUntilHeld();
        }

        Assert.Equal(new AssetStatistics { Live = 3, Loading = 3 }, Database.Statistics);
    }

    // The asset of a cancelled load is gone at once. Its bytes are there until a call takes the result.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Statistics_FollowALoad(bool isCancelled)
    {
        Create("1=400", max: 1, workers: 1, held: [1], compression: PackCompression.Deflate);
        Assert.Equal(default, Database.Statistics);
        AssetHandle<Hero> hero = Load(1);
        AssetStatistics expected = new() { Live = 1, Loading = 1, ResidentBytes = 400 };
        Assert.Equal(expected, Database.Statistics);

        Database.ProcessCompletions();
        _gates[1].WaitUntilHeld();
        expected = expected with { InFlightBytes = 400 + _pack!.GetEntry(0).StoredLength };
        Assert.Equal(expected, Database.Statistics);

        if (isCancelled)
        {
            // Until the call, it still has its handle.
            Database.Release(hero);
            Assert.Equal(expected, Database.Statistics);
            Database.ProcessCompletions();
            expected = new() { InFlightBytes = expected.InFlightBytes };
            Assert.Equal(expected, Database.Statistics);
        }

        _gates[1].Open();
        LoadGate.WaitUntil(() => Workers.ArrivedCount == 1);
        Assert.Equal(expected, Database.Statistics);
        Database.ProcessCompletions();
        Assert.Equal(isCancelled ? default : new AssetStatistics { Live = 1, ResidentBytes = 400, LoadsCompleted = 1 }, Database.Statistics);
    }

    // A stream that is on its way counts nothing, so an asset that is larger than the bound doesn't wait for it.
    [Fact]
    public void LargerThanTheBound_StartsBesideAStream()
    {
        Create("1=9 2=9", max: 1, workers: 2, held: [1, 2], streams: [1]);
        _ = Load(1);
        Database.ProcessCompletions();
        _gates[1].WaitUntilHeld();
        _ = Load(2);
        Database.ProcessCompletions();

        _gates[2].WaitUntilHeld();

        Assert.Equal((18, 0), (Workers.InFlightBytes, Workers.ArrivedCount));
    }

    // Two workers wait for the bound, which the result of asset 1 uses up. A thread of its own owns the database, so that a
    // Dispose without an end fails only this row.
    [Fact]
    public void Dispose_WakesWaitingWorkers()
    {
        AssetWorkers? workers = null;
        Exception? failure = null;
        Thread owner = new(() => failure = Xunit.Record.Exception(() =>
        {
            Create("1=5 2=5", max: 10, workers: 2);
            _ = Load(1);
            _ = Load(2);
            Database.ProcessCompletions();
            LoadGate.WaitUntil(() => Workers.ArrivedCount == 1);
            WaitUntilIdle();
            workers = Workers;
            AssetDatabase database = Database;
            _created = null;
            database.Dispose();
        }))
        {
            IsBackground = true,
        };

        owner.Start();

        Assert.True(owner.Join(TimeSpan.FromSeconds(60)), "Dispose didn't return.");
        Assert.Null(failure);
        Assert.Equal([1], Calls());
        Assert.Equal(0, workers!.InFlightBytes);
    }

    // Whatever the game does, every load ends, so no worker sleeps while there is something that it can start. And each one that
    // starts either fits, or is alone.
    [Fact]
    public void RandomLoads_AllEnd()
    {
        const int Assets = 6;
        Gen.Select(Gen.Int[0, 6].Array[Assets], Gen.Int[1, 16], Gen.Int[1, 4], Gen.Select(Gen.Int[0, 7], Gen.Int[1, Assets]).Array[1, 40]).Sample(
            (sizes, max, workers, steps) =>
            {
                Create(string.Join(' ', sizes.Select((size, i) => $"{i + 1}={size}")), max, workers);
                ConcurrentQueue<long> starts = [];
                Workers.BeforeLoad = () => starts.Enqueue(Workers.InFlightBytes);
                foreach ((int call, int number) in steps)
                {
                    bool isKnown = Database.TryGetRecord(Id(number), out AssetRecord? record) && record.References > 0;
                    switch (call)
                    {
                        case < 3:
                            _ = Load(number, (AssetPriority)(call - 1));
                            break;

                        case 3:
                            _ = Database.LoadNow<Hero>(Id(number)).Value;
                            break;

                        case < 6 when isKnown:
                            Database.Release(new AssetHandle<Hero>(record!.Handle));
                            break;

                        case > 5:
                            Database.ProcessCompletions();
                            break;
                    }
                }

                AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, Assets).Select(number => Load(number))];
                ProcessUntil(() => heroes.All(hero => Database.GetState(hero) == AssetState.Loaded) && Database.CancelledCount == 0);

                Assert.Equal(0, Workers.InFlightBytes);
                Assert.All(starts, bytes => Assert.True(bytes <= max || sizes.Contains((int)bytes / 2), $"{bytes} bytes were in flight."));
                Database.Dispose();
                _pack!.Dispose();
                _logger!.Dispose();
            },
            iter: 500,
            threads: 1);
    }

    private static int Number(string id) => int.Parse(id[^12..], CultureInfo.InvariantCulture);

    private void Create(
        string assets,
        long max,
        int workers,
        int[]? held = null,
        AssetLoaderTraits traits = default,
        PackCompression compression = PackCompression.None,
        ILogSink? sink = null,
        int[]? streams = null)
    {
        foreach (int number in held ?? [])
        {
            _gates.Add(number, new LoadGate());
        }

        _workerCount = workers;
        _logger = new Logger(new LoggerOptions { Sinks = [sink ?? _log] });
        LoadScript load = (in AssetLoadContext context) =>
        {
            int number = Number(context.Id.ToString());
            _gates.GetValueOrDefault(number)?.Hold();
            return _scripts.GetValueOrDefault(number)?.Invoke(in context);
        };
        _heroes = new TestLoader("hero")
        {
            TraitsToGive = traits,
            OnRelease = (hero, _) => _onRelease?.Invoke(Number(hero.Name)),
            OnLoad = load,
        };
        PackEntry[] entries =
        [
            .. assets.Split(' ').Select(asset => asset.Split('=').Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray()).Select(asset =>
                Entry(asset[0], streams?.Contains(asset[0]) == true ? "strm" : "hero") with { Content = new byte[asset[1]], Compression = compression }),
        ];
        _pack = AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack").Value;
        _created = AssetDatabase.Create(new() { Logger = _logger, WorkerCount = workers, MaxInFlightBytes = max }).Value;
        _created.RegisterLoader(_heroes);
        _created.RegisterLoader(new TestLoader("strm") { TraitsToGive = new() { Content = AssetContentMode.Stream }, OnLoad = load });
        _created.MountPack(_pack).ThrowIfFailed();
    }

    private AssetHandle<Hero> Load(int number, AssetPriority priority = AssetPriority.Normal) => Database.Load<Hero>(Id(number), priority).Value;

    private void ProcessUntil(Func<bool> condition) => LoadGate.WaitUntil(condition, Database.ProcessCompletions);

    // Until every worker sleeps that isn't held.
    private void WaitUntilIdle(int held = 0) => LoadGate.WaitUntil(() => Workers.IdleCount == _workerCount - held);

    private List<int> Calls()
    {
        lock (_heroes.Calls)
        {
            return [.. _heroes.Calls.Select(call => Number(call.Id.ToString()))];
        }
    }
}
