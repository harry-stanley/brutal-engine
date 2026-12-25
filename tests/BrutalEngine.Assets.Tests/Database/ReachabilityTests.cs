using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Nothing keeps an object reachable once it is released, although the database, disposed or not, is still referenced. The
/// loader here only has weak references, unlike <see cref="TestLoader"/>.
/// </summary>
public sealed class ReachabilityTests : IDisposable
{
    private readonly LoadGate _gate = new();
    private readonly LoadGate _second = new();
    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly WeakLoader _heroes = new();
    private readonly AssetPack _pack = AssetPack.Open(new MemoryStream(PackWriter.Write(ReadPack("1:2 2: 3: 4:"))), "game.bepack").Value;
    private readonly AssetDatabase _database;

    public ReachabilityTests()
    {
        _database = AssetDatabase.Create(new() { Logger = _logger }).Value;
        _database.RegisterLoader(_heroes);
        _database.MountPack(_pack).ThrowIfFailed();
    }

    // The gates first: a loader that is still held would keep the database's Dispose waiting.
    public void Dispose()
    {
        _gate.Open();
        _second.Open();
        _database.Dispose();
        _pack.Dispose();
        _logger.Dispose();
        _gate.Dispose();
        _second.Dispose();
    }

    // The worker sleeps afterwards.
    [Fact]
    public void Unloaded_IsCollected()
    {
        AssetHandle<Hero> hero = LoadFirst();

        _database.Release(hero);
        _database.ProcessCompletions();

        AssertCollected(count: 2);
    }

    // Asset 2 waits behind 4 when it is raised. The worker holds 4 at the end, so it hasn't come to what is left of the first
    // turn of 2.
    [Fact]
    public void UnloadedAfterARaise_IsCollected()
    {
        _heroes.OnLoad = id => (id == Id(3) ? _gate : id == Id(4) ? _second : null)?.Hold();
        AssetHandle<Hero> first = _database.Load<Hero>(Id(3)).Value;
        _database.ProcessCompletions();
        _gate.WaitUntilHeld();
        AssetHandle<Hero> raised = _database.Load<Hero>(Id(2), AssetPriority.Low).Value;
        _ = _database.Load<Hero>(Id(4)).Value;
        _database.ProcessCompletions();
        _ = _database.Load<Hero>(Id(2), AssetPriority.High).Value;
        _database.ProcessCompletions();
        _gate.Open();
        _second.WaitUntilHeld();
        _database.ProcessCompletions();

        _database.Release(first);
        _database.Release(raised);
        _database.Release(raised);
        _database.ProcessCompletions();

        AssertCollected(count: 2);
    }

    // The worker holds 3 all the while, so it doesn't come to the turn of 2, which LoadNow took back.
    [Fact]
    public void UnloadedAfterLoadNowTookALoadBack_IsCollected()
    {
        _heroes.OnLoad = id => (id == Id(3) ? _gate : null)?.Hold();
        _ = _database.Load<Hero>(Id(3)).Value;
        _database.ProcessCompletions();
        _gate.WaitUntilHeld();
        AssetHandle<Hero> hero = _database.Load<Hero>(Id(2)).Value;
        _database.ProcessCompletions();
        Assert.Equal(hero, _database.LoadNow<Hero>(Id(2)).Value);

        _database.Release(hero);
        _database.Release(hero);
        _database.ProcessCompletions();

        AssertCollected(count: 1);
    }

    // The worker holds 3 all the while, so 1 is dropped unread. Its load was to be given the object of 2.
    [Fact]
    public void UnloadedWithADroppedLoad_IsCollected()
    {
        _heroes.OnLoad = id => (id == Id(3) ? _gate : null)?.Hold();
        AssetHandle<Hero> dependency = _database.LoadNow<Hero>(Id(2)).Value;
        _ = _database.Load<Hero>(Id(3)).Value;
        _database.ProcessCompletions();
        _gate.WaitUntilHeld();
        AssetHandle<Hero> dropped = _database.Load<Hero>(Id(1)).Value;
        _database.ProcessCompletions();

        _database.Release(dropped);
        _database.Release(dependency);
        _database.ProcessCompletions();

        AssertCollected(count: 1);
    }

    // Asset 1 is cancelled while the worker has it, and holds 2 until its result is taken: by a call, or by Dispose.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancelled_IsCollected(bool isDisposed)
    {
        _heroes.OnLoad = id => (id == Id(1) ? _gate : null)?.Hold();
        _database.Release(_database.LoadNow<Hero>(Id(2)).Value);
        AssetHandle<Hero> hero = _database.Load<Hero>(Id(1)).Value;
        _database.ProcessCompletions();
        _gate.WaitUntilHeld();
        _database.Release(hero);
        _database.ProcessCompletions();
        Assert.Equal((1, 0), (_database.CancelledCount, _heroes.Releases));

        if (isDisposed)
        {
            Thread opener = _gate.OpenOnceThisThreadWaits();
            _database.Dispose();
            opener.Join();
        }
        else
        {
            _gate.Open();
            LoadGate.WaitUntil(() => _database.CancelledCount == 0, _database.ProcessCompletions);
        }

        AssertCollected(count: 2);
    }

    [Fact]
    public void Disposed_IsCollected()
    {
        _ = LoadFirst();

        _database.Dispose();

        AssertCollected(count: 2);
    }

    // The worker is held with 3 until Dispose waits for it, so what LoadNow takes back is still in its queue at the end.
    [Fact]
    public void DisposedAfterLoadNowTookALoadBack_IsCollected()
    {
        _heroes.OnLoad = id => (id == Id(3) ? _gate : null)?.Hold();
        _ = _database.Load<Hero>(Id(3)).Value;
        _ = _database.Load<Hero>(Id(2)).Value;
        _database.ProcessCompletions();
        _gate.WaitUntilHeld();
        _ = _database.LoadNow<Hero>(Id(2)).Value;
        Thread opener = _gate.OpenOnceThisThreadWaits();

        _database.Dispose();

        opener.Join();
        AssertCollected(count: 2);
    }

    // Asset 1 comes from a source here. LoadNow takes its import back from a worker and looks it up once more, and the database is
    // disposed; or LoadNow makes its record itself, and it is unloaded.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SourceLoadedByLoadNow_IsCollected(bool isQueued)
    {
        using SourceRig rig = new();
        rig.AddImport("1", Id(1), "hero", new byte[1]);
        using AssetDatabase database = AssetDatabase.Create(rig.Options with { WorkerCount = 1 }).Value;
        database.RegisterLoader(_heroes);
        if (isQueued)
        {
            _ = database.Load<Hero>(Id(1)).Value;
            database.ProcessCompletions();
            _ = database.LoadNow<Hero>(Id(1)).Value;
            database.Dispose();
        }
        else
        {
            database.Release(database.LoadNow<Hero>(Id(1)).Value);
            database.ProcessCompletions();
        }

        AssertCollected(count: 1);
        GC.KeepAlive(database);
    }

    // The result of 2 is taken, so 1 can run, and then the failure of 3 throws.
    [Fact]
    public void DisposedAfterACallThrew_IsCollected()
    {
        _heroes.OnLoad = id => _ = id == Id(3) ? throw new TimeoutException("not ready") : id;
        _ = _database.Load<Hero>(Id(1)).Value;
        _ = _database.Load<Hero>(Id(3)).Value;
        _database.ProcessCompletions();
        LoadGate.WaitUntil(() => _database.Workers!.ArrivedCount == 2);
        _database.BeforeFailure = () => throw new InvalidOperationException("no failure today");
        Assert.Throws<InvalidOperationException>(_database.ProcessCompletions);

        _database.Dispose();

        AssertCollected(count: 1);
    }

    private AssetHandle<Hero> LoadFirst()
    {
        AssetHandle<Hero> hero = _database.Load<Hero>(Id(1)).Value;
        LoadGate.WaitUntil(() => _database.GetState(hero) == AssetState.Loaded, _database.ProcessCompletions);
        return hero;
    }

    // Again and again, because a worker that has just handed a result back can take a moment to let go of it. A collection
    // stops every thread, so without a pause a row that fails here would slow the ones beside it until they fail too.
    private void AssertCollected(int count)
    {
        Assert.Equal((count, count), (_heroes.Made.Count, _heroes.Releases));
        LoadGate.WaitUntil(() => !_heroes.Made.Any(made => made.IsAlive), () =>
        {
            GC.Collect();
            _ = TestContext.Current.CancellationToken.WaitHandle.WaitOne(10);
        });
        GC.KeepAlive(_database);
    }

    private sealed class WeakLoader : IAssetLoader<Hero>
    {
        // Loads can run on the worker and in LoadNow at once.
        public List<WeakReference> Made { get; } = [];

        public int Releases { get; private set; }

        public Action<AssetId>? OnLoad { get; set; }

        public AssetKind Kind => AssetKind.FromCode("hero");

        public AssetLoaderTraits Traits => default;

        public Result<Hero> Load(in AssetLoadContext context)
        {
            OnLoad?.Invoke(context.Id);
            Hero hero = new(context.Name);
            lock (Made)
            {
                Made.Add(new WeakReference(hero));
            }

            return hero;
        }

        public void Release(Hero asset, AssetReleaseReason reason) => Releases++;
    }
}
