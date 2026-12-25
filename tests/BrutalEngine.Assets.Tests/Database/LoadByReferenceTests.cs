using System;
using System.IO;
using System.Linq;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Loading and reading an asset through an <see cref="AssetRef{T}"/> (docs/design/assets.md section 3, "References and paths").
/// The thread, the disposal and a running loader are in the member rows of <see cref="AssetDatabaseTests"/>,
/// <see cref="AssetGroupTests"/> and <see cref="LoadNowTests"/>.
/// </summary>
public sealed class LoadByReferenceTests : IDisposable
{
    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly AssetPack _pack;
    private readonly AssetDatabase _database;
    private readonly AssetGroup _group;
    private readonly TestLoader _heroes = new("hero");

    // Assets 1 to 3 are heroes. No loader is registered for asset 4. Asset 5 is a BLOB.
    public LoadByReferenceTests()
    {
        PackEntry[] entries =
        [
            .. Enumerable.Range(1, 3).Select(number => Entry(number, "hero") with { Path = $"{number}" }),
            Entry(4, "lost"),
            Entry(5, "BLOB"),
        ];
        _pack = AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack").Value;
        _database = InlineDatabase.Create(new() { Logger = _logger });
        _database.RegisterLoader(_heroes);
        _database.MountPack(_pack).ThrowIfFailed();
        _group = _database.CreateGroup("level");
    }

    public void Dispose()
    {
        _database.Dispose();
        _pack.Dispose();
        _logger.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_IsLoadById(bool byGroup)
    {
        // By reference at the priority it has by itself, by id, and by reference at a higher one.
        AssetHandle<Hero> first = Load(byGroup, Ref<Hero>(1)).Value;
        _ = _database.Load<Hero>(Id(2)).Value;
        AssetHandle<Hero> third = Load(byGroup, Ref<Hero>(3), AssetPriority.High).Value;
        Assert.Equal((byGroup ? 2 : 0, 3), (_group.Count, _database.Statistics.Live));

        _database.ProcessCompletions();
        Assert.Equal(["3", "1", "2"], _heroes.Calls.Select(call => call.Name));
        Assert.Equal("1", _database.Get(first).Name);

        // The same handle by id, and one reference for each load, or one for the group.
        Assert.Equal(first, byGroup ? _group.Load<Hero>(Id(1)).Value : _database.Load<Hero>(Id(1)).Value);
        Assert.Equal(first, Load(byGroup, Ref<Hero>(1)).Value);
        Assert.Equal((byGroup ? 1 : 3, 1), (_database.GetReferenceCount(first), _database.GetReferenceCount(third)));
        Assert.Equal((byGroup ? 2 : 0, 3), (_group.Count, _database.Statistics.Live));

        ArgumentOutOfRangeException refused = Assert.Throws<ArgumentOutOfRangeException>(() => Load(byGroup, Ref<Hero>(1), (AssetPriority)2));
        Assert.Equal("priority", refused.ParamName);
    }

    // For assets 1 and 2, which the group doesn't have yet, and for asset 3, which it has.
    [Fact]
    public void Load_ByAGroup_PassesThePriorityOn()
    {
        _ = _group.Load(Ref<Hero>(1), AssetPriority.Low).Value;
        _ = _group.Load(Ref<Hero>(2)).Value;
        _ = _group.Load(Ref<Hero>(3), AssetPriority.Low).Value;
        _ = _group.Load(Ref<Hero>(3), AssetPriority.High).Value;

        _database.ProcessCompletions();

        Assert.Equal(["3", "2", "1"], _heroes.Calls.Select(call => call.Name));
    }

    // An asset keeps the place of its first load in the group, whichever overload loads it first and which one again. The
    // group's Dispose, which gives the reference of the last asset back first, shows the order.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_ByAGroup_BothOverloadsGiveTheSamePlace(bool isReferenceFirst)
    {
        AssetHandle<Hero> first = LoadEither(1, isReferenceFirst);
        AssetHandle<Hero> second = LoadEither(2, isReferenceFirst);
        Assert.Equal(first, LoadEither(1, !isReferenceFirst));
        Assert.Equal((2, 1, 1), (_group.Count, _database.GetReferenceCount(first), _database.GetReferenceCount(second)));
        _database.ProcessCompletions();

        _group.Dispose();
        _database.ProcessCompletions();

        Assert.Equal(["2", "1"], _heroes.Released.Select(released => released.Asset.Name));

        AssetHandle<Hero> LoadEither(int number, bool byReference) =>
            (byReference ? _group.Load(Ref<Hero>(number)) : _group.Load<Hero>(Id(number))).Value;
    }

    // With a valid priority, and with an undefined one, which is reported second.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 9)]
    [InlineData(true, 9)]
    public void Load_None_Throws(bool byGroup, int priority)
    {
        AssetHandle<Hero> hero = Load(byGroup, Ref<Hero>(1)).Value;
        AssetStatistics before = _database.Statistics;

        foreach (AssetRef<Hero> none in (AssetRef<Hero>[])[default, new(default)])
        {
            ArgumentException refused = Assert.Throws<ArgumentException>(() => Load(byGroup, none, (AssetPriority)priority));
            Assert.Equal("reference", refused.ParamName);
            Assert.StartsWith("The reference is AssetRef<Hero>(none), which names no asset.", refused.Message, StringComparison.Ordinal);
        }

        Assert.Equal((before, byGroup ? 1 : 0), (_database.Statistics, _group.Count));
        Assert.Equal(1, _database.GetReferenceCount(hero));

        // A none id isn't the caller's mistake: it is one that no pack has.
        Assert.Equal(ErrorKind.NotFound, _database.Load<Hero>(default(AssetId)).Error.Kind);
        Assert.Equal(ErrorKind.NotFound, _group.Load<Hero>(default(AssetId)).Error.Kind);
    }

    // The error is that of a load by the same id, and nothing is loaded or counted.
    [Theory]
    [InlineData("unknown id", ErrorKind.NotFound)]
    [InlineData("no loader", ErrorKind.Unsupported)]
    [InlineData("another type", ErrorKind.InvalidData)]
    [InlineData("a base type", ErrorKind.InvalidData)]
    public void Load_Unresolved_Fails(string reason, ErrorKind kind)
    {
        foreach (bool byGroup in (bool[])[false, true])
        {
            (EngineError byReference, EngineError byId) = reason switch
            {
                "unknown id" => Errors<Hero>(99),
                "no loader" => Errors<Hero>(4),
                "another type" => Errors<BytesAsset>(1),
                _ => Errors<object>(1),
            };

            Assert.Equal(kind, byReference.Kind);
            Assert.Equal(byId, byReference);
            Assert.Equal((0, 0), (_group.Count, _database.Statistics.Live));

            (EngineError ByReference, EngineError ById) Errors<T>(int number)
                where T : class => (Load(byGroup, Ref<T>(number)).Error, _database.Load<T>(Id(number)).Error);
        }
    }

    // Whether it finds the object, which is that of the handle then. It throws in no state, and changes nothing.
    [Theory]
    [InlineData("none", false)]
    [InlineData("unknown", false)]
    [InlineData("never loaded", false)]
    [InlineData("loading", false)]
    [InlineData("loaded", true)]
    [InlineData("failed", false)]
    [InlineData("released, not unloaded", true)]
    [InlineData("unloaded", false)]
    [InlineData("unloaded, and loaded again", true)]
    [InlineData("released before it loaded", false)]
    public void TryGet_ByState(string state, bool isFound)
    {
        AssetRef<Hero> reference = state == "none" ? default : Ref<Hero>(state == "unknown" ? 99 : 1);
        AssetHandle<Hero> hero = default;

        // Another asset is loaded all the time.
        _ = _database.LoadNow<Hero>(Id(2)).Value;
        if (state is not ("none" or "unknown" or "never loaded"))
        {
            _heroes.ResultToGive = state == "failed" ? new EngineError(ErrorKind.Io, "no disk") : null;
            hero = _database.Load<Hero>(Id(1)).Value;
        }

        if (state is not ("loading" or "released before it loaded"))
        {
            _database.ProcessCompletions();
        }

        if (state.StartsWith("released", StringComparison.Ordinal) || state.StartsWith("unloaded", StringComparison.Ordinal))
        {
            _database.Release(hero);
        }

        if (state.StartsWith("unloaded", StringComparison.Ordinal) || state == "released before it loaded")
        {
            _database.ProcessCompletions();
        }

        if (state == "unloaded, and loaded again")
        {
            hero = _database.LoadNow<Hero>(Id(1)).Value;
        }

        int references = _database.TryGetRecord(Id(1), out AssetRecord? record) ? record.References : -1;
        AssetStatistics before = _database.Statistics;

        Assert.Equal(isFound, _database.TryGet(reference, out Hero? asset));

        Assert.Same(isFound ? _database.Get(hero) : null, asset);
        Assert.Equal(before, _database.Statistics);
        Assert.Equal(references, _database.TryGetRecord(Id(1), out record) ? record.References : -1);
    }

    // The object decides, not the type that the loader is registered with, which only a load asks for.
    [Fact]
    public void TryGet_ByType()
    {
        BytesAsset bytes = _database.Get(_database.LoadNow<BytesAsset>(Id(5)).Value);

        Assert.False(_database.TryGet(Ref<Hero>(5), out Hero? hero));
        Assert.Null(hero);
        Assert.True(_database.TryGet(Ref<BytesAsset>(5), out BytesAsset? asset));
        Assert.Same(bytes, asset);
        Assert.True(_database.TryGet(Ref<object>(5), out object? read));
        Assert.Same(bytes, read);
    }

    // No warm-up: the first calls count too.
    [Fact]
    public void TryGet_DoesNotAllocate()
    {
        _ = _database.LoadNow<Hero>(Id(1)).Value;
        _ = _database.LoadNow<BytesAsset>(Id(5)).Value;
        _ = _database.Load<Hero>(Id(2)).Value;
        AssetRef<Hero>[] misses = [default, Ref<Hero>(99), Ref<Hero>(3), Ref<Hero>(2), Ref<Hero>(5)];
        AssetRef<Hero> hit = Ref<Hero>(1);
        int found = 0;

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            found += _database.TryGet(hit, out Hero? hero) && hero.Name.Length == 1 ? 1 : 0;
            foreach (AssetRef<Hero> miss in misses)
            {
                found += _database.TryGet(miss, out _) ? 1_000_000 : 0;
            }
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((0, 1_000), (allocated, found));
    }

    private static AssetRef<T> Ref<T>(int number)
        where T : class => new(Id(number));

    private Result<AssetHandle<T>> Load<T>(bool byGroup, AssetRef<T> reference)
        where T : class => byGroup ? _group.Load(reference) : _database.Load(reference);

    private Result<AssetHandle<T>> Load<T>(bool byGroup, AssetRef<T> reference, AssetPriority priority)
        where T : class => byGroup ? _group.Load(reference, priority) : _database.Load(reference, priority);
}
