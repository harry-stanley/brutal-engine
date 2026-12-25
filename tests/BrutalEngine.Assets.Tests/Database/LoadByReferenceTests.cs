using System;
using System.IO;
using System.Linq;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Loading an asset through an <see cref="AssetRef{T}"/> (docs/design/assets.md section 3, "References and paths").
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

    private static AssetRef<T> Ref<T>(int number)
        where T : class => new(Id(number));

    private Result<AssetHandle<T>> Load<T>(bool byGroup, AssetRef<T> reference)
        where T : class => byGroup ? _group.Load(reference) : _database.Load(reference);

    private Result<AssetHandle<T>> Load<T>(bool byGroup, AssetRef<T> reference, AssetPriority priority)
        where T : class => byGroup ? _group.Load(reference, priority) : _database.Load(reference, priority);
}
