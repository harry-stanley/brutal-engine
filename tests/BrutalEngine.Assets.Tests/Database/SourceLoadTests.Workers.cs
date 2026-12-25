using System;
using System.Collections.Generic;
using System.Threading;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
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
    // loader's own step, which gets them later, counts none.
    [Fact]
    public void Import_CountsItsBytesUntilTaken()
    {
        using LoadGate gate = new();
        _rig.AddImport("1", Id(1), "hero", new byte[30]).AddImport("2", Id(2), "hero", new byte[5]);
        _heroes.OnCall = gate.Hold;
        Create(1, maxInFlightBytes: 10);
        AssetHandle<Hero>[] heroes = [Load(1), Load(2)];
        Database.ProcessCompletions();
        WaitForResult();
        LoadGate.WaitUntil(() => Database.Workers!.IdleCount == 1);

        Assert.Equal([1], Imported());
        Assert.Equal((30, 0), (Database.Statistics.InFlightBytes, Database.Statistics.ResidentBytes));

        // Its own load goes before the import of asset 2, whose turn is later.
        Database.ProcessCompletions();
        gate.WaitUntilHeld();
        Assert.Equal((0, 30), (Database.Statistics.InFlightBytes, Database.Statistics.ResidentBytes));
        Assert.Equal(AssetState.Loading, Database.GetState(heroes[0]));
        gate.Open();
        ProcessUntilDone(heroes);
        Assert.Equal([1, 2], Imported());
        Assert.Equal((0, 35), (Database.Statistics.InFlightBytes, Database.Statistics.ResidentBytes));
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

    // What the import or the loader registers with its token calls the database when asset 1 is cancelled. The same call then
    // releases asset 2 through its loader.
    [Theory]
    [InlineData("the importer")]
    [InlineData("a loader")]
    public void CancelledSource_CallbackCallsTheDatabase_NamesWhoseItIs(string caller)
    {
        using LoadGate gate = new();
        List<string> refused = [];
        void Call() => refused.Add(Assert.Throws<InvalidOperationException>(Database.ProcessCompletions).Message);
        _rig.AddSource("1", (Id(1), "hero"));
        _rig.Importer.Assets[Id(1)] = request =>
        {
            HoldAs("the importer", request.CancellationToken);
            return new ImportedAsset { Data = new byte[1] };
        };
        _heroes.OnLoad = (in AssetLoadContext context) =>
        {
            HoldAs(context.Id == Id(1) ? "a loader" : "", context.CancellationToken);
            return null;
        };
        Create(1, packed: Entry(2, "hero"));
        AssetHandle<Hero> loaded = Database.LoadNow<Hero>(Id(2)).Value;
        AssetHandle<Hero> imported = Load(1);
        Database.ProcessCompletions();
        if (caller == "a loader")
        {
            WaitForResult();
            Database.ProcessCompletions();
        }

        gate.WaitUntilHeld();
        _heroes.OnCall = Call;
        Database.Release(imported);
        Database.Release(loaded);

        Database.ProcessCompletions();

        _heroes.OnCall = null;
        Assert.Equal([RefusalOf(caller), RefusalOf("a loader")], refused);

        static string RefusalOf(string who) => $"AssetDatabase.ProcessCompletions was called by {who}, but {who} can't change the asset database that is calling it.";

        void HoldAs(string who, CancellationToken token)
        {
            if (who == caller)
            {
                _ = token.Register(Call);
                gate.Hold();
            }
        }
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
