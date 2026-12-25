using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Loading on worker threads (docs/design/assets.md section 5). A loader that is held on a gate shows what happens
/// meanwhile. A single worker takes one load after the other, so once it holds the second, the first has arrived. Graphs are
/// written as in <see cref="DependencyWalkTests"/>.
/// </summary>
public sealed class WorkerTests : IDisposable
{
    private const string WorkerName = "BrutalEngine.Assets.Worker ";

    private readonly LoadGate _gate = new();
    private readonly LoadGate _second = new();
    private readonly HashSet<int> _held = [];
    private readonly HashSet<int> _heldLater = [];
    private readonly HashSet<int> _failing = [];
    private readonly HashSet<int> _throwing = [];
    private readonly FullSink _sink = new();
    private TestLoader _heroes = new("hero");
    private Logger _logger = new(new LoggerOptions { Sinks = [] });
    private TrackingStream? _stream;
    private AssetPack? _pack;
    private AssetDatabase? _created;

    private AssetDatabase Database => _created!;

    // The gates first: a loader that is still held would keep Dispose waiting.
    public void Dispose()
    {
        _gate.Open();
        _second.Open();
        _created?.Dispose();
        _pack?.Dispose();
        _logger.Dispose();
        _gate.Dispose();
        _second.Dispose();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public void Workers_RunLoaders(int count)
    {
        Create("1: 2: 3: 4: 5: 6: 7: 8: 9: 10:", count);
        _held.UnionWith(Enumerable.Range(1, 10));
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 10).Select(number => Load(number))];

        Database.ProcessCompletions();
        _gate.WaitUntilHeld(count);

        // Each thread holds one, and there is no other that could take the rest.
        Assert.Equal(count, _heroes.Calls.Count);
        Assert.Equal(Enumerable.Range(0, count).Select(i => WorkerName + i), _heroes.Threads.Select(thread => thread.Name).Order());
        Assert.All(_heroes.Threads, thread => Assert.True(thread.IsBackground));

        _gate.Open();
        ProcessUntil(() => heroes.All(hero => Database.GetState(hero) == AssetState.Loaded));
        Assert.Equal(10, _heroes.Calls.Count);
        Assert.All(_heroes.Threads, thread => Assert.StartsWith(WorkerName, thread.Name));
        Assert.All(heroes, hero => Assert.Equal(Database.GetId(hero).ToString(), Database.Get(hero).Name));
    }

    [Fact]
    public void HeldLoader_DoesNotBlockTheOwner()
    {
        Create("1: 2:", workers: 2);
        _held.Add(1);
        (AssetHandle<Hero> held, AssetHandle<Hero> other) = (Load(1), Load(2));

        ProcessUntil(() => Database.GetState(other) == AssetState.Loaded);
        _gate.WaitUntilHeld();

        Assert.Equal(AssetState.Loading, Database.GetState(held));
        _gate.Open();
        ProcessUntil(() => Database.GetState(held) == AssetState.Loaded);
    }

    [Fact]
    public void OwnerThreadLoader_RunsOnTheOwner()
    {
        Create("1: 2:", loader: new TestLoader("hero") { TraitsToGive = new() { Thread = AssetLoadThread.OwnerThread } }, content: true);
        List<string?> readers = [];
        _stream!.BeforeRead = (_, _) => readers.Add(Thread.CurrentThread.Name);
        AssetHandle<Hero> hero = Load(1);
        bool processes = false;
        _heroes.OnCall = () => Assert.True(processes);

        LoadGate.WaitUntil(() => Database.GetState(hero) == AssetState.Loaded, () =>
        {
            processes = true;
            Database.ProcessCompletions();
            processes = false;
        });

        Assert.Same(Thread.CurrentThread, Assert.Single(_heroes.Threads));
        Assert.Equal("01", Assert.Single(_heroes.Calls).Data);
        Assert.NotEmpty(readers);
        Assert.All(readers, name => Assert.Equal(WorkerName + "0", name));
    }

    [Fact]
    public void QueuedRequests_RunByPriority()
    {
        Create("1: 2: 3: 4: 5: 6: 7:");
        _held.Add(1);
        _ = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        _ = Load(2, AssetPriority.Low);
        _ = Load(3);
        _ = Load(4, AssetPriority.High);
        _ = Load(5);
        Database.ProcessCompletions();
        _ = Load(6, AssetPriority.High);
        AssetHandle<Hero> last = Load(7, AssetPriority.Low);

        // A second load of asset 2 raises it, and its first one came before those of 4 and 6.
        _ = Load(2, AssetPriority.High);
        Database.ProcessCompletions();

        _gate.Open();
        ProcessUntil(() => Database.GetState(last) == AssetState.Loaded);

        Assert.Equal([1, 2, 4, 6, 3, 5, 7], Calls());
    }

    // Asset 3 is loaded for 2, at High, so it overtakes 6, which was handed over before. When it has arrived, the worker
    // holds 5, and 2 can run. Its second load doesn't change its priority.
    [Fact]
    public void Dependencies_HaveThePriorityOfTheRequest()
    {
        Create("1: 2:3 3: 4: 5: 6:");
        _held.Add(1);
        _heldLater.Add(5);
        _ = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        _ = Load(6);
        Database.ProcessCompletions();
        AssetHandle<Hero> hero = Load(2, AssetPriority.High);
        _ = Load(5, AssetPriority.Low);
        Database.ProcessCompletions();
        Assert.Equal(hero, Load(2, AssetPriority.Low));

        _gate.Open();
        _second.WaitUntilHeld();
        AssetHandle<Hero> last = Load(4);
        Database.ProcessCompletions();
        _second.Open();
        ProcessUntil(() => Database.GetState(last) == AssetState.Loaded);

        Assert.Equal([1, 3, 6, 5, 2, 4], Calls());
    }

    // Asset 2 waits for 3 when it is raised. When it can run, the worker holds 4, and 5 waits for the worker.
    [Fact]
    public void RaisedWhileItWaits_RunsSooner()
    {
        Create("1: 2:3 3: 4: 5:");
        _held.Add(1);
        _heldLater.Add(4);
        _ = Load(1);
        AssetHandle<Hero> hero = Load(2, AssetPriority.Low);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        _ = Load(4);
        AssetHandle<Hero> last = Load(5);
        Database.ProcessCompletions();

        Assert.Equal(hero, Load(2, AssetPriority.High));
        Database.ProcessCompletions();
        _gate.Open();
        _second.WaitUntilHeld();
        Database.ProcessCompletions();
        _second.Open();
        ProcessUntil(() => Database.GetState(last) == AssetState.Loaded);

        Assert.Equal([1, 3, 4, 2, 5], Calls());
    }

    // The worker holds asset 1, which is asked for itself or for asset 2.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void LoadNow_WaitsForStartedRequests(int number)
    {
        Create("1: 2:1");
        _held.Add(1);
        AssetHandle<Hero> started = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Thread opener = _gate.OpenOnceThisThreadWaits();

        AssetHandle<Hero> hero = Database.LoadNow<Hero>(Id(number)).Value;

        opener.Join();
        Assert.Equal((AssetState.Loaded, AssetState.Loaded), (Database.GetState(started), Database.GetState(hero)));
        Assert.Equal(Enumerable.Range(1, number), Calls());
        Assert.Equal(WorkerName + "0", _heroes.Threads[0].Name);
        Assert.Equal(2, Database.GetReferenceCount(started));
        Database.ProcessCompletions();
        Assert.Equal(number, _heroes.Calls.Count);
    }

    [Fact]
    public void LoadNow_TakesQueuedOnes()
    {
        Create("1:2,3 2: 3:4 4: 9:");
        _held.Add(9);
        AssetHandle<Hero> held = Load(9, AssetPriority.High);
        AssetHandle<Hero> queued = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();

        // The worker has 2 and 4 in its queue, and 3 and 1 wait for them.
        Assert.Equal(queued, Database.LoadNow<Hero>(Id(1)).Value);

        Assert.Equal([9, 2, 4, 3, 1], Calls());
        Assert.All(_heroes.Threads.Skip(1), thread => Assert.Same(Thread.CurrentThread, thread));
        Assert.Equal((AssetState.Loading, 2), (Database.GetState(held), Database.GetReferenceCount(queued)));
        _gate.Open();
        ProcessUntil(() => Database.GetState(held) == AssetState.Loaded);
        Assert.Equal(5, _heroes.Calls.Count);
        Assert.Equal([2, 1, 1, 1], Enumerable.Range(1, 4).Select(number => Record(number).References));
    }

    // When the worker holds 3, assets 5 and 2 have arrived, and 4 is still queued. Asset 6 waits for 2.
    [Fact]
    public void LoadNow_LeavesOtherResults()
    {
        Create("1:2,3,4 2: 3: 4: 5: 6:2");
        _held.Add(3);
        AssetHandle<Hero> other = Load(5);
        foreach (int number in (int[])[2, 3, 4])
        {
            _ = Load(number);
        }

        AssetHandle<Hero> waiting = Load(6, AssetPriority.Low);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Thread opener = _gate.OpenOnceThisThreadWaits();

        AssetHandle<Hero> hero = Database.LoadNow<Hero>(Id(1)).Value;

        opener.Join();
        Assert.Equal(AssetState.Loaded, Database.GetState(hero));
        Assert.Equal(AssetState.Loading, Database.GetState(other));

        // What waited for an asset that this loaded is handed over at once.
        LoadGate.WaitUntil(() => _heroes.CallCount == 6);
        Assert.Equal(AssetState.Loading, Database.GetState(waiting));
        ProcessUntil(() => Database.GetState(waiting) == AssetState.Loaded);
        Assert.Equal(AssetState.Loaded, Database.GetState(other));
        Assert.Equal([1, 2, 3, 4, 5, 6], Calls().Order());
        Assert.Equal([5, 2, 3], Calls().Take(3));
        Assert.Same(Thread.CurrentThread, _heroes.Threads[Calls().ToList().IndexOf(1)]);
    }

    // Its bytes have arrived, and its loader, which runs on the owner thread, wouldn't be called for an asset without references.
    [Fact]
    public void LoadNow_OfOneReleasedOnItsWay_LoadsIt()
    {
        Create("1:", loader: new TestLoader("hero") { TraitsToGive = new() { Thread = AssetLoadThread.OwnerThread } });
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 1);
        Database.Release(hero);

        Assert.Equal(hero, Database.LoadNow<Hero>(Id(1)).Value);

        Assert.Equal((AssetState.Loaded, 1), (Database.GetState(hero), Database.GetReferenceCount(hero)));
    }

    [Fact]
    public void ReleasedInFlight_ObjectIsReleasedOnce()
    {
        List<Thread> releasing = [];
        Create("1: 2:", loader: new TestLoader("hero") { OnRelease = (_, _) => releasing.Add(Thread.CurrentThread) });
        _held.Add(1);
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();

        Database.Release(hero);
        Database.ProcessCompletions();
        Database.ProcessCompletions();

        // The asset is gone, but the worker still has its load.
        Assert.Throws<StaleHandleException>(() => Database.GetState(hero));
        Assert.Equal(1, Database.CancelledCount);
        Assert.Empty(_heroes.Released);
        Assert.Equal(
            $"Pack game.bepack can't be unmounted, because its asset {Id(1)} has no references left, but a worker may still have it: call ProcessCompletions until it is unloaded.",
            Assert.Throws<InvalidOperationException>(() => Database.UnmountPack(_pack!)).Message);

        _gate.Open();
        ProcessUntil(() => Database.CancelledCount == 0);

        Assert.Equal((Assert.Single(_heroes.Loaded), AssetReleaseReason.Unloaded), Assert.Single(_heroes.Released));
        Assert.Same(Thread.CurrentThread, Assert.Single(releasing));
        Assert.Throws<StaleHandleException>(() => Database.GetState(hero));
        Database.UnmountPack(_pack!);
    }

    // Before the call that would unload it, a load brings the asset back. After it, the load is a new one, which the only worker
    // comes to once it has ended the old one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadedAgainInFlight_IsRevivedUntilTheSafePoint(bool processes)
    {
        Create("1:");
        _held.Add(1);
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Database.Release(hero);
        if (processes)
        {
            Database.ProcessCompletions();
        }

        AssetHandle<Hero> again = Load(1);
        Assert.Equal(!processes, again == hero);
        Database.ProcessCompletions();
        _gate.Open();
        ProcessUntil(() => Database.GetState(again) == AssetState.Loaded);
        Database.ProcessCompletions();

        Assert.Equal(processes ? 2 : 1, _heroes.Calls.Count);
        Assert.Same(_heroes.Loaded[^1], Database.Get(again));
        Assert.Equal(processes ? [(_heroes.Loaded[0], AssetReleaseReason.Unloaded)] : [], _heroes.Released);
        Assert.All(_heroes.Released, released => Assert.Same(_heroes.Loaded[0], released.Asset));
        Assert.Equal(1, Database.GetReferenceCount(again));
    }

    // Asset 1 is behind the one that the worker holds, or its loader runs on the owner thread and its bytes have arrived.
    [Theory]
    [InlineData(AssetLoadThread.Worker)]
    [InlineData(AssetLoadThread.OwnerThread)]
    public void ReleasedBeforeItsLoader_IsNotLoaded(AssetLoadThread thread)
    {
        Create("1: 2:", loader: new TestLoader("hero") { TraitsToGive = new() { Thread = thread } }, content: true);
        List<long> reads = [];
        bool owner = thread == AssetLoadThread.OwnerThread;
        _stream!.BeforeRead = (_, _) =>
        {
            reads.Add(reads.Count);
            if (owner ? reads.Count == 2 : reads.Count == 1)
            {
                _gate.Hold();
            }
        };
        AssetHandle<Hero>[] heroes = owner ? [Load(1), Load(2)] : [Load(2), Load(1)];
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        AssetHandle<Hero> released = heroes[owner ? 0 : 1];

        Database.Release(released);
        Database.ProcessCompletions();

        Assert.False(Database.TryGetRecord(Id(1), out _));
        _gate.Open();
        ProcessUntil(() => Database.GetState(heroes[owner ? 1 : 0]) == AssetState.Loaded);
        Assert.Equal([2], Calls());
        Assert.Equal(owner ? 2 : 1, reads.Count);
        Assert.Empty(_heroes.Released);
    }

    // Asset 1 waits for 2, which is held, and holds 3, which nothing else uses. Then 1 is released, and the call that takes
    // the result of 2 drops it. That call unloads 5 before 1, so the release of 5 sees whether 1 was handed over.
    [Fact]
    public void WaitingAsset_HoldsItsDependencies()
    {
        bool? handedOver = null;
        Create("1:2,3 2: 3: 4: 5:", loader: new TestLoader("hero") { OnRelease = (_, _) => handedOver ??= Record(1).Load is not null });
        AssetHandle<Hero> before = Database.LoadNow<Hero>(Id(5)).Value;
        Database.Release(Database.LoadNow<Hero>(Id(3)).Value);
        _held.Add(2);
        _heldLater.Add(4);
        AssetHandle<Hero> waiting = Load(1);
        AssetHandle<Hero> last = Load(4);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Database.ProcessCompletions();

        Assert.Equal([1, 1, 1], Enumerable.Range(1, 3).Select(number => Record(number).References));
        Assert.Empty(_heroes.Released);
        Assert.Throws<InvalidOperationException>(() => Database.UnmountPack(_pack!));

        _gate.Open();
        _second.WaitUntilHeld();
        Database.Release(before);
        Database.Release(waiting);
        Database.ProcessCompletions();

        Assert.False(handedOver);
        Assert.Equal([5, 3, 2, 4], Calls());
        Assert.Equal([5, 2, 3], _heroes.Released.Select(released => Number(released.Asset.Name)));
        Assert.All([1, 2, 3], number => Assert.False(Database.TryGetRecord(Id(number), out _)));
        _second.Open();
        ProcessUntil(() => Database.GetState(last) == AssetState.Loaded);
        Assert.Equal(4, _heroes.Calls.Count);
    }

    // It is released while it waits, and loaded again: first while it still has to wait, and then when LoadNow has loaded what
    // it waited for.
    [Fact]
    public void WaitingAsset_RevivedWhenItCouldRun_Loads()
    {
        Create("1:2 2: 9:");
        _held.Add(9);
        _ = Load(9, AssetPriority.High);
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Database.Release(hero);
        Assert.Equal(hero, Load(1));
        Database.ProcessCompletions();
        Database.Release(hero);
        _ = Database.LoadNow<Hero>(Id(2)).Value;

        Assert.Equal(hero, Load(1));
        Database.ProcessCompletions();
        _gate.Open();
        ProcessUntil(() => Database.GetState(hero) == AssetState.Loaded);

        Assert.Equal([9, 2, 1], Calls());
        Assert.Equal((1, 2), (Record(1).References, Record(2).References));
    }

    // Asset 2 is released when it could run: LoadNow has loaded the asset it waited for, or its bytes have arrived for a loader
    // on the owner thread. Nothing hands it over then, and asset 1 needs it before it is dropped.
    [Theory]
    [InlineData(AssetLoadThread.Worker)]
    [InlineData(AssetLoadThread.OwnerThread)]
    public void ReleasedWhenItCouldRun_LoadsForAnother(AssetLoadThread thread)
    {
        Create("1:2 2:3 3: 9:", loader: new TestLoader("hero") { TraitsToGive = new() { Thread = thread } });
        bool owner = thread == AssetLoadThread.OwnerThread;
        if (owner)
        {
            _ = Database.LoadNow<Hero>(Id(3)).Value;
        }
        else
        {
            _held.Add(9);
            _ = Load(9, AssetPriority.High);
        }

        AssetHandle<Hero> released = Load(2);
        Database.ProcessCompletions();
        LoadGate.WaitUntil(() => owner ? Database.Workers!.ArrivedCount == 1 : _heroes.CallCount == 1);
        Database.Release(released);
        _ = Database.LoadNow<Hero>(Id(3)).Value;

        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.Open();
        ProcessUntil(() => Database.GetState(hero) == AssetState.Loaded);

        Assert.Equal(owner ? [3, 2, 1] : [9, 3, 2, 1], Calls());
        Assert.Equal((1, 1), (Record(1).References, Record(2).References));
    }

    // Asset 4 can't get another reference, so the lookup of asset 1 throws after 3 and 2 were looked up.
    [Fact]
    public void LookupThrows_HandsNothingOver()
    {
        Create("1:2,4 2:3 3: 4: 5:");
        _ = Database.LoadNow<Hero>(Id(4)).Value;
        AssetHandle<Hero>[] heroes = [Load(1), Load(5)];
        Record(4).References = int.MaxValue;

        Assert.Throws<InvalidOperationException>(Database.ProcessCompletions);
        Assert.Equal((0, 0), (Record(2).References, Record(3).References));
        ProcessUntil(() => Database.GetState(heroes[1]) == AssetState.Loaded);

        Assert.Equal(AssetState.Failed, Database.GetState(heroes[0]));
        Assert.Equal([4, 5], Calls());
        Assert.All([2, 3], number => Assert.False(Database.TryGetRecord(Id(number), out _)));
        Record(4).References = 1;
    }

    // Asset 3 is looked up for 2, so it can run when the turn of its own request comes. The lookup of 4 throws, because 5 can't
    // get another reference, so this call hands nothing over. Asset 3 would be, if its request went ahead of the others.
    [Fact]
    public void LookedUpRequest_KeepsItsTurn()
    {
        Create("2:3 3: 4:5 5:");
        _ = Database.LoadNow<Hero>(Id(5)).Value;
        _ = Load(2, AssetPriority.High);
        _ = Load(3, AssetPriority.Low);
        _ = Load(4, AssetPriority.Low);
        Record(5).References = int.MaxValue;

        Assert.Throws<InvalidOperationException>(Database.ProcessCompletions);

        Assert.True(Record(3).IsLookedUp);
        Assert.Null(Record(3).Load);
        Record(5).References = 1;
    }

    // The loader of asset 1 runs inside the call, and goes on only when the bytes of 2 have arrived too.
    [Fact]
    public void ResultThatArrivesDuringACall_WaitsForTheNext()
    {
        Create("1: 2:", loader: new TestLoader("hero") { TraitsToGive = new() { Thread = AssetLoadThread.OwnerThread } }, content: true);
        int reads = 0;
        _stream!.BeforeRead = (_, _) =>
        {
            if (++reads == 2)
            {
                _gate.Hold();
            }
        };
        AssetHandle<Hero>[] heroes = [Load(1), Load(2)];
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        _heroes.OnCall = () =>
        {
            _gate.Open();
            LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 1);
        };

        Database.ProcessCompletions();

        _heroes.OnCall = null;
        Assert.Equal([AssetState.Loaded, AssetState.Loading], heroes.Select(Database.GetState));
        Database.ProcessCompletions();
        Assert.Equal(AssetState.Loaded, Database.GetState(heroes[1]));
    }

    // Asset 3 fails first and then 2. When the worker holds 4, both results have arrived.
    [Fact]
    public void FailedDependencies_TheLowestIdIsNamed()
    {
        Create("1:2,3 2: 3: 4: 5:1");
        _held.Add(4);
        _failing.UnionWith([2, 3]);
        _ = Load(3, AssetPriority.High);
        AssetHandle<Hero>[] waiting = [Load(1), Load(5)];
        _ = Load(4, AssetPriority.Low);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Assert.Equal([AssetState.Loading, AssetState.Loading], waiting.Select(Database.GetState));

        Database.ProcessCompletions();

        Assert.Equal([3, 2, 4], Calls());
        Assert.Equal(
            [Text("dependency {2} failed: no disk"), Text("dependency {1} failed: dependency {2} failed: no disk")],
            waiting.Select(hero => Database.GetError(hero).Message));
    }

    [Fact]
    public void ThrowingLoader_WorkerLivesOn()
    {
        Create("1: 2:");
        _throwing.Add(1);
        AssetHandle<Hero>[] heroes = [Load(1), Load(2)];

        ProcessUntil(() => Database.GetState(heroes[1]) == AssetState.Loaded);

        Assert.Equal(ErrorKind.Unspecified, Database.GetError(heroes[0]).Kind);
        Assert.Contains("threw: not ready", Database.GetError(heroes[0]).Message, StringComparison.Ordinal);
        Assert.Equal([WorkerName + "0", WorkerName + "0"], _heroes.Threads.Select(thread => thread.Name));
    }

    // Asset 1 throws on the worker, and asset 3 waits for it. The owner takes the result in a call of its own.
    [Theory]
    [InlineData("the stream of the pack", "ProcessCompletions")]
    [InlineData("the stream of the pack", "LoadNow")]
    [InlineData("the log", "ProcessCompletions")]
    [InlineData("the log", "LoadNow")]
    [InlineData("the log", "ProcessCompletions, released")]
    [InlineData("the log, and no failure can be made", "ProcessCompletions")]
    [InlineData("the log, and no failure can be made", "LoadNow")]
    public void ExceptionOnAWorker_ReachesTheOwner(string cause, string call)
    {
        LogTo(_sink);
        Create("1: 2: 3:1", content: true);
        NotSupportedException unread = new("no reads today");
        bool reads = cause != "the stream of the pack";
        bool unmade = cause == "the log, and no failure can be made";
        bool released = call == "ProcessCompletions, released";
        _stream!.BeforeRead = reads ? null : (_, _) => throw unread;
        _throwing.Add(1);
        AssetHandle<Hero>[] heroes = released ? [Load(1)] : [Load(1), Load(3)];
        Database.ProcessCompletions();
        LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 1);
        _stream.BeforeRead = null;
        AssetHandle<Hero> next = Load(2);
        if (released)
        {
            Database.Release(heroes[0]);
        }

        Database.BeforeFailure = unmade ? () => throw new TimeoutException("memory is still out") : null;
        Exception? thrown = Xunit.Record.Exception(
            call == "LoadNow" ? () => Database.LoadNow<Hero>(Id(1)).ToResult().ThrowIfFailed() : Database.ProcessCompletions);
        Database.BeforeFailure = null;

        Assert.Same(reads ? Assert.Single(_sink.Thrown) : unread, thrown);
        Assert.All(heroes, hero => Assert.Equal(AssetState.Failed, Database.GetState(hero)));
        Assert.Contains(
            unmade ? "couldn't be made" : $"loading it threw: {thrown!.Message}", Database.GetError(heroes[0]).Message, StringComparison.Ordinal);

        // The same worker goes on, and the next call with what the first one left.
        ProcessUntil(() => Database.GetState(next) == AssetState.Loaded);
        Assert.Equal(WorkerName + "0", _heroes.Threads[^1].Name);
        Assert.Equal(!released, Database.TryGetRecord(Id(1), out _));
    }

    // Whoever sees the exception in the game's log has to find the stream that threw it, not the database.
    [Theory]
    [InlineData(0, "ProcessCompletions")]
    [InlineData(0, "LoadNow")]
    [InlineData(1, "ProcessCompletions")]
    [InlineData(1, "LoadNow")]
    public void ExceptionOfTheStream_KeepsItsStack(int workers, string call)
    {
        Create("1:", workers, content: true);
        NotSupportedException unread = new("no reads today");
        _stream!.BeforeRead = (_, _) => ThrowInTheStream(unread);
        _ = Load(1);
        if (workers > 0)
        {
            Database.ProcessCompletions();
            LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 1);
        }

        Exception? thrown = Xunit.Record.Exception(
            call == "LoadNow" ? () => Database.LoadNow<Hero>(Id(1)).ToResult().ThrowIfFailed() : Database.ProcessCompletions);

        Assert.Same(unread, thrown);
        Assert.Contains(nameof(ThrowInTheStream), thrown!.StackTrace, StringComparison.Ordinal);
    }

    // Asset 1 depends on 2, which is loaded. The worker holds 1, assets 5 and 4 have arrived, 5 with an exception of the log,
    // and 3 is queued.
    [Fact]
    public void Dispose_WaitsForTheHeldLoader()
    {
        LogTo(_sink);
        Create("1:2 2: 3: 4: 5:");
        _ = Database.LoadNow<Hero>(Id(2)).Value;
        _held.Add(1);
        _throwing.Add(5);
        _ = Load(5, AssetPriority.High);
        _ = Load(4, AssetPriority.High);
        _ = Load(1);
        _ = Load(3);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Thread worker = _heroes.Threads[^1];
        Thread opener = _gate.OpenOnceThisThreadWaits();

        Database.Dispose();

        opener.Join();
        Assert.False(worker.IsAlive);
        Assert.Single(_sink.Thrown);
        Assert.Equal([2, 5, 4, 1], Calls());
        Assert.Equal([1, 4, 2], _heroes.Released.Select(released => Number(released.Asset.Name)));
        Assert.All(_heroes.Released, released => Assert.Equal(AssetReleaseReason.DatabaseDisposed, released.Reason));
    }

    // Checks at every load that the asset has no other object, except from a cancelled load, and at every release that no object
    // is left that was given this one. Assets depend on higher ones. Some loaders fail, some throw, and some take their time.
    [Fact]
    public void Stress_EveryObjectReleasedOnce()
    {
        const int Count = 2_000;

        // Assets above Count, which nothing depends on. Their loaders return only once they are cancelled.
        const int Held = 10;
        Random random = new(840);
        int[][] graph =
        [
            [],
            .. Enumerable.Range(1, Count).Select(number => Enumerable.Range(0, random.Next(4))
                .Select(_ => (number * 2) + random.Next(50)).Where(dependency => dependency <= Count).Distinct().Order().ToArray()),
            .. Enumerable.Repeat<int[]>([], Held),
        ];
        var objects = new ConcurrentDictionary<Hero, StressObject>(ReferenceEqualityComparer.Instance);
        var latest = new StressObject?[Count + Held + 1];
        ConcurrentQueue<string> problems = [];
        int step = 0;
        bool ownerWaits = false;
        TestLoader loader = new("hero")
        {
            OnRelease = (hero, _) =>
            {
                if (!objects.TryRemove(hero, out StressObject? released) || Volatile.Read(ref released.Users) != 0)
                {
                    problems.Enqueue($"{hero.Name} is released twice, or with {released?.Users} users");
                    return;
                }

                Volatile.Write(ref released.IsReleased, true);
                Array.ForEach(released.MadeFrom, dependency => Interlocked.Decrement(ref dependency.Users));
            },
        };
        Create(string.Join(' ', Enumerable.Range(1, Count + Held).Select(number => $"{number}:{string.Join(',', graph[number])}")), workers: 8, loader: loader);
        _failing.UnionWith(Enumerable.Range(1, Count).Where(number => number % 97 == 0));
        _throwing.UnionWith(Enumerable.Range(1, Count).Where(number => number % 89 == 0));
        LoadScript script = loader.OnLoad!;
        loader.OnLoad = (in AssetLoadContext context) =>
        {
            int number = Number(context.Id.ToString());
            CancellationToken token = context.CancellationToken;
            if (number > Count || number % 7 == 0)
            {
                // Until the owner cancels this, or for one that isn't held, waits for it or has gone some steps further.
                int start = Volatile.Read(ref step);
                Assert.True(SpinWait.SpinUntil(
                    () => token.IsCancellationRequested || (number <= Count && (Volatile.Read(ref ownerWaits) || Volatile.Read(ref step) - start > 60)),
                    TimeSpan.FromSeconds(60)));
                if (number % 2 == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
            }

            if (script(in context) is Result<Hero> failed)
            {
                return failed;
            }

            var madeFrom = new StressObject[context.Dependencies.Length];
            for (int i = 0; i < madeFrom.Length; i++)
            {
                if (!objects.TryGetValue(context.GetDependency<Hero>(context.Dependencies[i]), out StressObject? dependency))
                {
                    problems.Enqueue($"{number} is given an object of {context.Dependencies[i]} that is released");
                    return new EngineError(ErrorKind.Unspecified, "a released dependency");
                }

                madeFrom[i] = dependency;
                Interlocked.Increment(ref dependency.Users);
            }

            Hero hero = new(context.Name);
            StressObject made = new(madeFrom, token);
            objects[hero] = made;

            // Its own token last: a later load of the asset, which can have come first here, starts only once this one is cancelled.
            StressObject? before = Interlocked.Exchange(ref latest[number], made);
            if (before is not null && !Volatile.Read(ref before.IsReleased) && !before.Token.IsCancellationRequested && !token.IsCancellationRequested)
            {
                problems.Enqueue($"{number} is loaded twice");
            }

            lock (loader.Calls)
            {
                loader.Loaded.Add(hero);
            }

            return hero;
        };

        List<AssetHandle<Hero>> heroes = [];
        for (int i = 0; i < 20_000; i++)
        {
            Volatile.Write(ref step, i);
            if (i % 100 == 0)
            {
                CancelOne(Count + 1 + (i / 100 % Held));
            }

            int number = random.Next(1, Count + 1);
            switch (random.Next(20))
            {
                case 0:
                    Database.ProcessCompletions();
                    break;

                case 1:
                    Volatile.Write(ref ownerWaits, true);
                    if (Database.LoadNow<Hero>(Id(number)).TryGetValue(out AssetHandle<Hero> hero))
                    {
                        heroes.Add(hero);
                    }

                    Volatile.Write(ref ownerWaits, false);
                    break;

                case < 11:
                    heroes.Add(Load(number, (AssetPriority)random.Next(-1, 2)));
                    break;

                case var _ when heroes.Count > 0:
                    int at = random.Next(heroes.Count);
                    Database.Release(heroes[at]);
                    heroes[at] = heroes[^1];
                    heroes.RemoveAt(heroes.Count - 1);
                    break;
            }
        }

        // Of these, the workers have what depends on nothing, or have brought it back. Some come back only when Dispose cancels them.
        for (int number = 1; number <= Count; number++)
        {
            _ = Load(number);
        }

        Database.ProcessCompletions();
        Database.Dispose();

        Assert.Empty(problems);
        Assert.Equal(loader.Loaded.Count, loader.Released.Count);
        Assert.True(loader.Released.Select(released => released.Asset).ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(loader.Loaded));
        Assert.Empty(objects);
        Assert.All((AssetReleaseReason[])[AssetReleaseReason.Unloaded, AssetReleaseReason.DatabaseDisposed], reason => Assert.True(loader.Released.Count(released => released.Reason == reason) > 100));

        // However slow the workers are: it waits until one of them has the load, while the other loaders don't take their time.
        void CancelOne(int number)
        {
            AssetHandle<Hero> held = Load(number, AssetPriority.High);
            Database.ProcessCompletions();
            Assert.True(Database.TryGetRecord(Id(number), out Internal.AssetRecord? record));
            Internal.AssetLoad load = record.Load!;
            Volatile.Write(ref ownerWaits, true);
            LoadGate.WaitUntil(() => load.Stage == Internal.AssetLoadStage.Started);
            Volatile.Write(ref ownerWaits, false);

            Database.Release(held);
            Database.ProcessCompletions();
            Assert.True(load.IsCancelled);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_000)]
    public void IdleFrames_DoNotAllocate(int waiting)
    {
        const int Rounds = 1_000;
        Create(string.Join(' ', Enumerable.Range(2, 1_000).Select(number => number + ":1").Prepend("1:")));
        _held.Add(1);
        AssetHandle<Hero>[] heroes = [Load(1), .. Enumerable.Range(2, waiting).Select(number => Load(number))];
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Process(Rounds);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Process(Rounds);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.All(heroes, hero => Assert.Equal(AssetState.Loading, Database.GetState(hero)));
        Assert.Single(_heroes.Calls);

        void Process(int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                Database.ProcessCompletions();
            }
        }
    }

    private static int Number(string id) => int.Parse(id[^12..], CultureInfo.InvariantCulture);

    // An object of the stress test: those it was made from, the token of its load, and how many were made from it.
    private sealed class StressObject(StressObject[] madeFrom, CancellationToken token)
    {
        public int Users;
        public bool IsReleased;

        public StressObject[] MadeFrom { get; } = madeFrom;

        public CancellationToken Token { get; } = token;
    }

    // A row looks for this method in a stack, and an inlined one has no line there.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInTheStream(Exception exception) => throw exception;

    private void LogTo(ILogSink sink)
    {
        _logger.Dispose();
        _logger = new Logger(new LoggerOptions { Sinks = [sink] });
    }

    private void Create(string assets, int workers = 1, TestLoader? loader = null, bool content = false)
    {
        _heroes = loader ?? _heroes;
        _heroes.OnLoad = (in AssetLoadContext context) =>
        {
            // Throws when a dependency isn't loaded, so an asset that is handed over too early fails.
            foreach (AssetId dependency in context.Dependencies)
            {
                _ = context.GetDependency<Hero>(dependency);
            }

            int number = Number(context.Id.ToString());
            (_held.Contains(number) ? _gate : _heldLater.Contains(number) ? _second : null)?.Hold();
            return _throwing.Contains(number) ? throw new TimeoutException("not ready") : _failing.Contains(number) ? new EngineError(ErrorKind.Io, "no disk") : null;
        };
        PackEntry[] entries = ReadPack(assets);
        _stream = new TrackingStream(PackWriter.Write([.. entries.Select(entry => entry with { Content = content ? [1] : [] })]));
        _pack = AssetPack.Open(_stream, "game.bepack").Value;
        _created = AssetDatabase.Create(new() { Logger = _logger, WorkerCount = workers }).Value;
        _created.RegisterLoader(_heroes);
        _created.MountPack(_pack).ThrowIfFailed();
    }

    private AssetHandle<Hero> Load(int number, AssetPriority priority = AssetPriority.Normal) => Database.Load<Hero>(Id(number), priority).Value;

    private void ProcessUntil(Func<bool> condition) => LoadGate.WaitUntil(condition, Database.ProcessCompletions);

    private IEnumerable<int> Calls() => _heroes.Calls.Select(call => Number(call.Id.ToString()));

    private AssetRecord Record(int number)
    {
        Assert.True(Database.TryGetRecord(Id(number), out AssetRecord? record));
        return record;
    }
}
