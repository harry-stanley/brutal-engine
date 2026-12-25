using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>The worker threads without a database. What a database does with them is in WorkerTests.</summary>
public sealed class AssetWorkersTests : IDisposable
{
    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly TestLoader _heroes = new("hero");
    private readonly AssetPack _pack = AssetPack.Open(new MemoryStream(PackWriter.Write(ReadPack("1: 2: 3: 4: 5:"))), "game.bepack").Value;

    public void Dispose()
    {
        _pack.Dispose();
        _logger.Dispose();
    }

    [Fact]
    public void ThreadThatCantStart_EndsTheOthers()
    {
        List<Thread> started = [];
        InsufficientMemoryException full = new();

        Exception? thrown = Record.Exception(() => new AssetWorkers(3, long.MaxValue, thread =>
        {
            if (started.Count == 2)
            {
                throw full;
            }

            thread.Start();
            started.Add(thread);
        }));

        Assert.Same(full, thrown);
        Assert.Equal(["BrutalEngine.Assets.Worker 0", "BrutalEngine.Assets.Worker 1"], started.Select(thread => thread.Name));
        Assert.All(started, thread => Assert.False(thread.IsAlive));
    }

    // The worker holds asset 1. Of the others, 2 is dropped, 3 is taken back, and 4 comes after 5.
    [Fact]
    public void Loads_ComeBackOnce()
    {
        using LoadGate gate = new();
        _heroes.OnLoad = (in AssetLoadContext context) =>
        {
            if (context.Id == Id(1))
            {
                gate.Hold();
            }

            return null;
        };
        AssetWorkers workers = new(1, long.MaxValue, thread => thread.Start());
        AssetLoad[] loads = [.. Enumerable.Range(0, 5).Select(Create)];
        workers.Post(loads[0], (0, 0, 0));
        gate.WaitUntilHeld();
        workers.Post(loads[1], (0, 1, 1));
        workers.Post(loads[2], (0, 2, 2));
        workers.Post(loads[3], (1, 3, 3));
        workers.Post(loads[4], (0, 4, 4));

        Assert.True(workers.TryDrop(loads[1]));
        Assert.True(workers.TakeBack(loads[2]));
        Assert.False(workers.TryDrop(loads[0]));
        Assert.Equal(0, workers.ArrivedCount);
        Assert.False(workers.TryTakeArrived(out _));

        // The worker has asset 1, so this waits for it.
        Thread opener = gate.OpenOnceThisThreadWaits();
        Assert.False(workers.TakeBack(loads[0]));
        opener.Join();
        Assert.Same(_heroes.Loaded[0], loads[0].Asset);

        // The one that arrived last can be taken out of the middle too, but not dropped: its object would be lost.
        LoadGate.WaitUntil(() => workers.ArrivedCount == 2);
        Assert.False(workers.TryDrop(loads[3]));
        Assert.False(workers.TakeBack(loads[3]));
        Assert.True(workers.TryTakeArrived(out AssetLoad? left));
        Assert.Same(loads[4], left);
        Assert.False(workers.TryTakeArrived(out _));

        workers.Stop();
        Assert.Equal([Id(1), Id(5), Id(4)], _heroes.Calls.Select(call => call.Id));
        Assert.All(loads, load => Assert.Equal(AssetLoadStage.Owned, load.Stage));
    }

    // The worker holds asset 1 meanwhile. Asset 5 comes last, so by then the worker has come to every entry of the others.
    [Fact]
    public void Raised_RunsOnceInItsNewTurn()
    {
        using LoadGate gate = new();
        _heroes.OnCall = () =>
        {
            if (_heroes.CallCount == 1)
            {
                gate.Hold();
            }
        };
        AssetWorkers workers = new(1, long.MaxValue, thread => thread.Start());
        AssetLoad[] loads = [.. Enumerable.Range(0, 5).Select(Create)];
        workers.Post(loads[0], (0, 0, 0));
        gate.WaitUntilHeld();
        workers.Post(loads[1], (1, 1, 1));
        workers.Post(loads[2], (2, 2, 2));
        workers.Post(loads[3], (2, 3, 3));
        workers.Post(loads[4], (2, 4, 4));

        // Asset 3 twice. Asset 4 is taken back then, and asset 1 has been started.
        workers.ReserveRaises(4);
        workers.Raise(loads[2], (1, 2, 2));
        workers.Raise(loads[2], (0, 2, 2));
        workers.Raise(loads[3], (0, 3, 3));
        Assert.True(workers.TakeBack(loads[3]));
        workers.Raise(loads[0], (0, -1, 0));
        Assert.Equal(AssetLoadStage.Started, loads[0].Stage);
        gate.Open();
        LoadGate.WaitUntil(() => workers.ArrivedCount == 4);

        workers.Stop();
        Assert.Equal([Id(1), Id(3), Id(2), Id(5)], _heroes.Calls.Select(call => call.Id));
        Assert.Equal(4, workers.ArrivedCount);
    }

    // One thread has the load, and the other sleeps for longer than the owner waits, so it is the first to be woken. The owner
    // is a thread of its own here, so that a wait without an end fails only this row.
    [Fact]
    public void TakeBack_WhileAnotherThreadSleeps_Returns()
    {
        using LoadGate gate = new();
        _heroes.OnCall = gate.Hold;
        List<Thread> threads = [];
        AssetWorkers workers = new(2, long.MaxValue, thread =>
        {
            threads.Add(thread);
            thread.Start();
        });
        LoadGate.WaitUntil(() => threads.TrueForAll(Waits));
        AssetLoad load = Create(0);
        workers.Post(load, (0, 0, 0));
        gate.WaitUntilHeld();
        bool? isUntouched = null;
        Thread owner = new(() => isUntouched = workers.TakeBack(load)) { IsBackground = true };
        owner.Start();
        LoadGate.WaitUntil(() => Waits(owner));

        gate.Open();
        try
        {
            LoadGate.WaitUntil(() => !owner.IsAlive);
        }
        finally
        {
            // Wakes all that wait, the owner too.
            workers.Stop();
        }

        Assert.False(isUntouched);
        Assert.Same(Assert.Single(_heroes.Loaded), load.Asset);

        static bool Waits(Thread thread) => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0;
    }

    // The worker holds asset 1, and asset 2 is queued.
    [Fact]
    public void Stop_WaitsForTheLoadThatHasStarted()
    {
        using LoadGate gate = new();
        _heroes.OnCall = gate.Hold;
        Thread? worker = null;
        AssetWorkers workers = new(1, long.MaxValue, thread =>
        {
            worker = thread;
            thread.Start();
        });
        AssetLoad[] loads = [Create(0), Create(1)];
        workers.Post(loads[0], (0, 0, 0));
        gate.WaitUntilHeld();
        workers.Post(loads[1], (0, 1, 1));
        Thread opener = gate.OpenOnceThisThreadWaits();

        workers.Stop();

        opener.Join();
        Assert.True(workers.TryTakeArrived(out AssetLoad? arrived));
        Assert.Same(loads[0], arrived);
        Assert.Same(Assert.Single(_heroes.Loaded), arrived.Asset);
        Assert.False(workers.TryTakeArrived(out _));
        Assert.False(worker!.IsAlive);
    }

    private AssetLoad Create(int index) =>
        new(_pack, index, new LoaderSlot<Hero>(_heroes, _heroes.Traits), new LoadedDependencies([]), _logger.CreateCategory("Assets"));
}
