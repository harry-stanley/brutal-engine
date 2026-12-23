using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// What the assets of a queued load do while they wait for each other (docs/design/assets.md section 3). A loader may read
/// the database while it runs, so the rows look at the waiting assets from there. Graphs are written as in
/// <see cref="DependencyWalkTests"/>. The order of the loads is in <see cref="LoadQueueTests"/>.
/// </summary>
public sealed class SchedulerTests : IDisposable
{
    private const string Unmade = "it failed to load, and then the text of its error couldn't be made, as when memory runs out";

    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly TestLoader _heroes = new("hero");
    private readonly HashSet<int> _failing = [];
    private readonly AssetDatabase _database;
    private AssetPack? _pack;

    public SchedulerTests()
    {
        _heroes.OnLoad = (in AssetLoadContext context) => _failing.Contains(Number(context.Id)) ? new EngineError(ErrorKind.Io, "no disk", 7) : null;
        _database = Create(_heroes);
    }

    public void Dispose()
    {
        _database.Dispose();
        _pack?.Dispose();
        _logger.Dispose();
    }

    // Asset 1 needs 2, 3 and 4. Asset 3 is loaded, and nothing else uses it.
    [Fact]
    public void WaitingAsset_HoldsItsDependencies()
    {
        Mount("1:2,3,4 2: 3: 4:");
        _database.Release(_database.LoadNow<Hero>(Id(3)).Value);
        List<string> seen = [];
        _heroes.OnCall = () => seen.Add(string.Join(' ', Enumerable.Range(1, 4).Select(Show)));
        _ = Load(1);

        _database.ProcessCompletions();

        // While 2 runs, then 4, then 1.
        Assert.Equal(["Loading1 Loading1 Loaded1 Loading1", "Loading1 Loaded1 Loaded1 Loading1", "Loading1 Loaded1 Loaded1 Loaded1"], seen);
        Assert.Empty(_heroes.Released);

        string Show(int number)
        {
            AssetHandle<Hero> hero = new(Record(number).Handle);
            return $"{_database.GetState(hero)}{_database.GetReferenceCount(hero)}";
        }
    }

    // Assets 8 and 9 are released in this order. Then asset 1 holds 8 while it waits for 7, so 8 loses its last reference
    // when 7 has failed.
    [Fact]
    public void FailedLoad_LetsGoOfWhatItHeld()
    {
        Mount("1:7,8 7: 8: 9:");
        _failing.Add(7);
        AssetHandle<Hero>[] loaded = [_database.LoadNow<Hero>(Id(8)).Value, _database.LoadNow<Hero>(Id(9)).Value];
        Array.ForEach(loaded, _database.Release);
        _ = Load(1);

        _database.ProcessCompletions();

        Assert.Equal([9, 8], _heroes.Released.Select(released => Number(AssetId.Parse(released.Asset.Name))));
    }

    // Everything but the failing asset is queued, asset 1 first, and asset 9 depends on nothing. Its loader sees the others.
    [Theory]
    [InlineData("a chain", "1:2 2:3 3:4 4:", 4)]
    [InlineData("a diamond", "1:2,3 2:4 3:4 4:", 4)]
    [InlineData("a longer way with a lower id", "1:2,5 2:4 4:5 5:", 5)]
    [InlineData("a longer way with a higher id", "1:3,4 3: 4:5 5:3", 3)]
    public void FailedDependency_FailsAllThatWait(string graph, string assets, int failing)
    {
        _ = graph;
        Mount(assets + " 9:");
        _failing.Add(failing);
        int[] waiting = [.. ReadPack(assets).Select(entry => Number(AssetId.Parse(entry.Id))).Where(number => number != failing)];
        EngineError[] expected = [.. waiting.Select(LoadAlone)];
        AssetHandle<Hero>[] heroes = [.. waiting.Select(number => Load(number, number == 1 ? AssetPriority.High : AssetPriority.Low))];
        _ = Load(9);
        AssetState[] seen = [];
        _heroes.OnCall = () => seen = [.. heroes.Select(_database.GetState)];

        _database.ProcessCompletions();

        // The loads of asset 1: the one that failed. Then asset 9, before the turn of the others.
        Assert.Equal([failing, 9], _heroes.Calls.Select(call => Number(call.Id)));
        Assert.All(seen, state => Assert.Equal(AssetState.Failed, state));
        Assert.Equal(waiting.Length, seen.Length);
        Assert.Equal(expected, heroes.Select(_database.GetError));
        Assert.Equal(waiting.Select(_ => 1), heroes.Select(_database.GetReferenceCount));
        Assert.False(_database.TryGetRecord(Id(failing), out _));

        // What LoadNow gives in a database of its own.
        EngineError LoadAlone(int number)
        {
            using AssetDatabase database = Create(new TestLoader("hero") { OnLoad = _heroes.OnLoad });
            database.MountPack(_pack!).ThrowIfFailed();
            return database.LoadNow<Hero>(Id(number)).Error;
        }
    }

    // What the model finds too, but with other graphs in every run. The count is the one of asset 3.
    [Theory]
    [InlineData("a loaded asset leaves the queue", "1:2 2:3 3:", "1 2", 0, "3 2 1", 1, null)]
    [InlineData("a failed asset leaves the queue", "1:2 2:3 3:", "1 2", 2, "3 2", 0, "dependency {2} failed: no disk")]
    [InlineData("through an asset without a handle", "1:2 2:3 3:", "1", 3, "3", 0, "dependency {2} failed: dependency {3} failed: no disk")]
    [InlineData("the order of the walk", "1:2,4 2:3 3: 4:", "1", 0, "3 2 4 1", 1, null)]
    public void QueuedLoad_RunsEachAssetOnce(string rule, string assets, string queued, int failing, string calls, int references, string? error)
    {
        _ = rule;
        Mount(assets);
        _failing.Add(failing);
        AssetHandle<Hero>[] heroes = [.. queued.Split(' ').Select(number => Load(int.Parse(number, CultureInfo.InvariantCulture)))];

        _database.ProcessCompletions();

        Assert.Equal(calls, string.Join(' ', _heroes.Calls.Select(call => Number(call.Id))));
        Assert.Equal(references, _database.TryGetRecord(Id(3), out AssetRecord? third) ? third.References : 0);
        Assert.Equal(error is null ? AssetState.Loaded : AssetState.Failed, _database.GetState(heroes[0]));
        Assert.Equal(error is null ? null : Text(error), error is null ? null : _database.GetError(heroes[0]).Message);
    }

    // Asset 1 needs 2 and 3, and 2 fails. So 3 isn't loaded for 1, but in its own turn, after 5, and what only it needed
    // before that isn't loaded at all.
    [Fact]
    public void RestOfAFailedRequest_KeepsItsOwnTurn()
    {
        Mount("1:2,3,4 2: 3:6,7 4: 5: 6: 7:");
        _failing.Add(2);
        AssetHandle<Hero> last = Load(3, AssetPriority.Low);
        _ = Load(5);
        _ = Load(1, AssetPriority.High);

        _database.ProcessCompletions();

        Assert.Equal([2, 5, 6, 7, 3], _heroes.Calls.Select(call => Number(call.Id)));
        Assert.Equal((AssetState.Loaded, 1), (_database.GetState(last), _database.GetReferenceCount(last)));
        Assert.All([6, 7], number => Assert.Equal((1, 1), (Record(number).References, Record(number).HeldReferences)));
        Assert.All([2, 4], number => Assert.False(_database.TryGetRecord(Id(number), out _)));
    }

    // As above, and then 7 fails in the turn of asset 3, which has been looked up twice by then.
    [Fact]
    public void RestOfAFailedRequest_FailsInItsOwnTurn()
    {
        Mount("1:2,3,4 2: 3:6,7 4: 5: 6: 7:");
        _failing.UnionWith([2, 7]);
        AssetHandle<Hero> last = Load(3, AssetPriority.Low);
        _ = Load(1, AssetPriority.High);

        _database.ProcessCompletions();

        Assert.Equal([2, 6, 7], _heroes.Calls.Select(call => Number(call.Id)));
        Assert.Equal(new EngineError(ErrorKind.Io, Text("dependency {7} failed: no disk"), 7), _database.GetError(last));
        Assert.All([6, 7], number => Assert.False(_database.TryGetRecord(Id(number), out _)));
    }

    // Asset 4 can't get another reference, so the lookup of asset 1 throws after 3 and 2 were looked up. The second time, the
    // text of the failure can't be made either.
    [Theory]
    [InlineData("asset {1}: loading it threw: ")]
    [InlineData(null)]
    public void LookupThrows_FailsTheRequest(string? text)
    {
        Mount("1:2,4 2:3 3: 4: 5:");
        AssetHandle<Hero> most = _database.LoadNow<Hero>(Id(4)).Value;
        AssetHandle<Hero>[] heroes = [Load(1), Load(2), Load(5)];
        Record(4).References = int.MaxValue;
        _database.BeforeFailure = text is null ? () => throw new InsufficientMemoryException() : null;

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(_database.ProcessCompletions);

        Assert.Equal([AssetState.Failed, AssetState.Loading, AssetState.Loading], heroes.Select(_database.GetState));
        Assert.Equal(new EngineError(ErrorKind.Unspecified, text is null ? Unmade : Text(text) + thrown.Message), _database.GetError(heroes[0]));
        Assert.Equal((int.MaxValue, 0), (_database.GetReferenceCount(most), Record(4).HeldReferences));

        // Nothing is held any more, neither for asset 1 nor for asset 2, which has its own turn.
        Assert.Equal((1, 0, 0), (Record(2).References, Record(2).HeldReferences, Record(3).References));

        _database.ProcessCompletions();
        Assert.Equal([AssetState.Failed, AssetState.Loaded, AssetState.Loaded], heroes.Select(_database.GetState));
        Assert.Equal([4, 3, 2, 5], _heroes.Calls.Select(call => Number(call.Id)));
        Record(4).References = 1;
    }

    // As above, but LoadNow takes the references when the turn of each asset comes. Both that have a handle fail.
    [Fact]
    public void LoadNow_DependencyCantHold_FailsBoth()
    {
        Mount("1:2 2:3 3:");
        _ = _database.LoadNow<Hero>(Id(3)).Value;
        AssetHandle<Hero>[] heroes = [Load(1), Load(2)];
        Record(3).References = int.MaxValue;

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => _database.LoadNow<Hero>(Id(1)));

        Assert.Equal(
            [Text("dependency {2} failed: asset {2}: loading it threw: ") + thrown.Message, Text("asset {2}: loading it threw: ") + thrown.Message],
            heroes.Select(hero => _database.GetError(hero).Message));
        Assert.Equal([1, 1], heroes.Select(_database.GetReferenceCount));
        Assert.Equal((int.MaxValue, 0), (Record(3).References, Record(3).HeldReferences));
        Record(3).References = 1;
    }

    // Asset 2 fails, and making a failure throws: the first one, which is that of asset 2, or the second one, which is that of
    // asset 1, and all after it. What it throws isn't a lack of memory, because nothing may depend on the type.
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void FailureCantBeMade_FailsTheAsset(int failure, bool now)
    {
        Mount("1:2 2: 3:");
        _failing.Add(2);
        AssetHandle<Hero>[] heroes = [Load(1), Load(3)];
        int made = 0;
        TimeoutException unmadeBecause = new("not ready");
        _database.BeforeFailure = () =>
        {
            if (++made >= failure)
            {
                throw unmadeBecause;
            }
        };
        EngineError? error = null;

        Exception? thrown = Xunit.Record.Exception(() =>
        {
            if (now)
            {
                error = _database.LoadNow<Hero>(Id(1)).Error;
            }
            else
            {
                _database.ProcessCompletions();
            }
        });

        // Without the failure of asset 2, nobody knows its error, so the exception reaches the caller.
        EngineError unmade = new(ErrorKind.Unspecified, Unmade);
        Assert.Same(failure == 1 ? unmadeBecause : null, thrown);
        Assert.Equal(failure == 2 && now ? unmade : null, error);
        Assert.Equal((AssetState.Failed, unmade), (_database.GetState(heroes[0]), _database.GetError(heroes[0])));
        Assert.Equal(1, _database.GetReferenceCount(heroes[0]));

        // The database goes on, and the asset can be loaded again.
        _database.BeforeFailure = null;
        _failing.Clear();
        _database.Release(heroes[0]);
        _database.ProcessCompletions();
        Assert.Equal(AssetState.Loaded, _database.GetState(heroes[1]));
        Assert.All([1, 2], number => Assert.False(_database.TryGetRecord(Id(number), out _)));
        Assert.True(_database.LoadNow<Hero>(Id(1)).IsSuccess);
    }

    // The first failure is the asset's own, and making another one throws. Nothing depends on the asset, so there is none.
    [Fact]
    public void LoadNow_OwnFailure_NeedsNoOther()
    {
        Mount("1:");
        _failing.Add(1);
        AssetHandle<Hero> hero = Load(1);
        int made = 0;
        _database.BeforeFailure = () =>
        {
            if (++made > 1)
            {
                throw new InsufficientMemoryException();
            }
        };

        EngineError error = _database.LoadNow<Hero>(Id(1)).Error;

        Assert.Equal(new EngineError(ErrorKind.Io, "no disk", 7), error);
        Assert.Equal(error, _database.GetError(hero));
    }

    private static int Number(AssetId id) => int.Parse(id.ToString()[^12..], CultureInfo.InvariantCulture);

    private AssetHandle<Hero> Load(int number, AssetPriority priority = AssetPriority.Normal) => _database.Load<Hero>(Id(number), priority).Value;

    private AssetRecord Record(int number)
    {
        Assert.True(_database.TryGetRecord(Id(number), out AssetRecord? record));
        return record;
    }

    private AssetDatabase Create(TestLoader loader)
    {
        AssetDatabase database = InlineDatabase.Create(new() { Logger = _logger });
        database.RegisterLoader(loader);
        return database;
    }

    private void Mount(string assets)
    {
        _pack = AssetPack.Open(new MemoryStream(PackWriter.Write(ReadPack(assets))), "game.bepack").Value;
        _database.MountPack(_pack).ThrowIfFailed();
    }
}
