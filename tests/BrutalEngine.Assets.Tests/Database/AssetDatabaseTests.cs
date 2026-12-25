using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// The asset database's lifetime, its loaders, and the checks every member makes (docs/design/assets.md section 3).
/// </summary>
public sealed class AssetDatabaseTests : IDisposable
{
    private const string FailingId = "dddddddd-eeee-4fff-8000-222222222222";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private static readonly VfsPath _path = VfsPath.Parse("res://a.bin");

    private readonly RecordingSink _sink = new();
    private readonly Logger _logger;

    // The databases of the member rows have the first pack mounted and not the second. The third one's first asset is loaded,
    // and its second one has failed, because it depends on the second pack's.
    private readonly AssetPack _mounted = Open("mounted.bepack", TestPacks.FirstId);
    private readonly AssetPack _unmounted = Open("unmounted.bepack", TestPacks.SecondId);
    private readonly AssetPack _inUse = Open(
        "in-use.bepack", new(TestPacks.ThirdId, "BLOB", [3, 1, 2]) { Path = "a.bin" }, new(FailingId, "BLOB", []) { Dependencies = [TestPacks.SecondId] });
    private AssetHandle<BytesAsset> _loaded;
    private AssetHandle<BytesAsset> _failed;

    public AssetDatabaseTests() => _logger = new(new LoggerOptions { Sinks = [_sink] });

    // Every public instance member, read by reflection and named with its parameter types, so a new member or a new
    // overload without a case in Call fails its rows. The flag is whether the call's arguments are valid. Only a member
    // that takes an object, a handle, a path or an enum has the invalid row, with a null, a default or an undefined value: the
    // members that take an id take any.
    public static TheoryData<string, bool> Members()
    {
        TheoryData<string, bool> rows = [];
        const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        foreach (MethodInfo method in typeof(AssetDatabase).GetMethods(Declared))
        {
            rows.Add(method.ToString()!, true);
            if (method.GetParameters().Any(p => TakesNull(p.ParameterType)))
            {
                rows.Add(method.ToString()!, false);
            }
        }

        return rows;

        static bool TakesNull(Type type) =>
            (!type.IsValueType && !type.IsByRef) || type.IsEnum || type == typeof(VfsPath) || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(AssetHandle<>));
    }

    public void Dispose()
    {
        _mounted.Dispose();
        _unmounted.Dispose();
        _inUse.Dispose();
        _logger.Dispose();
    }

    [Fact]
    public void Create_ValidAndInvalidOptions()
    {
        ArgumentNullException noOptions = Assert.Throws<ArgumentNullException>(() => AssetDatabase.Create(null!));
        ArgumentNullException noLogger = Assert.Throws<ArgumentNullException>(() => AssetDatabase.Create(new() { Logger = null! }));
        Assert.Equal("options", noOptions.ParamName);
        Assert.Equal("options", noLogger.ParamName);
        Assert.Contains("AssetDatabaseOptions.Logger must not be null", noLogger.Message, StringComparison.Ordinal);

        Result<AssetDatabase> created = AssetDatabase.Create(new() { Logger = _logger });

        Assert.True(created.IsSuccess);
        using AssetDatabase database = created.Value;
        Assert.Equal(typeof(BytesLoader), LoaderType(database, "BLOB"));
        InvalidOperationException taken = Assert.Throws<InvalidOperationException>(() => database.RegisterLoader(new TestLoader("BLOB")));
        Assert.Contains($"{typeof(BytesLoader)} is registered already", taken.Message, StringComparison.Ordinal);

        // The smallest and the largest limit.
        AssetDatabase.Create(new() { Logger = _logger, MaxAssetBytes = 1 }).Value.Dispose();
        AssetDatabase.Create(new() { Logger = _logger, MaxAssetBytes = 2_147_483_591 }).Value.Dispose();
        Assert.Equal(1_610_612_736, new AssetDatabaseOptions { Logger = _logger }.MaxAssetBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2_147_483_592)]
    [InlineData(long.MaxValue)]
    public void Create_MaxAssetBytesOutOfRange_Throws(long bytes)
    {
        ArgumentOutOfRangeException refused = Assert.Throws<ArgumentOutOfRangeException>(
            () => AssetDatabase.Create(new() { Logger = _logger, MaxAssetBytes = bytes }));

        Assert.Equal(("options", bytes), (refused.ParamName, refused.ActualValue));
        Assert.Contains("AssetDatabaseOptions.MaxAssetBytes must be from 1 to Array.MaxLength (2,147,483,591)", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_WorkerCountRange()
    {
        Assert.Equal(1, new AssetDatabaseOptions { Logger = _logger }.WorkerCount);
        foreach (int count in (int[])[-1, 9])
        {
            ArgumentOutOfRangeException refused = Assert.Throws<ArgumentOutOfRangeException>(
                () => AssetDatabase.Create(new() { Logger = _logger, WorkerCount = count }));
            Assert.Equal(("options", count), (refused.ParamName, refused.ActualValue));
            Assert.StartsWith("AssetDatabaseOptions.WorkerCount must be from 0 to 8.", refused.Message, StringComparison.Ordinal);
        }

        // WorkerTests has 1 and 8.
        using AssetDatabase none = AssetDatabase.Create(new() { Logger = _logger, WorkerCount = 0 }).Value;
        Assert.Null(none.Workers);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(long.MaxValue, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(long.MinValue, false)]
    public void Create_MaxInFlightBytesRange(long bytes, bool isValid)
    {
        AssetDatabaseOptions options = new() { Logger = _logger };
        Assert.Equal(67_108_864, options.MaxInFlightBytes);
        AssetDatabase? database = null;

        Exception? refused = Record.Exception(() => database = AssetDatabase.Create(options with { MaxInFlightBytes = bytes }).Value);

        database?.Dispose();
        Assert.Equal(isValid, refused is null);
        if (!isValid)
        {
            ArgumentOutOfRangeException outOfRange = Assert.IsType<ArgumentOutOfRangeException>(refused);
            Assert.Equal(("options", bytes), (outOfRange.ParamName, outOfRange.ActualValue));
            Assert.StartsWith("AssetDatabaseOptions.MaxInFlightBytes must be at least 1.", outOfRange.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RegisterLoader_Accepts()
    {
        using AssetDatabase database = Create();

        // Every thread with every content mode, and kinds that differ only in letter case.
        AssetLoaderTraits[] traits =
        [
            default,
            new() { Thread = AssetLoadThread.OwnerThread },
            new() { Content = AssetContentMode.Stream },
            new() { Thread = AssetLoadThread.OwnerThread, Content = AssetContentMode.Stream },
        ];
        string[] kinds = ["hero", "Hero", "hEro", "TXTR"];
        foreach ((string kind, AssetLoaderTraits given) in kinds.Zip(traits))
        {
            database.RegisterLoader(new TestLoader(kind) { TraitsToGive = given });
        }

        // A loader of another asset type beside them.
        database.RegisterLoader(new MapLoader());

        foreach ((string kind, AssetLoaderTraits given) in kinds.Zip(traits))
        {
            LoaderSlot slot = Slot(database, kind);
            Assert.Equal((typeof(TestLoader), typeof(Hero), given), (slot.LoaderType, slot.AssetType, slot.Traits));
        }

        Assert.Equal((typeof(MapLoader), typeof(Map)), (Slot(database, "lmap").LoaderType, Slot(database, "lmap").AssetType));
        Assert.Equal(typeof(BytesLoader), LoaderType(database, "BLOB"));
    }

    [Theory]

    // One fault. "TILE" is taken by the test.
    [InlineData(null, 0, 0, false, true, "has no kind: its Kind is default(AssetKind).")]
    [InlineData("hero", 2, 0, false, true, "for kind hero has traits with an undefined Thread: 2.")]
    [InlineData("hero", -1, 0, false, true, "for kind hero has traits with an undefined Thread: -1.")]
    [InlineData("hero", 0, 2, false, true, "for kind hero has traits with an undefined Content: 2.")]
    [InlineData("hero", 0, -1, false, true, "for kind hero has traits with an undefined Content: -1.")]
    [InlineData("hero", 0, 0, true, false, "can't be registered for kind hero: its traits set RecreateOnDeviceLoss, which needs a graphics device")]
    [InlineData("TILE", 0, 0, false, false, "can't be registered for kind TILE: a kind has one loader, and BrutalEngine.Assets.Tests.Database.AssetDatabaseTests+MapLoader is registered already.")]

    // Two faults: the first in the order of the checks is reported, and the arguments come before the table.
    [InlineData(null, 2, 0, false, true, "has no kind")]
    [InlineData("hero", 2, 2, false, true, "undefined Thread: 2.")]
    [InlineData("hero", 0, 2, true, true, "undefined Content: 2.")]
    [InlineData("TILE", 2, 0, false, true, "undefined Thread: 2.")]
    [InlineData("TILE", 0, 2, false, true, "undefined Content: 2.")]
    [InlineData("TILE", 0, 0, true, false, "is registered already.")]
    public void RegisterLoader_Refusals(string? kind, int thread, int content, bool recreate, bool isArgument, string message)
    {
        using AssetDatabase database = Create();
        database.RegisterLoader(new MapLoader { Code = "TILE" });
        TestLoader loader = new(kind)
        {
            TraitsToGive = new() { Thread = (AssetLoadThread)thread, Content = (AssetContentMode)content, RecreateOnDeviceLoss = recreate },
        };

        Exception? refused = Record.Exception(() => database.RegisterLoader(loader));

        Assert.IsType(isArgument ? typeof(ArgumentException) : typeof(InvalidOperationException), refused);
        Assert.Equal(isArgument ? "loader" : null, (refused as ArgumentException)?.ParamName);
        Assert.StartsWith($"Asset loader {typeof(TestLoader)} ", refused.Message, StringComparison.Ordinal);
        Assert.Contains(message, refused.Message, StringComparison.Ordinal);
        Assert.Equal((1, 1), (loader.KindReads, loader.TraitsReads));

        // The table is as it was, so a good loader still gets the kind.
        Assert.Equal(typeof(MapLoader), LoaderType(database, "TILE"));
        Assert.Null(LoaderType(database, "hero"));
        database.RegisterLoader(new TestLoader("hero"));
        Assert.Equal(typeof(TestLoader), LoaderType(database, "hero"));
    }

    [Fact]
    public void RegisterLoader_Null_Throws()
    {
        using AssetDatabase database = Create();

        Assert.Equal("loader", Assert.Throws<ArgumentNullException>(() => database.RegisterLoader<Hero>(null!)).ParamName);
    }

    [Fact]
    public void RegisterLoader_ReadsTheContractOnce()
    {
        using AssetDatabase database = Create();

        // From the second read on, the loader gives a kind that is taken and traits that are refused.
        TestLoader loader = new("hero")
        {
            TraitsToGive = new() { Thread = AssetLoadThread.OwnerThread },
            LaterKind = "BLOB",
            LaterTraits = new() { Thread = (AssetLoadThread)9, RecreateOnDeviceLoss = true },
        };

        database.RegisterLoader(loader);

        Assert.Equal((1, 1), (loader.KindReads, loader.TraitsReads));
        Assert.Equal(new() { Thread = AssetLoadThread.OwnerThread }, Slot(database, "hero").Traits);
        Assert.Equal((1, 1), (loader.KindReads, loader.TraitsReads));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RegisterLoader_GetterThrows_RegistersNothing(bool kind)
    {
        using AssetDatabase database = Create();
        TimeoutException failure = new("not ready");
        TestLoader loader = kind
            ? new("hero") { OnKind = () => throw failure }
            : new("hero") { OnTraits = () => throw failure };

        Assert.Same(failure, Assert.Throws<TimeoutException>(() => database.RegisterLoader(loader)));

        Assert.Null(LoaderType(database, "hero"));
        database.RegisterLoader(new TestLoader("hero"));
        Assert.Equal(typeof(TestLoader), LoaderType(database, "hero"));
    }

    [Fact]
    public void RegisterLoader_GetterRegistersAnother_KeepsTheFirst()
    {
        using AssetDatabase database = Create();

        // Another kind: both are registered. The same kind: the inner one was first, so the outer one is refused.
        database.RegisterLoader(new TestLoader("hero") { OnTraits = () => database.RegisterLoader(new MapLoader()) });
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => database.RegisterLoader(
            new TestLoader("TILE") { OnTraits = () => database.RegisterLoader(new MapLoader { Code = "TILE" }) }));

        Assert.Contains($"{typeof(MapLoader)} is registered already", refused.Message, StringComparison.Ordinal);
        Assert.Equal(typeof(TestLoader), LoaderType(database, "hero"));
        Assert.Equal(typeof(MapLoader), LoaderType(database, "lmap"));
        Assert.Equal(typeof(MapLoader), LoaderType(database, "TILE"));
    }

    // The second row's traits are undefined and the third row's kind is taken, but the disposal is reported.
    [Theory]
    [InlineData("hero", 0)]
    [InlineData("hero", 9)]
    [InlineData("BLOB", 0)]
    public void RegisterLoader_GetterDisposesTheDatabase_Throws(string kind, int thread)
    {
        AssetDatabase database = Create();
        TestLoader loader = new(kind)
        {
            TraitsToGive = new() { Thread = (AssetLoadThread)thread },
            OnTraits = database.Dispose,
        };

        Exception? failure = Record.Exception(() => database.RegisterLoader(loader));

        Assert.Equal(typeof(AssetDatabase).FullName, Assert.IsType<ObjectDisposedException>(failure).ObjectName);
        Assert.Null(LoaderType(database, "hero"));
        Assert.Equal(typeof(BytesLoader), LoaderType(database, "BLOB"));
    }

    [Fact]
    public void LoaderSlot_PassesCallsToItsLoader()
    {
        TestLoader loader = new("hero");
        LoaderSlot slot = new LoaderSlot<Hero>(loader, new() { Content = AssetContentMode.Stream });

        Assert.Equal((typeof(TestLoader), typeof(Hero)), (slot.LoaderType, slot.AssetType));
        Assert.Equal(new() { Content = AssetContentMode.Stream }, slot.Traits);
        Assert.Equal((0, 0), (loader.KindReads, loader.TraitsReads));

        Result<object> loaded = Load(slot, "sprites/hero.png");
        Assert.Equal("sprites/hero.png", Assert.IsType<Hero>(loaded.Value).Name);
        Assert.Same(loaded.Value, Assert.Single(loader.Loaded));
        Result<object> failed = Load(slot, string.Empty);
        Assert.Equal(new EngineError(ErrorKind.InvalidData, "a hero needs a name", 7), failed.Error);

        slot.Release(loaded.Value, AssetReleaseReason.DeviceLost);
        Assert.Equal([(loader.Loaded[0], AssetReleaseReason.DeviceLost)], loader.Released);
        Assert.Throws<InvalidCastException>(() => slot.Release(new Map(), AssetReleaseReason.Unloaded));
        Assert.Single(loader.Released);
    }

    [Fact]
    public void LoaderSlot_LoaderThrows_PassesTheException()
    {
        TimeoutException failure = new("not ready");
        LoaderSlot slot = new LoaderSlot<Hero>(new TestLoader("hero") { OnCall = () => throw failure }, default);

        Assert.Same(failure, Record.Exception(() => Load(slot, "sprites/hero.png").ToResult().ThrowIfFailed()));
        Assert.Same(failure, Record.Exception(() => slot.Release(new Hero("sprites/hero.png"), AssetReleaseReason.Unloaded)));
    }

    [Fact]
    public void Dispose_LeavesPacksAndLoaders()
    {
        AssetDatabase database = Create();
        TestLoader loader = new("hero");
        database.RegisterLoader(loader);
        database.MountPack(_mounted).ThrowIfFailed();

        database.Dispose();
        Assert.Null(Record.Exception(database.Dispose));

        // The packs, the loaders and the logger are the caller's.
        byte[] content = new byte[3];
        _mounted.ReadContent(0, content).ThrowIfFailed();
        Assert.Equal([3, 1, 2], content);
        Assert.Equal(0, loader.Disposals);
        Assert.Equal("Test", _logger.CreateCategory("Test").Name);
        using AssetDatabase next = Create();
        next.RegisterLoader(loader);
        next.MountPack(_mounted).ThrowIfFailed();
    }

    [Fact]
    public void Dispose_ReleasesInReverse()
    {
        // Loaded in an order that isn't that of the ids, by two loaders, and one of the assets twice.
        AssetDatabase database = Create();
        List<string> released = [];
        Action<Hero, AssetReleaseReason> note = (hero, reason) => released.Add($"{hero.Name} {reason}");
        TestLoader first = new("hero") { OnRelease = note };
        TestLoader second = new("boss")
        {
            OnRelease = (hero, reason) =>
            {
                note(hero, reason);
                throw new TimeoutException("not ready");
            },
        };
        database.RegisterLoader(first);
        database.RegisterLoader(second);
        using AssetPack pack = Open(
            "heroes.bepack",
            new(TestPacks.FirstId, "hero", []) { Path = "a" },
            new(TestPacks.SecondId, "hero", []) { Path = "b" },
            new(TestPacks.ThirdId, "boss", []) { Path = "c" });
        database.MountPack(pack).ThrowIfFailed();
        foreach (string id in (string[])[TestPacks.SecondId, TestPacks.ThirdId, TestPacks.FirstId, TestPacks.SecondId])
        {
            _ = database.LoadNow<Hero>(AssetId.Parse(id)).Value;
        }

        database.Dispose();

        string[] expected = ["a DatabaseDisposed", "c DatabaseDisposed", "b DatabaseDisposed"];
        Assert.Equal(expected, released);
        string line = Assert.Single(_sink.Entries);
        Assert.StartsWith($"Error Assets: Asset {TestPacks.ThirdId}: its loader {typeof(TestLoader)} threw while releasing it", line, StringComparison.Ordinal);
        Assert.Contains("System.TimeoutException: not ready", line, StringComparison.Ordinal);
        Assert.Contains("   at ", line, StringComparison.Ordinal);

        // The objects are gone from the database, and a second Dispose releases nothing again.
        Assert.False(database.TryGetRecord(AssetId.Parse(TestPacks.SecondId), out _));
        database.Dispose();
        Assert.Equal(expected, released);
    }

    [Fact]
    public void Dispose_ReleasesEachOnce()
    {
        // In the order of loading: one with two references, one that waits for its unload, one that is unloaded already,
        // and one that waited for its unload and was loaded again.
        AssetDatabase database = Create();
        TestLoader loader = new("hero");
        database.RegisterLoader(loader);
        string[] ids = [TestPacks.SecondId, TestPacks.FirstId, "dddddddd-eeee-4fff-8000-111111111111", TestPacks.ThirdId];
        string[] names = ["used", "waiting", "gone", "revived"];
        using AssetPack pack = Open("heroes.bepack", [.. ids.Zip(names, (id, name) => new PackEntry(id, "hero", []) { Path = name })]);
        database.MountPack(pack).ThrowIfFailed();
        AssetHandle<Hero>[] heroes = [.. ids.Select(id => database.LoadNow<Hero>(AssetId.Parse(id)).Value)];
        database.AddReference(heroes[0]);
        database.Release(heroes[2]);
        database.ProcessCompletions();
        database.Release(heroes[3]);
        database.Release(heroes[1]);
        Assert.Equal(heroes[3], database.LoadNow<Hero>(AssetId.Parse(ids[3])).Value);

        database.Dispose();
        database.Dispose();

        Assert.Equal(
            ["gone Unloaded", "revived DatabaseDisposed", "waiting DatabaseDisposed", "used DatabaseDisposed"],
            loader.Released.Select(released => $"{released.Asset.Name} {released.Reason}"));
    }

    // A chain of three, whose loader and log both throw.
    [Fact]
    public void Dispose_LogThrows_ReleasesTheOthers()
    {
        FullSink full = new();
        using Logger logger = new(new LoggerOptions { Sinks = [full] });
        AssetDatabase database = InlineDatabase.Create(new() { Logger = logger });
        TestLoader loader = new("hero")
        {
            TraitsToGive = new() { Content = AssetContentMode.Stream },
            OnRelease = (_, _) => throw new TimeoutException("not ready"),
        };
        database.RegisterLoader(loader);
        using AssetPack pack = Open(
            "heroes.bepack",
            new(TestPacks.FirstId, "hero", []) { Path = "top", Dependencies = [TestPacks.SecondId] },
            new(TestPacks.SecondId, "hero", []) { Path = "middle", Dependencies = [TestPacks.ThirdId] },
            new(TestPacks.ThirdId, "hero", []) { Path = "bottom" });
        database.MountPack(pack).ThrowIfFailed();
        _ = database.LoadNow<Hero>(AssetId.Parse(TestPacks.FirstId)).Value;

        Exception? thrown = Record.Exception(database.Dispose);

        // The first exception itself, with its stack.
        Assert.Equal(3, full.Thrown.Count);
        Assert.Same(full.Thrown[0], thrown);
        Assert.Contains($"   at {typeof(FullSink)}.Write(", thrown!.StackTrace, StringComparison.Ordinal);
        Assert.Equal(["top", "middle", "bottom"], loader.Released.Select(released => released.Asset.Name));
        Assert.All(loader.Sources, source => Assert.Equal(ErrorKind.Unavailable, source.OpenRead().Error.Kind));
        Assert.False(database.TryGetRecord(AssetId.Parse(TestPacks.SecondId), out _));
        Assert.Null(Record.Exception(database.Dispose));
        Assert.Equal(3, loader.Released.Count);
    }

    [Fact]
    public void Dispose_DropsQueuedRequests()
    {
        AssetDatabase database = Create();
        TestLoader loader = new("hero");
        database.RegisterLoader(loader);
        using AssetPack pack = Open("heroes.bepack", new(TestPacks.FirstId, "hero", []) { Path = "loaded" }, new(TestPacks.SecondId, "hero", []));
        database.MountPack(pack).ThrowIfFailed();
        _ = database.LoadNow<Hero>(AssetId.Parse(TestPacks.FirstId)).Value;
        AssetHandle<Hero> queued = database.Load<Hero>(AssetId.Parse(TestPacks.SecondId)).Value;

        database.Dispose();

        Assert.Equal("loaded", Assert.Single(loader.Calls).Name);
        Assert.Equal("loaded", Assert.Single(loader.Released).Asset.Name);
        Assert.Empty(_sink.Entries);
        Assert.Throws<ObjectDisposedException>(() => database.GetState(queued));
        Assert.Throws<ObjectDisposedException>(database.ProcessCompletions);
    }

    [Fact]
    public void Dispose_ReleaseUsesTheDatabase_FindsItDisposed()
    {
        AssetDatabase database = CreateWithPack();
        List<Type?> thrown = [];
        bool used = false;
        TestLoader loader = new("hero") { OnRelease = (_, _) => UseTheDatabase() };
        database.RegisterLoader(loader);
        const string LastId = "dddddddd-eeee-4fff-8000-111111111111";
        using AssetPack pack = Open(
            "heroes.bepack",
            new(TestPacks.SecondId, "hero", []) { Path = "first" },
            new(LastId, "hero", []) { Path = "last" });
        database.MountPack(pack).ThrowIfFailed();
        _ = database.LoadNow<Hero>(AssetId.Parse(TestPacks.SecondId)).Value;
        _ = database.LoadNow<Hero>(AssetId.Parse(LastId)).Value;

        database.Dispose();

        // The last hero's release lets the exception escape, and the first hero is still released.
        Assert.Equal([typeof(ObjectDisposedException), typeof(ObjectDisposedException), null], thrown);
        Assert.Equal(["last", "first"], loader.Released.Select(released => released.Asset.Name));
        string line = Assert.Single(_sink.Entries);
        Assert.StartsWith($"Error Assets: Asset {LastId}: its loader {typeof(TestLoader)} threw while releasing it", line, StringComparison.Ordinal);
        Assert.Contains("System.ObjectDisposedException: ", line, StringComparison.Ordinal);

        void UseTheDatabase()
        {
            // Once: a Dispose that released the object again would call this without end.
            if (!used)
            {
                used = true;
                thrown.Add(Record.Exception(() => database.Get(_loaded))?.GetType());
                thrown.Add(Record.Exception(() => database.LoadNow<BytesAsset>(AssetId.Parse(TestPacks.ThirdId)))?.GetType());
                thrown.Add(Record.Exception(database.Dispose)?.GetType());
                _ = database.Get(_loaded);
            }
        }
    }

    // The first release finds the groups ended, although no object is released yet.
    [Fact]
    public void Dispose_EndsItsGroups()
    {
        AssetDatabase database = CreateWithPack();
        AssetGroup[] groups = [database.CreateGroup("level"), database.CreateGroup("music")];
        const string LastId = "dddddddd-eeee-4fff-8000-111111111111";
        List<string> seen = [];
        TestLoader loader = new("hero") { OnRelease = (hero, reason) => seen.Add($"{hero.Name} {reason}: {string.Join(", ", groups.Select(Describe))}") };
        database.RegisterLoader(loader);
        using AssetPack pack = Open(
            "heroes.bepack", new(TestPacks.SecondId, "hero", []) { Path = "first" }, new(LastId, "hero", []) { Path = "last" });
        database.MountPack(pack).ThrowIfFailed();
        _ = groups[0].Load<Hero>(AssetId.Parse(TestPacks.SecondId)).Value;
        _ = groups[1].Load<Hero>(AssetId.Parse(TestPacks.SecondId)).Value;
        _ = groups[1].Load<Hero>(AssetId.Parse(LastId)).Value;
        database.ProcessCompletions();
        Assert.Equal((2, "1 1 0 True none", "2 2 0 True none"), (database.GroupCount, Describe(groups[0]), Describe(groups[1])));

        database.Dispose();

        // The game disposes them afterwards, or never.
        const string Ended = "0 0 0 True BrutalEngine.Assets.AssetGroup";
        Assert.Equal([$"last DatabaseDisposed: {Ended}, {Ended}", $"first DatabaseDisposed: {Ended}, {Ended}"], seen);
        Assert.Equal(0, database.GroupCount);
        groups[1].Dispose();
        Assert.Equal((Ended, Ended), (Describe(groups[0]), Describe(groups[1])));
        Assert.Equal(2, loader.Released.Count);

        // The counts, and what a load and, for a group that has ended, a dispose of it throw.
        static string Describe(AssetGroup group)
        {
            Exception? thrown = Record.Exception(() => group.Load<Hero>(default(AssetId)));
            if (thrown is not null)
            {
                group.Dispose();
            }

            return $"{group.Count} {group.LoadedCount} {group.FailedCount} {group.IsComplete} {(thrown as ObjectDisposedException)?.ObjectName ?? "none"}";
        }
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_AfterDispose_Throw(string member, bool valid)
    {
        AssetDatabase database = CreateWithPack();
        database.Dispose();

        Exception? failure = Record.Exception(() => Call(database, member, valid));

        if (NameOf(member) == nameof(AssetDatabase.Dispose))
        {
            Assert.Null(failure);
            return;
        }

        Assert.Equal(typeof(AssetDatabase).FullName, Assert.IsType<ObjectDisposedException>(failure).ObjectName);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_OtherThread_Throw(string member, bool valid)
    {
        using AssetDatabase database = CreateWithPack();
        AssetDatabase disposed = CreateWithPack();
        disposed.Dispose();

        foreach (AssetDatabase subject in (AssetDatabase[])[database, disposed])
        {
            Exception? failure = null;
            Thread thread = new(() => failure = Record.Exception(() => Call(subject, member, valid)));
            thread.Start();

            Assert.True(thread.Join(_timeout));
            WrongThreadException e = Assert.IsType<WrongThreadException>(failure);
            Assert.Equal("AssetDatabase." + NameOf(member), e.ApiName);
            Assert.Equal(Environment.CurrentManagedThreadId, e.ExpectedThreadId);
        }

        // The refused calls did nothing, a Dispose included: on the owner thread the member still does its work, or
        // refuses its arguments.
        Exception? own = Record.Exception(() => Call(database, member, valid));
        Assert.True(valid ? own is null : own is ArgumentException, own?.ToString());
    }

    // MountPack is given the pack that is mounted, UnmountPack the one that isn't, and UnregisterLoader a kind without a loader:
    // what the database holds refuses them, but only after the thread and disposal. The exact type matters, because all three
    // exceptions are InvalidOperationExceptions.
    [Theory]
    [InlineData(nameof(AssetDatabase.MountPack), true, false)]
    [InlineData(nameof(AssetDatabase.MountPack), false, true)]
    [InlineData(nameof(AssetDatabase.MountPack), true, true)]
    [InlineData(nameof(AssetDatabase.UnmountPack), true, false)]
    [InlineData(nameof(AssetDatabase.UnmountPack), false, true)]
    [InlineData(nameof(AssetDatabase.UnmountPack), true, true)]
    [InlineData(nameof(AssetDatabase.UnregisterLoader), true, false)]
    [InlineData(nameof(AssetDatabase.UnregisterLoader), false, true)]
    [InlineData(nameof(AssetDatabase.UnregisterLoader), true, true)]
    public void PackMembers_CheckThreadAndDisposalBeforeThePacks(string member, bool otherThread, bool disposed)
    {
        using AssetDatabase database = CreateWithPack();
        if (disposed)
        {
            database.Dispose();
        }

        Exception? failure = null;
        if (otherThread)
        {
            Thread thread = new(CallMember);
            thread.Start();
            Assert.True(thread.Join(_timeout));
        }
        else
        {
            CallMember();
        }

        Assert.IsType(otherThread ? typeof(WrongThreadException) : typeof(ObjectDisposedException), failure);

        void CallMember() => failure = Record.Exception(() =>
        {
            if (member == nameof(AssetDatabase.MountPack))
            {
                database.MountPack(_mounted).ThrowIfFailed();
            }
            else if (member == nameof(AssetDatabase.UnregisterLoader))
            {
                database.UnregisterLoader(AssetKind.FromCode("hero"));
            }
            else
            {
                database.UnmountPack(_unmounted);
            }
        });
    }

    // Calls a member of Members, with arguments a database of CreateWithPack takes, or with ones the member refuses.
    private void Call(AssetDatabase database, string member, bool valid)
    {
        switch (member)
        {
            case "Void RegisterLoader[T](BrutalEngine.Assets.IAssetLoader`1[T])":
                database.RegisterLoader(valid ? new TestLoader("hero") : null!);
                break;
            case "Void UnregisterLoader(BrutalEngine.Assets.AssetKind)":
                database.UnregisterLoader(AssetKind.FromCode("lmap"));
                break;
            case "Boolean HasLoader(BrutalEngine.Assets.AssetKind)":
                Assert.True(database.HasLoader(AssetKind.Bytes));
                break;
            case "BrutalEngine.Core.Result MountPack(BrutalEngine.Assets.Packs.AssetPack)":
                database.MountPack(valid ? _unmounted : null!).ThrowIfFailed();
                break;
            case "Void UnmountPack(BrutalEngine.Assets.Packs.AssetPack)":
                database.UnmountPack(valid ? _mounted : null!);
                break;
            case "Boolean get_IsDevelopmentMode()":
                Assert.False(database.IsDevelopmentMode);
                break;
            case "Boolean Contains(BrutalEngine.Assets.AssetId)":
                Assert.True(database.Contains(AssetId.Parse(TestPacks.FirstId)));
                break;
            case "Boolean TryGetKind(BrutalEngine.Assets.AssetId, BrutalEngine.Assets.AssetKind ByRef)":
                Assert.True(database.TryGetKind(AssetId.Parse(TestPacks.FirstId), out _));
                break;
            case "BrutalEngine.Core.Result`1[BrutalEngine.Assets.AssetHandle`1[T]] LoadNow[T](BrutalEngine.Assets.AssetId)":
                Assert.Equal(_loaded, database.LoadNow<BytesAsset>(AssetId.Parse(TestPacks.ThirdId)).Value);
                break;
            case "BrutalEngine.Core.Result`1[BrutalEngine.Assets.AssetHandle`1[T]] Load[T](BrutalEngine.Assets.AssetId, BrutalEngine.Assets.AssetPriority)":
                Assert.Equal(_loaded, database.Load<BytesAsset>(AssetId.Parse(TestPacks.ThirdId), (AssetPriority)(valid ? 1 : 2)).Value);
                break;
            case "BrutalEngine.Core.Result`1[BrutalEngine.Assets.AssetHandle`1[T]] Load[T](BrutalEngine.Assets.AssetRef`1[T], BrutalEngine.Assets.AssetPriority)":
                AssetRef<BytesAsset> reference = new(AssetId.Parse(TestPacks.ThirdId));
                Assert.Equal(_loaded, database.Load(valid ? reference : default, (AssetPriority)(valid ? 1 : 2)).Value);
                break;
            case "BrutalEngine.Core.Result`1[BrutalEngine.Assets.AssetHandle`1[T]] Load[T](BrutalEngine.Platform.Vfs.VfsPath, BrutalEngine.Assets.AssetPriority)":
                Assert.Equal(_loaded, database.Load<BytesAsset>(valid ? _path : default, (AssetPriority)(valid ? 1 : 2)).Value);
                break;
            case "Boolean TryResolve(BrutalEngine.Platform.Vfs.VfsPath, BrutalEngine.Assets.AssetId ByRef)":
                Assert.True(database.TryResolve(valid ? _path : default, out _));
                break;
            case "Boolean TryGetSourcePath(BrutalEngine.Assets.AssetId, BrutalEngine.Platform.Vfs.VfsPath ByRef)":
                Assert.True(database.TryGetSourcePath(AssetId.Parse(TestPacks.ThirdId), out _));
                break;
            case "Boolean CanLoad[T](BrutalEngine.Assets.AssetId)":
                Assert.True(database.CanLoad<BytesAsset>(AssetId.Parse(TestPacks.ThirdId)));
                break;
            case "Int32 get_CatalogueCount()":
                Assert.Equal(3, database.CatalogueCount);
                break;
            case "Void GetCatalogue(System.Collections.Generic.List`1[BrutalEngine.Assets.AssetSource])":
                database.GetCatalogue(valid ? [] : null!);
                break;
            case "BrutalEngine.Graphics.GraphicsDevice get_Graphics()":
                Assert.Null(database.Graphics);
                break;
            case "BrutalEngine.Assets.AssetState GetState[T](BrutalEngine.Assets.AssetHandle`1[T])":
                Assert.Equal(AssetState.Loaded, database.GetState(valid ? _loaded : default));
                break;
            case "BrutalEngine.Core.EngineError GetError[T](BrutalEngine.Assets.AssetHandle`1[T])":
                Assert.Equal(ErrorKind.NotFound, database.GetError(valid ? _failed : default).Kind);
                break;
            case "Boolean TryGet[T](BrutalEngine.Assets.AssetHandle`1[T], T ByRef)":
                Assert.True(database.TryGet(valid ? _loaded : default, out _));
                break;
            case "Boolean TryGet[T](BrutalEngine.Assets.AssetRef`1[T], T ByRef)":
                Assert.True(database.TryGet(new AssetRef<BytesAsset>(AssetId.Parse(TestPacks.ThirdId)), out _));
                break;
            case "T Get[T](BrutalEngine.Assets.AssetHandle`1[T])":
                Assert.NotNull(database.Get(valid ? _loaded : default));
                break;
            case "BrutalEngine.Assets.AssetId GetId[T](BrutalEngine.Assets.AssetHandle`1[T])":
                Assert.Equal(AssetId.Parse(TestPacks.ThirdId), database.GetId(valid ? _loaded : default));
                break;
            case "Void AddReference[T](BrutalEngine.Assets.AssetHandle`1[T])":
                database.AddReference(valid ? _loaded : default);
                break;
            case "Void Release[T](BrutalEngine.Assets.AssetHandle`1[T])":
                database.Release(valid ? _loaded : default);
                break;
            case "Int32 GetReferenceCount[T](BrutalEngine.Assets.AssetHandle`1[T])":
                Assert.Equal(1, database.GetReferenceCount(valid ? _loaded : default));
                break;
            case "Void ProcessCompletions()":
                database.ProcessCompletions();
                break;
            case "BrutalEngine.Assets.AssetStatistics get_Statistics()":
                AssetStatistics statistics = database.Statistics;
                Assert.Equal((2, 0, 1), (statistics.Live, statistics.Loading, statistics.Failed));
                break;
            case "BrutalEngine.Assets.AssetGroup CreateGroup(System.String)":
                Assert.Equal("level", database.CreateGroup(valid ? "level" : null!).Name);
                break;
            case "Void Dispose()":
                database.Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Add a case for this member.");
        }
    }

    // "Dispose" of "Void Dispose()", and "LoadNow" of "BrutalEngine.Core.Result`1[...] LoadNow[T](...)".
    private static string NameOf(string member) => member.Split('(')[0].Split(' ')[^1].Split('[')[0].Replace("get_", null, StringComparison.Ordinal);

    private static LoaderSlot Slot(AssetDatabase database, string kind)
    {
        Assert.True(database.TryGetLoader(AssetKind.FromCode(kind), out LoaderSlot? slot), $"No loader for {kind}.");
        return slot;
    }

    private static Type? LoaderType(AssetDatabase database, string kind) =>
        database.TryGetLoader(AssetKind.FromCode(kind), out LoaderSlot? slot) ? slot.LoaderType : null;

    private static Result<object> Load(LoaderSlot slot, string name)
    {
        AssetLoadContext context = new(
            default, AssetKind.FromCode("hero"), name, [], null, [], new NoDependencies(), TestContext.Current.CancellationToken);
        return slot.Load(in context);
    }

    // A pack with one BLOB asset, whose content is the bytes 3, 1, 2.
    private static AssetPack Open(string name, string id) => Open(name, new PackEntry(id, "BLOB", [3, 1, 2]));

    private static AssetPack Open(string name, params PackEntry[] entries) =>
        AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), name).Value;

    private AssetDatabase Create() => InlineDatabase.Create(new() { Logger = _logger });

    private AssetDatabase CreateWithPack()
    {
        AssetDatabase database = Create();
        database.RegisterLoader(new MapLoader());
        database.MountPack(_mounted).ThrowIfFailed();
        database.MountPack(_inUse).ThrowIfFailed();

        // The first loads of every database give the same handles.
        _loaded = database.LoadNow<BytesAsset>(AssetId.Parse(TestPacks.ThirdId)).Value;
        _failed = database.Load<BytesAsset>(AssetId.Parse(FailingId)).Value;
        database.ProcessCompletions();
        return database;
    }

    private sealed record Map;

    /// <summary>A loader of another asset type.</summary>
    private sealed class MapLoader : IAssetLoader<Map>
    {
        public string Code { get; init; } = "lmap";

        public AssetKind Kind => AssetKind.FromCode(Code);

        public AssetLoaderTraits Traits => default;

        public Result<Map> Load(in AssetLoadContext context) => new Map();

        public void Release(Map asset, AssetReleaseReason reason)
        {
        }
    }

    private sealed class NoDependencies : AssetLoadContext.IDependencyResolver
    {
        public bool TryResolve(AssetId id, [NotNullWhen(true)] out object? asset, out Handle handle) =>
            throw new InvalidOperationException("The loader asked for a dependency.");
    }
}
