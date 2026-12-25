using System;
using System.Collections.Generic;
using System.Threading;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <content>Imports on worker threads, and what can happen while one runs or its asset waits.</content>
public sealed partial class SourceLoadTests
{
    // The asset's own bytes are far over the bound, and would keep what it needs from starting for ever.
    [Fact]
    public void SmallBound_StillLoadsDependencies()
    {
        _rig.AddImport("1", Id(1), "hero", new byte[100], Id(2), Id(3)).AddImport("2", Id(2), "hero", new byte[50]);
        Create(1, maxInFlightBytes: 1, packed: Entry(3, "hero"));

        AssetHandle<Hero> hero = Load(1);
        ProcessUntilDone(hero);

        Assert.Equal((AssetState.Loaded, 3), (Database.GetState(hero), _heroes.CallCount));
        Assert.Equal(0, Database.Statistics.InFlightBytes);
    }

    // The bytes count from the import's return until the call that takes them, and keep another import from starting. The
    // loader's own step, which gets them later, counts none. Asset 2 has no bytes, because that call can let its import start
    // before it hands over the loader's step of asset 1.
    [Fact]
    public void Import_CountsItsBytesUntilTaken()
    {
        using LoadGate gate = new();
        _rig.AddImport("1", Id(1), "hero", new byte[30]).AddImport("2", Id(2), "hero", default);
        _heroes.OnCall = gate.Hold;
        Create(1, maxInFlightBytes: 10);
        AssetHandle<Hero>[] heroes = [Load(1), Load(2)];
        Database.ProcessCompletions();
        WaitForResult();
        LoadGate.WaitUntil(() => Database.Workers!.IdleCount == 1);

        Assert.Equal([1], Imported());
        Assert.Equal((30, 0), (Database.Statistics.InFlightBytes, Database.Statistics.ResidentBytes));

        Database.ProcessCompletions();
        gate.WaitUntilHeld();
        Assert.Equal((0, 30), (Database.Statistics.InFlightBytes, Database.Statistics.ResidentBytes));
        Assert.Equal(AssetState.Loading, Database.GetState(heroes[0]));
        gate.Open();
        ProcessUntilDone(heroes);
        Assert.Equal([1, 2], Imported());
        Assert.Equal((0, 30), (Database.Statistics.InFlightBytes, Database.Statistics.ResidentBytes));
    }

    // What the import does once its token is cancelled. Asset 2, which it needs, isn't looked for.
    [Theory]
    [InlineData("returns")]
    [InlineData("fails")]
    [InlineData("throws the cancellation")]
    public void CancelledImport_PublishesNothing(string reaction)
    {
        using LoadGate gate = new();
        _rig.AddSource("1", (Id(1), "hero")).AddImport("2", Id(2), "hero", new byte[1]);
        ImportedAsset good = new() { Data = new byte[] { 1, 2, 3 }, Dependencies = [Id(2)] };
        CancellationToken token = default;
        _rig.Importer.Assets[Id(1)] = request =>
        {
            token = request.CancellationToken;
            gate.Hold();
            return reaction switch
            {
                "returns" => good,
                "fails" => new EngineError(ErrorKind.Cancelled, "stopped"),
                _ => throw new OperationCanceledException(request.CancellationToken),
            };
        };
        Create(1);
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        gate.WaitUntilHeld();
        Assert.False(token.IsCancellationRequested);

        Database.Release(hero);
        Database.ProcessCompletions();
        Assert.True(token.IsCancellationRequested);
        Assert.Throws<StaleHandleException>(() => Database.GetState(hero));

        // A new request while the old import still runs is imported by itself.
        _rig.Importer.Assets[Id(1)] = _ => good;
        AssetHandle<Hero> again = Load(1);
        Assert.NotEqual(hero, again);
        gate.Open();
        WaitForResult();
        Assert.Equal([1], Imported());
        Assert.Empty(_heroes.Calls);
        ProcessUntilDone(again);
        Assert.Equal([1, 1, 2], Imported());
        Assert.Equal([2, 1], Loaded());
        Assert.Equal(new AssetStatistics { Live = 2, ResidentBytes = 4, LoadsCompleted = 2 }, Database.Statistics);
        Assert.Empty(_rig.Sink.Entries);
    }

    // The game gives asset 1 back while its import runs, and wants it again before the result is taken, or not. Then nobody looks
    // for what it needs: that there is no asset 7 would fail it.
    [Theory]
    [InlineData("not")]
    [InlineData("Load")]
    [InlineData("LoadNow")]
    public void ReleasedBeforeTheImportIsTaken(string wantedAgain)
    {
        _rig.AddImport("1", Id(1), "hero", new byte[1], Id(wantedAgain == "not" ? 7 : 2)).AddImport("2", Id(2), "hero", new byte[1]);
        Create(1);
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        WaitForResult();
        Database.Release(hero);
        if (wantedAgain != "not")
        {
            Assert.Equal(hero, wantedAgain == "Load" ? Load(1) : Database.LoadNow<Hero>(Id(1)).Value);
            ProcessUntilDone(hero);
            Assert.Equal([1, 2], Imported());
            Assert.Equal([2, 1], Loaded());
            return;
        }

        Database.ProcessCompletions();
        LoadGate.WaitUntil(() => Database.Workers!.IdleCount == 1);
        Assert.Equal(new AssetStatistics(), Database.Statistics);
        Assert.Equal([1], Imported());
        Assert.Empty(_heroes.Calls);
    }

    // Asset 1 is being imported when it is raised. So what it needs, asset 2, goes before asset 4, which waits already.
    [Fact]
    public void RaisedDuringItsImport_GoesFirst()
    {
        using LoadGate gate = new();
        _rig.AddImport("2", Id(2), "hero", new byte[1]).AddImport("3", Id(3), "hero", new byte[1]).AddImport("4", Id(4), "hero", new byte[1]);
        AssetHandle<Hero> hero = LoadAndHold(gate, 1, needs: [2], AssetPriority.Low);
        AssetHandle<Hero>[] others = [Load(3), Load(4)];
        _ = Load(1, AssetPriority.High);
        Database.ProcessCompletions();

        // The worker is held once more when it has begun with asset 3, so 2 and 4 are both queued when it can go on.
        using LoadGate second = new();
        Database.Workers!.BeforeLoad = second.Hold;
        gate.Open();
        second.WaitUntilHeld();
        LoadGate.WaitUntil(() => Database.Workers.ArrivedCount == 1);
        Database.ProcessCompletions();
        second.Open();
        ProcessUntilDone([hero, .. others]);
        Assert.Equal([1, 3, 2, 4], Imported());
    }

    // A worker imports asset 1, and LoadNow waits for that one instead of importing it again.
    [Fact]
    public void LoadNow_TakesTheRunningImport()
    {
        using LoadGate gate = new();
        _rig.AddImport("2", Id(2), "hero", new byte[1]);
        AssetHandle<Hero> hero = LoadAndHold(gate, 1, needs: [2]);
        Thread opener = gate.OpenOnceThisThreadWaits();

        Assert.Equal(hero, Database.LoadNow<Hero>(Id(1)).Value);

        opener.Join();
        Assert.Equal([1, 2], Imported());
        Assert.Equal([2, 1], Loaded());
        Assert.All(_heroes.Threads, thread => Assert.Same(Thread.CurrentThread, thread));
        Database.ProcessCompletions();
        Assert.Equal(new AssetStatistics { Live = 2, ResidentBytes = 2, LoadsCompleted = 2 }, Database.Statistics);
    }

    // LoadNow imports asset 1 for asset 4, and takes the import of asset 2 back, which the game has queued and which needs asset
    // 1. Then asset 3 fails, and asset 4 with it. Asset 2 still loads, unless it needs asset 3 too. Then nothing is left of what
    // it needs, asset 5 included, which asset 1 needs.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadNow_Fails_LeavesWhatAQueuedSourceNeeds(bool failsToo)
    {
        using LoadGate gate = new();
        _rig.AddImport("1", Id(1), "hero", new byte[1], Id(5)).AddSource("3", (Id(3), "hero"));
        _rig.Importer.Assets[Id(3)] = _ => new EngineError(ErrorKind.Io, "bad disk");
        PackEntry[] packed = [Entry(4, "hero", 1, 2, 3), Entry(5, "hero"), Entry(6, "hero", 3)];
        AssetHandle<Hero> hero = LoadAndHold(gate, 2, needs: failsToo ? [1, 6] : [1], packed: packed);
        Thread opener = gate.OpenOnceThisThreadWaits();

        Assert.Equal(Text("dependency {3} failed: bad disk"), Database.LoadNow<Hero>(Id(4)).Error.Message);

        opener.Join();
        Assert.Equal([2, 1, 3], Imported());
        if (failsToo)
        {
            Database.ProcessCompletions();
            LoadGate.WaitUntil(() => Database.Statistics.InFlightBytes == 0, Database.ProcessCompletions);
            Assert.Equal((AssetState.Failed, 1), (Database.GetState(hero), Database.Statistics.Live));
            return;
        }

        Assert.Equal((3, 3, 1), (Database.Statistics.Live, Database.Statistics.Loading, References(1)));
        ProcessUntilDone(hero);
        Assert.Equal(AssetState.Loaded, Database.GetState(hero));
        Assert.Equal([5, 1, 2], Loaded());
    }

    // LoadNow imports asset 2 for asset 1, which 2 needs. The game has queued 2, and its turn hasn't come, so the cycle is an error
    // of asset 1 alone.
    [Fact]
    public void LoadNow_CycleThroughAQueuedSource()
    {
        _rig.AddImport("1", Id(1), "hero", new byte[1], Id(2)).AddImport("2", Id(2), "hero", new byte[1], Id(1));
        Create(0);
        AssetHandle<Hero> hero = Load(2);
        string cycle = Text("asset {1}: it depends on itself: {1} -> {2} -> {1}");

        Assert.Equal(cycle, Database.LoadNow<Hero>(Id(1)).Error.Message);

        Assert.Equal(AssetState.Loading, Database.GetState(hero));
        Database.ProcessCompletions();
        Assert.Equal(Text("dependency {1} failed: ") + cycle, Database.GetError(hero).Message);
    }

    // Assets 4, 3 and 2 need asset 5, which fails, 4 needs 3 as well, and 3 needs 2. So each fails because of the lowest, as when
    // all are in a pack. What 2 needs shows only when it is imported, after the places of 3 and 4 were given.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FailureAfterAnImport_NamesTheSameAsInAPack(int workers)
    {
        _heroes.OnLoad = (in AssetLoadContext context) => context.Id == Id(5) ? new EngineError(ErrorKind.Io, "bad disk") : null;
        Create(workers, packed: [Entry(2, "hero", 5), Entry(3, "hero", 2, 5), Entry(4, "hero", 3, 5), Entry(5, "hero")]);
        AssetHandle<Hero> hero = Load(4);
        ProcessUntilDone(hero);
        EngineError packed = Database.GetError(hero);
        Assert.Equal(Text("dependency {3} failed: dependency {2} failed: dependency {5} failed: bad disk"), packed.Message);

        Database.Dispose();
        _rig.AddImport("2", Id(2), "hero", new byte[1], Id(5));
        Create(workers, packed: [Entry(3, "hero", 2, 5), Entry(4, "hero", 3, 5), Entry(5, "hero")]);
        hero = Load(4);
        ProcessUntilDone(hero);
        Assert.Equal(packed, Database.GetError(hero));
    }

    // One call takes three results, in this order: asset 5 has failed, so asset 3 will; asset 2, which 3 needs too, is imported
    // and needs asset 6; and 6 has failed. So 2 fails before 3, although 3 was to fail first.
    [Fact]
    public void FailuresAroundAnImport_InOneCall()
    {
        _heroes.ResultToGive = new EngineError(ErrorKind.Io, "bad disk");
        _rig.AddImport("2", Id(2), "hero", new byte[1], Id(6));
        Create(1, packed: [Entry(3, "hero", 2, 5), Entry(5, "hero"), Entry(6, "hero")]);
        _ = Load(5, AssetPriority.High);
        AssetHandle<Hero> hero = Load(3);
        _ = Load(6, AssetPriority.Low);
        Database.ProcessCompletions();
        LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 3);

        Database.ProcessCompletions();

        Assert.Equal(Text("dependency {2} failed: dependency {6} failed: bad disk"), Database.GetError(hero).Message);
    }

    // Without workers, asset 1 fails as soon as asset 2 is imported, which needs one that there isn't. Asset 3, which 1 needs too,
    // is queued itself, and has its own turn.
    [Fact]
    public void FailureAfterAnImport_LeavesTheOthersTheirTurn()
    {
        _rig.AddImport("2", Id(2), "hero", new byte[1], Id(7));
        Create(0, packed: [Entry(1, "hero", 2, 3), Entry(3, "hero")]);
        AssetHandle<Hero>[] heroes = [Load(1), Load(3)];

        Database.ProcessCompletions();

        Assert.Equal((AssetState.Failed, AssetState.Loaded), (Database.GetState(heroes[0]), Database.GetState(heroes[1])));
    }

    [Fact]
    public void Dispose_CancelsTheImport()
    {
        using LoadGate gate = new();
        _ = LoadAndHold(gate, 1, needs: [2]);
        CancellationToken token = Assert.Single(_rig.Importer.Imports).CancellationToken;
        Thread opener = gate.OpenOnceThisThreadWaits();

        Database.Dispose();

        opener.Join();
        Assert.True(token.IsCancellationRequested);
        Assert.Equal((0, 0), (_heroes.CallCount, _rig.Sink.Entries.Count));
    }

    // The log call for the importer's exception throws itself. The asset has failed all the same, and what waits for it.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void LogThrows_ReachesTheCaller(int workers)
    {
        using Logger full = new(new LoggerOptions { Sinks = [new FullSink()] });
        _rig.AddImport("1", Id(1), "hero", new byte[1], Id(2)).AddSource("2", (Id(2), "hero"));
        _rig.Importer.Assets[Id(2)] = _ => throw new TimeoutException();
        _created = AssetDatabase.Create(_rig.Options with { WorkerCount = workers, Logger = full }).Value;
        Database.RegisterLoader(_heroes);
        AssetHandle<Hero> hero = Load(1);

        Assert.Throws<InsufficientMemoryException>(() => ProcessUntilDone(hero));

        Assert.Equal((AssetState.Failed, 2), (Database.GetState(hero), Database.Statistics.Failed));
    }

    // What the import registers with its token, and what the loader does with the token of the second step.
    [Theory]
    [InlineData("importer")]
    [InlineData("loader BrutalEngine.Assets.Tests.Database.TestLoader")]
    public void CancelledSource_CallbackThrows_NamesWhoseItIs(string owner)
    {
        using LoadGate gate = new();
        _rig.AddSource("1", (Id(1), "hero"));
        _rig.Importer.Assets[Id(1)] = request =>
        {
            HoldAs("importer", request.CancellationToken);
            return new ImportedAsset { Data = new byte[1] };
        };
        _heroes.OnLoad = (in AssetLoadContext context) =>
        {
            HoldAs("loader BrutalEngine.Assets.Tests.Database.TestLoader", context.CancellationToken);
            return null;
        };
        Create(1);
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        if (owner != "importer")
        {
            WaitForResult();
            Database.ProcessCompletions();
        }

        gate.WaitUntilHeld();
        Database.Release(hero);

        Database.ProcessCompletions();

        string line = Assert.Single(_rig.Sink.Entries, entry => entry.StartsWith("Error", StringComparison.Ordinal));
        Assert.StartsWith($"Error Assets: Asset {Id(1)}: what its {owner} registered with the cancellation token threw; ", line, StringComparison.Ordinal);

        void HoldAs(string who, CancellationToken token)
        {
            if (who == owner)
            {
                _ = token.Register(() => throw new TimeoutException("not ready"));
                gate.Hold();
            }
        }
    }

    // The group holds what it was asked for, and asset 1 what its import named.
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Group_LoadsSources(int workers)
    {
        _rig.AddImport("1", Id(1), "hero", new byte[1], Id(2)).AddImport("2", Id(2), "hero", new byte[1]).AddSource("3", (Id(3), "hero"));
        _rig.Importer.Assets[Id(3)] = _ => new EngineError(ErrorKind.Io, "bad disk");
        Create(workers);
        AssetGroup level = Database.CreateGroup("level");
        AssetHandle<Hero> hero = level.Load<Hero>(Id(1)).Value;
        _ = level.Load<Hero>(Id(3)).Value;

        LoadGate.WaitUntil(() => level.IsComplete, Database.ProcessCompletions);

        Assert.Equal((2, 1, 1), (level.Count, level.LoadedCount, level.FailedCount));
        Assert.Equal((AssetState.Loaded, 3), (Database.GetState(hero), Database.Statistics.Live));
        level.Dispose();
        Database.ProcessCompletions();
        Assert.Equal((0, 0), (Database.Statistics.Live, Database.Statistics.ResidentBytes));
    }

    // Asset 2 is lost while asset 1, which needs it, is imported, or while that one waits for the import of asset 3. The import
    // that runs then goes on.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void DeviceLost_DuringAnImport_FailsWhatNeedsTheLost(int held)
    {
        using LoadGate gate = new();
        FakeBackendScript script = new();
        using GraphicsDevice device = GraphicsDevice.Create(new FakeGraphicsBackend(script), new GraphicsDeviceOptions { Logger = _rig.Logger }).Value;
        _rig.AddImport("1", Id(1), "hero", new byte[1], Id(2), Id(3)).AddImport("2", Id(2), "mesh", new byte[1]).AddImport("3", Id(3), "hero", new byte[1]);
        Func<AssetImportRequest, Result<ImportedAsset>> import = _rig.Importer.Assets[Id(held)];
        _rig.Importer.Assets[Id(held)] = request =>
        {
            gate.Hold();
            return import(request);
        };
        using AssetDatabase database = AssetDatabase.Create(_rig.Options with { WorkerCount = 1, Graphics = device }).Value;
        _created = database;
        database.RegisterLoader(_heroes);
        database.RegisterLoader(new TestLoader("mesh") { TraitsToGive = new() { RecreateOnDeviceLoss = true } });
        ProcessUntilDone(Load(2));
        AssetHandle<Hero> hero = Load(1);
        LoadGate.WaitUntil(() => Imported()[^1] == held, database.ProcessCompletions);
        gate.WaitUntilHeld();

        script.FailNext(FakeBackendOperation.CreateTexture, new EngineError(ErrorKind.Unavailable, "gone"));
        Assert.True(device.CreateTexture(new TextureDescription { Format = TextureFormat.R8Unorm, Width = 1, Height = 1, Usage = TextureUsage.Sampled }).IsFailure);
        device.Recover().ThrowIfFailed();
        gate.Open();
        ProcessUntilDone(hero);

        Assert.Equal($"dependency {Id(2)} failed: lost with the graphics device", database.GetError(hero).Message);
        Assert.Equal(held == 3 ? [2, 1, 3] : [2, 1], Imported());
        Assert.Equal(held == 3 ? [3] : [], Loaded());
    }

    // Asset 2 is loaded when the loader of asset 3 fails. The next unloads release it.
    [Fact]
    public void LoadNow_LoaderFails_ReleasesWhatItLoaded()
    {
        _rig.AddImport("1", Id(1), "hero", new byte[1], Id(2), Id(3)).AddImport("2", Id(2), "hero", new byte[1]).AddImport("3", Id(3), "hero", new byte[1]);
        _heroes.OnLoad = (in AssetLoadContext context) => context.Id == Id(3) ? new EngineError(ErrorKind.InvalidData, "bad") : null;
        Create(0);

        Assert.True(Database.LoadNow<Hero>(Id(1)).IsFailure);
        Database.ProcessCompletions();

        Assert.Equal([(new Hero("2"), AssetReleaseReason.Unloaded)], _heroes.Released);
        Assert.Equal(0, Database.Statistics.Live);
    }

    // Asset 2 waits behind asset 4 already when the import of asset 1 names it, and gets the priority of that one.
    [Fact]
    public void ImportNamesAWaitingAsset_RaisesIt()
    {
        using LoadGate gate = new();
        using LoadGate second = new();
        _heroes.OnLoad = (in AssetLoadContext context) =>
        {
            if (context.Id == Id(5))
            {
                second.Hold();
            }

            return null;
        };
        AssetHandle<Hero> hero = LoadAndHold(gate, 1, [2], AssetPriority.High, Entry(2, "hero"), Entry(4, "hero"), Entry(5, "hero"));
        AssetHandle<Hero>[] others = [Load(5, AssetPriority.High), Load(4), Load(2, AssetPriority.Low)];
        Database.ProcessCompletions();
        gate.Open();
        second.WaitUntilHeld();

        Database.ProcessCompletions();
        second.Open();
        ProcessUntilDone([hero, .. others]);

        Assert.Equal([5, 2], Loaded()[..2]);
    }

    [Fact]
    public void OwnerThreadLoader_GetsTheImportOnTheOwnerThread()
    {
        _heroes = new("hero") { TraitsToGive = new() { Thread = AssetLoadThread.OwnerThread } };
        _rig.AddImport("1", Id(1), "hero", new byte[] { 1, 2 });
        Create(1);

        ProcessUntilDone(Load(1));

        Assert.NotSame(Thread.CurrentThread, Assert.Single(_rig.Importer.Threads));
        Assert.Same(Thread.CurrentThread, Assert.Single(_heroes.Threads));
        Assert.Equal("0102", _heroes.Calls[0].Data);
    }

    // Nothing keeps the imported bytes once the loader has had them, or once the asset has failed before that.
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public void ImportedBytes_AreLetGoOf(int workers, bool fails)
    {
        List<WeakReference> bytes = [];
        _rig.AddSource("1", (Id(1), "hero")).AddImport("2", Id(2), "hero", new byte[1]);
        _rig.Importer.Assets[Id(1)] = _ =>
        {
            byte[] data = new byte[100];
            bytes.Add(new WeakReference(data));
            return new ImportedAsset { Data = data, Dependencies = [Id(2)] };
        };
        if (fails)
        {
            _rig.Importer.Assets[Id(2)] = _ => new EngineError(ErrorKind.Io, "bad disk");
        }

        Create(workers);
        AssetHandle<Hero> hero = Load(1);
        ProcessUntilDone(hero);

        Assert.Equal((fails ? AssetState.Failed : AssetState.Loaded, 1), (Database.GetState(hero), bytes.Count));
        LoadGate.WaitUntil(() => !bytes[0].IsAlive, () =>
        {
            GC.Collect();
            _ = TestContext.Current.CancellationToken.WaitHandle.WaitOne(10);
        });
        GC.KeepAlive(Database);
    }

    // Loads a source with a worker, which has come to the gate inside its import when this returns.
    private AssetHandle<Hero> LoadAndHold(LoadGate gate, int number, int[] needs, AssetPriority priority = AssetPriority.Normal, params PackEntry[] packed)
    {
        _rig.AddSource($"{number}", (Id(number), "hero"));
        _rig.Importer.Assets[Id(number)] = _ =>
        {
            gate.Hold();
            return new ImportedAsset { Data = new byte[1], Dependencies = Array.ConvertAll(needs, Id) };
        };
        Create(1, packed: packed);
        AssetHandle<Hero> hero = Load(number, priority);
        Database.ProcessCompletions();
        gate.WaitUntilHeld();
        return hero;
    }

    private void WaitForResult() => LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount > 0);
}
