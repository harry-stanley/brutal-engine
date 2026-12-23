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
/// Loading what an asset depends on, and the references that keep it loaded (docs/design/assets.md section 3). Graphs are
/// written as in <see cref="DependencyWalkTests"/>.
/// </summary>
public sealed class DependencyTests : IDisposable
{
    private const int Many = 100_000;

    private readonly RecordingSink _sink = new();
    private readonly Logger _logger;
    private readonly List<AssetPack> _packs = [];
    private readonly TestLoader _heroes = new("hero");
    private readonly AssetDatabase _database;

    public DependencyTests()
    {
        _logger = new(new LoggerOptions { Sinks = [_sink] });
        _database = Create(_logger);
    }

    public void Dispose()
    {
        _database.Dispose();
        _packs.ForEach(pack => pack.Dispose());
        _logger.Dispose();
    }

    [Theory]
    [InlineData("a chain", "1:2 2:3 3:", "3() 2(3) 1(2)")]
    [InlineData("a diamond", "1:2,3 2:4 3:4 4:", "4() 2(4) 3(4) 1(2,3)")]
    [InlineData("shared", "1:2,3,4 2:4 3: 4:", "4() 2(4) 3() 1(2,3,4)")]
    [InlineData("across packs", "1:2,4 | 2: 4:3 | 3:", "2() 3() 4(3) 1(2,4)")]
    public void LoadNow_LoadsDependenciesFirst(string graph, string assets, string expected)
    {
        _ = graph;
        List<string> loads = [];
        List<(object Asset, AssetHandle<Hero> Handle)> given = [];
        _heroes.OnLoad = (in AssetLoadContext context) =>
        {
            foreach (AssetId id in context.Dependencies)
            {
                given.Add((context.GetDependency<Hero>(id), context.GetDependencyHandle<Hero>(id)));
            }

            IEnumerable<int> dependencies = context.Dependencies.ToArray().Select(Number);
            loads.Add($"{Number(context.Id)}({string.Join(',', dependencies)})");
            return null;
        };
        Mount(assets);

        AssetHandle<Hero> hero = Load(1);

        Assert.Equal(expected.Split(' '), loads);
        Assert.Same(_heroes.Loaded[^1], _database.Get(hero));

        // The loaders got the objects and the handles that the database has.
        Assert.NotEmpty(given);
        Assert.All(given, dependency => Assert.Same(dependency.Asset, _database.Get(dependency.Handle)));
        IEnumerable<AssetId> ids = _heroes.Calls.SelectMany(call => Record(Number(call.Id)).Dependencies).Select(record => record.Id);
        Assert.Equal(ids, given.Select(dependency => _database.GetId(dependency.Handle)));
        AssertNothingLeftBehind();
    }

    [Fact]
    public void References_BelongToTheDependant()
    {
        int whileLoading = 0;
        _heroes.OnLoad = (in AssetLoadContext context) =>
        {
            whileLoading += Number(context.Id) == 1 ? _database.GetReferenceCount(context.GetDependencyHandle<Hero>(Id(2))) : 0;
            return null;
        };
        Mount("1:2,3 2:3 3: 4:3");

        _ = Load(1);
        Assert.Equal(1, whileLoading);
        Assert.Equal([1, 1, 2], Counts(1, 2, 3));

        // One for each dependant, and the game's own. Loading a dependant again takes none.
        _ = Load(4);
        _ = Load(1);
        AssetHandle<Hero> shared = Load(3);
        Assert.Equal([2, 1, 4, 1], Counts(1, 2, 3, 4));

        // The game can't release what isn't its own.
        _database.Release(shared);
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => _database.Release(shared));
        Assert.Equal(
            $"Asset {Id(3)} has only the references of assets that depend on it left, so none can be released: Release was called more often than its references were taken.",
            refused.Message);
        Assert.Equal([2, 1, 3, 1], Counts(1, 2, 3, 4));

        // But it can take one of its own again.
        _database.AddReference(shared);
        _database.Release(shared);
        Assert.Equal(3, _database.GetReferenceCount(shared));
        _database.ProcessCompletions();
        Assert.Empty(_heroes.Released);
    }

    [Fact]
    public void Unload_DependantFirst()
    {
        Mount("1:2,3 2:4 3:4 4: 5:");
        AssetHandle<Hero> top = Load(1);
        AssetHandle<Hero> kept = Load(3);
        _database.Release(Load(5));

        _database.Release(top);
        _database.ProcessCompletions();

        // All in one call: what waited before, and the dependencies of an asset after it. The game keeps 3, which keeps 4.
        Assert.Equal(["5 Unloaded", "1 Unloaded", "2 Unloaded"], Released());
        Assert.Equal([1, 1], Counts(3, 4));

        _database.Release(kept);
        _database.ProcessCompletions();
        Assert.Equal(["3 Unloaded", "4 Unloaded"], Released().Skip(3));
        Assert.All(Enumerable.Range(1, 5), number => Assert.False(_database.TryGetRecord(Id(number), out _)));
    }

    [Fact]
    public void Release_StillHoldsTheDependencies()
    {
        List<int> counts = [];
        AssetHandle<Hero> shared = default;
        TestLoader loader = new("hero");
        AssetDatabase database = Create(_logger, loader: loader);
        loader.OnCall = () => counts.Add(shared.IsNull ? 0 : database.GetReferenceCount(shared));
        database.MountPack(Open(ReadPack("1:2 2:"))).ThrowIfFailed();
        AssetHandle<Hero> top = database.LoadNow<Hero>(Id(1)).Value;
        shared = new AssetHandle<Hero>(Find(database, 2).Handle);
        database.Release(top);

        database.ProcessCompletions();
        database.Dispose();

        // In the two loads, and in the releases of asset 1 and then of asset 2.
        Assert.Equal([0, 0, 1, 0], counts);
        Assert.Equal(["1", "2"], loader.Released.Select(released => Short(released.Asset)));
    }

    [Theory]
    [InlineData("two", "1:2 2:1", 2, "asset {2}: it depends on itself: {1} -> {2} -> {1}")]
    [InlineData("three", "1:3 2:1 3:2", 1, "asset {1}: it depends on itself: {1} -> {3} -> {2} -> {1}")]
    [InlineData("from outside", "1:2,4 2: 3:4 4:3", 1, "dependency {4} failed: asset {4}: it depends on itself: {3} -> {4} -> {3}")]
    public void Cycles_FailWithTheirPath(string cycle, string assets, int root, string message)
    {
        _ = cycle;
        AssertFailsBeforeLoading(assets, root, new EngineError(ErrorKind.InvalidData, Text(message)));
    }

    [Fact]
    public void Cycle_AcrossPacks_IsFound() => AssertFailsBeforeLoading(
        "1:2 | 2:1", 1, new EngineError(ErrorKind.InvalidData, Text("asset {1}: it depends on itself: {1} -> {2} -> {1}")));

    [Theory]
    [InlineData("missing", "1:2,3 2: 3:9", ErrorKind.NotFound, "dependency {3} failed: dependency {9} failed: asset {9}: no mounted pack has it")]
    [InlineData("without a loader", "1:2,3 2: 3!:", ErrorKind.Unsupported, "dependency {3} failed: asset {3}: no loader is registered for its kind lost")]
    public void MissingOrUnloadable_FailsBeforeLoading(string problem, string assets, ErrorKind kind, string message)
    {
        _ = problem;
        AssertFailsBeforeLoading(assets, 1, new EngineError(kind, Text(message)));
    }

    // What had loaded waits for its unload, a dependant before what it depends on. The failing asset held its dependencies
    // while its loader ran, and gave them back in id order.
    [Theory]
    [InlineData("1:2,5 2:3,4 3: 4: 5:", 4, "dependency {2} failed: dependency {4} failed: ", "3")]
    [InlineData("1:2,5 2:3,4 3: 4: 5:", 2, "dependency {2} failed: ", "3 4")]
    [InlineData("1:2,5 2:3,4 3: 4: 5:", 5, "dependency {5} failed: ", "2 3 4")]
    [InlineData("1:2,5 2:3,4 3: 4: 5:", 1, "", "2 5 3 4")]
    [InlineData("1:2,3,4 2: 3: 4:", 4, "dependency {4} failed: ", "2 3")]
    public void FailedDependency_FailsItsDependants(string assets, int failing, string prefix, string unloaded)
    {
        EngineError broken = new(ErrorKind.Io, "no disk", 7);
        _heroes.OnLoad = (in AssetLoadContext context) => Number(context.Id) == failing ? broken : null;
        Mount(assets);

        EngineError error = _database.LoadNow<Hero>(Id(1)).Error;

        Assert.Equal(new EngineError(ErrorKind.Io, Text(prefix) + "no disk", 7), error);
        Assert.Empty(_heroes.Released);
        AssertNothingLeftBehind();
        _database.ProcessCompletions();
        Assert.Equal(unloaded.Split(' ').Select(number => $"{number} Unloaded"), Released());
        Assert.All(Enumerable.Range(1, 5), number => Assert.False(_database.TryGetRecord(Id(number), out _)));
    }

    // A dependency's own content can be refused too, once the assets before it are loaded.
    [Fact]
    public void RefusedDependency_FailsItsDependants()
    {
        using AssetDatabase database = Create(_logger, maxAssetBytes: 1);
        AssetPack pack = Open([Entry(1, "hero", 2, 3), Entry(2, "hero"), Entry(3, "hero") with { Content = [1, 2] }]);
        database.MountPack(pack).ThrowIfFailed();

        Assert.Equal(
            new EngineError(
                ErrorKind.Unsupported,
                Text("dependency {3} failed: asset {3}: its content is 2 bytes, but AssetDatabaseOptions.MaxAssetBytes is 1")),
            database.LoadNow<Hero>(Id(1)).Error);
        Assert.Equal(0, pack.ReadLockHolds);
    }

    [Fact]
    public void Retry_RevivesWhatLoaded()
    {
        int failing = 4;
        _heroes.OnLoad = (in AssetLoadContext context) => Number(context.Id) == failing ? new EngineError(ErrorKind.Io, "no disk") : null;
        Mount("1:2 2:3,4 3: 4:");
        Assert.True(_database.LoadNow<Hero>(Id(1)).IsFailure);
        Hero loaded = Assert.Single(_heroes.Loaded);

        failing = 0;
        AssetHandle<Hero> top = Load(1);

        Assert.Same(loaded, _database.Get(new AssetHandle<Hero>(Record(3).Handle)));
        Assert.Equal([3, 4, 4, 2, 1], _heroes.Calls.Select(call => Number(call.Id)));
        Assert.Equal([1, 1, 1, 1], Counts(1, 2, 3, 4));
        _database.ProcessCompletions();
        Assert.Empty(_heroes.Released);
        _database.Release(top);
        _database.ProcessCompletions();
        Assert.Equal(["1 Unloaded", "2 Unloaded", "3 Unloaded", "4 Unloaded"], Released());
    }

    // Asset 1 depends on 2 and 3. Asset 2 has loaded when an exception gets out of the load.
    [Theory]
    [InlineData("the stream of the pack", typeof(NotSupportedException))]
    [InlineData("the log", typeof(InsufficientMemoryException))]
    [InlineData("the log, for the last asset", typeof(InsufficientMemoryException))]
    [InlineData("a count at its most", typeof(InvalidOperationException))]
    public void LoadThrows_LeavesNoAssetBehind(string cause, Type exception)
    {
        using Logger logger = new(new LoggerOptions { Sinks = [new FullSink()] });
        using AssetDatabase database = Create(logger);
        TrackingStream stream = new(PackWriter.Write([Entry(1, "hero", 2, 3), Entry(2, "hero"), Entry(3, "hero") with { Content = [3] }]));
        AssetPack pack = Open(stream);
        database.MountPack(pack).ThrowIfFailed();
        int throwing = cause switch { "the log" => 3, "the log, for the last asset" => 1, _ => 0 };
        _heroes.OnLoad = (in AssetLoadContext context) => Number(context.Id) == throwing ? throw new TimeoutException("not ready") : null;
        AssetHandle<Hero>? most = null;
        switch (cause)
        {
            case "the stream of the pack":
                stream.BeforeRead = (_, _) => throw new NotSupportedException("no reads today");
                break;
            case "a count at its most":
                most = database.LoadNow<Hero>(Id(3)).Value;
                Find(database, 3).References = int.MaxValue;
                break;
        }

        Assert.IsType(exception, Xunit.Record.Exception(() => database.LoadNow<Hero>(Id(1)).ToResult().ThrowIfFailed()));

        Assert.False(database.TryGetRecord(Id(1), out _));
        AssetRecord second = Find(database, 2);
        Assert.Equal((0, 0), (second.References, second.HeldReferences));
        Assert.NotNull(second.Pending.List);
        if (most is AssetHandle<Hero> counted)
        {
            Assert.Equal(int.MaxValue, database.GetReferenceCount(counted));
            Assert.Equal(0, Find(database, 3).HeldReferences);
        }

        // The next safe point unloads what had loaded, and the database works.
        database.ProcessCompletions();
        Assert.False(database.TryGetRecord(Id(2), out _));
        if (most is null)
        {
            Assert.False(database.TryGetRecord(Id(3), out _));
            stream.BeforeRead = null;
            throwing = 0;
            Assert.True(database.LoadNow<Hero>(Id(1)).IsSuccess);
        }
    }

    [Fact]
    public void LogFailsWhileUnloading_ReleasesTheDependencies()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [new FullSink()] });
        TestLoader loader = new("hero")
        {
            OnRelease = (hero, _) =>
            {
                if (Short(hero) == "1")
                {
                    throw new TimeoutException("not ready");
                }
            },
        };
        using AssetDatabase database = Create(logger, loader: loader);
        database.MountPack(Open(ReadPack("1:2 2:"))).ThrowIfFailed();
        database.Release(database.LoadNow<Hero>(Id(1)).Value);

        Assert.Throws<InsufficientMemoryException>(database.ProcessCompletions);

        Assert.Equal(0, Find(database, 2).References);
        database.ProcessCompletions();
        Assert.Equal(["1", "2"], loader.Released.Select(released => Short(released.Asset)));
        Assert.False(database.TryGetRecord(Id(2), out _));
    }

    [Fact]
    public void LongChain_DoesNotRecurse()
    {
        Mount(Chain(Many));

        AssetHandle<Hero> top = Load(1);

        Assert.Equal(Many, _heroes.Loaded.Count);
        _database.Release(top);
        _database.ProcessCompletions();
        Assert.Equal(Enumerable.Range(1, Many), _heroes.Released.Select(released => Number(released.Asset)));
        Assert.False(_database.TryGetRecord(Id(Many), out _));
    }

    [Theory]
    [InlineData("missing", ErrorKind.NotFound)]
    [InlineData("failing", ErrorKind.Io)]
    [InlineData("back to the start", ErrorKind.InvalidData)]
    public void LongPath_KeepsTheMessageShort(string end, ErrorKind kind)
    {
        _heroes.OnLoad = (in AssetLoadContext _) => new EngineError(ErrorKind.Io, "no disk");
        Mount(Chain(Many, last: end switch { "missing" => Many + 1, "failing" => 0, _ => 1 }));

        EngineError error = _database.LoadNow<Hero>(Id(1)).Error;

        Assert.Equal(kind, error.Kind);
        Assert.InRange(error.Message.Length, 1, 4_095);
    }

    // The game asks for a dependency itself, last: that isn't a load, so it changes nothing in the order.
    [Fact]
    public void Dispose_DependantsFirst()
    {
        Mount("1:3 2:1 3: 4:");
        _database.Release(Load(4));
        _database.ProcessCompletions();
        _ = Load(2);
        _ = Load(4);
        _ = Load(3);

        _database.Dispose();

        Assert.Equal(["4 Unloaded", "4 DatabaseDisposed", "2 DatabaseDisposed", "1 DatabaseDisposed", "3 DatabaseDisposed"], Released());
    }

    [Fact]
    public void Unmount_WithADependency_Throws()
    {
        Mount("1:2 | 2: 3:");
        AssetHandle<Hero> top = Load(1);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => _database.UnmountPack(_packs[1]));

        Assert.Equal($"Pack game.bepack can't be unmounted, because its asset {Id(2)} is loaded.", refused.Message);
        _database.Release(top);
        _database.ProcessCompletions();
        _database.UnmountPack(_packs[1]);
        Assert.Equal(ErrorKind.NotFound, _database.LoadNow<Hero>(Id(1)).Error.Kind);
    }

    private static int Number(AssetId id) => Number(id.ToString());

    // A hero without a path is named after its id.
    private static int Number(Hero hero) => Number(hero.Name);

    private static int Number(string id) => int.Parse(id[^12..], CultureInfo.InvariantCulture);

    private static string Short(Hero hero) => Number(hero).ToString(CultureInfo.InvariantCulture);

    private static AssetRecord Find(AssetDatabase database, int number)
    {
        Assert.True(database.TryGetRecord(Id(number), out AssetRecord? record));
        return record;
    }

    private void AssertFailsBeforeLoading(string assets, int root, EngineError error)
    {
        Mount(assets);

        Assert.Equal(error, _database.LoadNow<Hero>(Id(root)).Error);

        Assert.Empty(_heroes.Calls);
        Assert.All(_packs, pack => Assert.Equal(0, pack.ReadLockHolds));
        Assert.All(Enumerable.Range(1, 9), number => Assert.False(_database.TryGetRecord(Id(number), out _)));
    }

    // Every loaded asset has a reference or waits for its unload.
    private void AssertNothingLeftBehind()
    {
        for (int number = 1; number <= 9; number++)
        {
            if (_database.TryGetRecord(Id(number), out AssetRecord? record))
            {
                Assert.Equal(record.References == 0, record.Pending.List is not null);
            }
        }
    }

    private AssetHandle<Hero> Load(int number) => _database.LoadNow<Hero>(Id(number)).Value;

    private AssetRecord Record(int number) => Find(_database, number);

    private IEnumerable<int> Counts(params int[] numbers) => numbers.Select(number => Record(number).References);

    // What the loader released so far, in order: "1 Unloaded".
    private IEnumerable<string> Released() => _heroes.Released.Select(released => $"{Short(released.Asset)} {released.Reason}");

    private AssetDatabase Create(Logger logger, long maxAssetBytes = 1_000, TestLoader? loader = null)
    {
        AssetDatabase database = AssetDatabase.Create(new() { Logger = logger, MaxAssetBytes = maxAssetBytes }).Value;
        database.RegisterLoader(loader ?? _heroes);
        return database;
    }

    private void Mount(string assets)
    {
        foreach (string pack in assets.Split('|'))
        {
            Mount(ReadPack(pack));
        }
    }

    private void Mount(PackEntry[] entries) => _database.MountPack(Open(entries)).ThrowIfFailed();

    private AssetPack Open(PackEntry[] entries) => Open(new MemoryStream(PackWriter.Write(entries)));

    // The test disposes the pack.
    private AssetPack Open(Stream stream)
    {
        AssetPack pack = AssetPack.Open(stream, "game.bepack").Value;
        _packs.Add(pack);
        return pack;
    }
}
