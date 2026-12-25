using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform.Vfs;
using Xunit;
using PackCompression = BrutalEngine.Assets.Tests.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>Loading assets synchronously and reading them through their handles (docs/design/assets.md section 3).</summary>
public sealed class LoadNowTests : IDisposable
{
    // Rounds of the allocation window: enough that one stray allocation per call can't hide.
    private const int AllocationRounds = 1_000;

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);

    private readonly RecordingSink _sink = new();
    private readonly Logger _logger;
    private readonly List<AssetPack> _opened = [];
    private readonly AssetDatabase _database;
    private readonly TestLoader _heroes = new("hero");
    private readonly TestLoader _streaming = new("strm") { TraitsToGive = new() { Content = AssetContentMode.Stream } };

    public LoadNowTests()
    {
        _logger = new(new LoggerOptions { Sinks = [_sink] });
        _database = Create();
        _database.RegisterLoader(_heroes);
        _database.RegisterLoader(_streaming);
    }

    public void Dispose()
    {
        _database.Dispose();
        _opened.ForEach(pack => pack.Dispose());
        _logger.Dispose();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void LoadNow_LoadsAndReads(int compression)
    {
        // The asset is in the second pack, neither first nor last there, and its content repeats, so that it compresses.
        byte[] content = [.. Enumerable.Range(0, 3_000).Select(i => (byte)(i % 7))];
        Mount(Entry(9, "BLOB", [9]));
        Mount(Entry(1, "BLOB", [1]), Entry(2, "BLOB", content) with { Compression = (PackCompression)compression }, Entry(3, "BLOB", [3]));

        AssetHandle<BytesAsset> handle = _database.LoadNow<BytesAsset>(Id(2)).Value;

        Assert.False(handle.IsNull);
        BytesAsset asset = _database.Get(handle);
        Assert.Equal(content, asset.Data.ToArray());
        Assert.True(_database.TryGet(handle, out BytesAsset? same));
        Assert.Same(asset, same);
        Assert.Equal(Id(2), _database.GetId(handle));

        // A context gives an object that depends on another its handle as a base type, which reads the same object.
        var asBase = new AssetHandle<object>(handle.Value);
        Assert.Same(asset, _database.Get(asBase));
        Assert.Equal(Id(2), _database.GetId(asBase));
    }

    [Fact]
    public void LoadNow_ContextIsComplete()
    {
        Mount(Entry(1, "hero", [3, 1, 2]) with { Path = "sprites/hero.png" }, Entry(2, "hero", []));

        AssetHandle<Hero> named = _database.LoadNow<Hero>(Id(1)).Value;
        AssetHandle<Hero> unnamed = _database.LoadNow<Hero>(Id(2)).Value;

        var kind = AssetKind.FromCode("hero");
        Assert.Equal(
            [
                new(Id(1), kind, "sprites/hero.png", "030102", false, 0, false),
                new(Id(2), kind, Id(2).ToString(), string.Empty, false, 0, false),
            ],
            _heroes.Calls);
        Assert.Same(_heroes.Loaded[0], _database.Get(named));
        Assert.Same(_heroes.Loaded[1], _database.Get(unnamed));
    }

    [Fact]
    public void LoadNow_Again_SameHandle()
    {
        AssetPack pack = Mount(Entry(1, "hero", [1]), Entry(2, "hero", [2]));
        AssetHandle<Hero> first = _database.LoadNow<Hero>(Id(1)).Value;
        AssetHandle<Hero> other = _database.LoadNow<Hero>(Id(2)).Value;

        // With the pack disposed, a load that read anything would fail.
        pack.Dispose();
        AssetHandle<Hero> again = _database.LoadNow<Hero>(Id(1)).Value;

        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
        Assert.Equal(2, _heroes.Calls.Count);
        Assert.Equal((2, 1), (References(1), References(2)));
        Assert.Equal(ErrorKind.InvalidData, _database.LoadNow<BytesAsset>(Id(1)).Error.Kind);
        Assert.Equal(2, References(1));
    }

    // Every asset but the unknown ones is wrong in each way that is checked after the one its row expects. The last way is
    // that no pack has what it depends on.
    [Theory]
    [InlineData("none", ErrorKind.NotFound, "asset 00000000-0000-0000-0000-000000000000: no mounted pack has it")]
    [InlineData("unknown", ErrorKind.NotFound, "asset 0f8fad5b-d9cb-469f-a165-708677289508: no mounted pack has it")]
    [InlineData("no loader", ErrorKind.Unsupported, "asset 0f8fad5b-d9cb-469f-a165-708677289501: no loader is registered for its kind lost")]
    [InlineData("another type", ErrorKind.InvalidData, "asset 0f8fad5b-d9cb-469f-a165-708677289502: it can't be loaded as a BrutalEngine.Assets.Loaders.BytesAsset, because the loader of its kind strm makes a BrutalEngine.Assets.Tests.Database.Hero")]
    [InlineData("a base type", ErrorKind.InvalidData, "asset 0f8fad5b-d9cb-469f-a165-708677289502: it can't be loaded as a System.Object, because the loader of its kind strm makes a BrutalEngine.Assets.Tests.Database.Hero")]
    [InlineData("too long", ErrorKind.Unsupported, "asset 0f8fad5b-d9cb-469f-a165-708677289502: its content is 5 bytes, but AssetDatabaseOptions.MaxAssetBytes is 4")]
    [InlineData("a compressed stream", ErrorKind.InvalidData, "asset 0f8fad5b-d9cb-469f-a165-708677289503: its content is compressed with Deflate, but its loader BrutalEngine.Assets.Tests.Database.TestLoader takes content as a stream, which has to be uncompressed")]
    [InlineData("a Brotli stream", ErrorKind.InvalidData, "asset 0f8fad5b-d9cb-469f-a165-708677289505: its content is compressed with Brotli, but its loader BrutalEngine.Assets.Tests.Database.TestLoader takes content as a stream, which has to be uncompressed")]
    public void LoadNow_FailsBeforeReading(string failure, ErrorKind kind, string message)
    {
        using AssetDatabase database = Create(maxAssetBytes: 4);
        database.RegisterLoader(_streaming);
        string[] dependencies = [Id(8).ToString()];
        AssetPack pack = Open(
            Entry(1, "lost", [1, 2, 3, 4, 5]) with { Dependencies = dependencies },
            Entry(2, "strm", [1, 2, 3, 4, 5]) with { Dependencies = dependencies },
            Entry(3, "strm", [1, 2, 3, 4]) with { Dependencies = dependencies, Compression = PackCompression.Deflate },
            Entry(4, "BLOB", []),
            Entry(5, "strm", [1, 2, 3, 4]) with { Dependencies = dependencies, Compression = PackCompression.Brotli });
        database.MountPack(pack).ThrowIfFailed();

        EngineError error = failure switch
        {
            "none" => database.LoadNow<Hero>(default).Error,
            "unknown" => database.LoadNow<Hero>(Id(8)).Error,
            "no loader" => database.LoadNow<BytesAsset>(Id(1)).Error,
            "another type" => database.LoadNow<BytesAsset>(Id(2)).Error,
            "a base type" => database.LoadNow<object>(Id(2)).Error,
            "too long" => database.LoadNow<Hero>(Id(2)).Error,
            "a Brotli stream" => database.LoadNow<Hero>(Id(5)).Error,
            _ => database.LoadNow<Hero>(Id(3)).Error,
        };

        Assert.Equal(new EngineError(kind, message), error);
        Assert.Empty(_streaming.Calls);
        Assert.Equal(0, pack.ReadLockHolds);
        Assert.All(Enumerable.Range(1, 5), number => Assert.False(database.TryGetRecord(Id(number), out _)));
    }

    [Fact]
    public void MaxAssetBytes_IsInclusive()
    {
        // 40 bytes that take fewer in the pack: the limit is for the size a buffer would have.
        using AssetDatabase exact = Create(maxAssetBytes: 40);
        using AssetDatabase below = Create(maxAssetBytes: 39);
        AssetPack pack = Open(Entry(1, "BLOB", new byte[40]) with { Compression = PackCompression.Deflate });
        Assert.InRange(pack.GetEntry(0).StoredLength, 1, 39);
        exact.MountPack(pack).ThrowIfFailed();
        below.MountPack(pack).ThrowIfFailed();

        Assert.Equal(40, exact.Get(exact.LoadNow<BytesAsset>(Id(1)).Value).Data.Length);
        Assert.Equal(
            new EngineError(ErrorKind.Unsupported, $"asset {Id(1)}: its content is 40 bytes, but AssetDatabaseOptions.MaxAssetBytes is 39"),
            below.LoadNow<BytesAsset>(Id(1)).Error);
    }

    [Theory]
    [InlineData("corrupt", ErrorKind.InvalidData, "damaged.bepack: entry 0 DataCrc32 ")]
    [InlineData("error", ErrorKind.InvalidData, "a hero needs a sword")]
    [InlineData("throws", ErrorKind.Unspecified, "asset 0f8fad5b-d9cb-469f-a165-708677289501: its loader BrutalEngine.Assets.Tests.Database.TestLoader threw: not ready")]
    [InlineData("null", ErrorKind.Unspecified, "asset 0f8fad5b-d9cb-469f-a165-708677289501: its loader BrutalEngine.Assets.Tests.Database.TestLoader returned null as the loaded object")]
    public void LoadNow_LoadFails_KeepsNothing(string cause, ErrorKind kind, string message)
    {
        // The pack reads this array, whose last byte is the asset's content.
        byte[] file = PackWriter.Write([Entry(1, "hero", [1])]);
        MountOver(new MemoryStream(file), "damaged.bepack");
        file[^1] ^= (byte)(cause == "corrupt" ? 0xFF : 0);
        _heroes.OnCall = cause == "throws" ? () => throw new TimeoutException("not ready") : null;
        _heroes.ResultToGive = cause switch
        {
            "error" => new EngineError(ErrorKind.InvalidData, message, 7),
            "null" => new Result<Hero>((Hero)null!),
            _ => (Result<Hero>?)null,
        };

        // The second call tries again.
        foreach (int attempt in (int[])[1, 2])
        {
            EngineError error = _database.LoadNow<Hero>(Id(1)).Error;

            Assert.Equal((kind, cause == "error" ? 7 : 0), (error.Kind, error.NativeCode));
            Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
            Assert.False(_database.TryGetRecord(Id(1), out _));
            Assert.Equal(cause == "corrupt" ? 0 : attempt, _heroes.Calls.Count);
            Assert.Equal(cause == "throws" ? attempt : 0, _sink.Entries.Count);
        }

        Assert.All(_sink.Entries, line =>
        {
            Assert.StartsWith($"Error Assets: Asset {Id(1)} failed to load, because its loader {typeof(TestLoader)} threw: System.TimeoutException: not ready", line, StringComparison.Ordinal);
            Assert.Contains($"   at {typeof(TestLoader)}.Load(", line, StringComparison.Ordinal);
        });

        // With the cause gone, the asset loads, and nothing was made that is still to be released.
        file[^1] = 1;
        _heroes.OnCall = null;
        _heroes.ResultToGive = null;
        Assert.Same(_database.Get(_database.LoadNow<Hero>(Id(1)).Value), Assert.Single(_heroes.Loaded));
        Assert.Equal(1, References(1));
        Assert.Empty(_heroes.Released);
    }

    [Fact]
    public void LoadNow_PackStreamThrows_KeepsNothing()
    {
        TrackingStream stream = new(PackWriter.Write([Entry(1, "hero", [1])]));
        MountOver(stream, "odd.bepack");
        NotSupportedException failure = new("no reads today");
        stream.BeforeRead = (_, _) => throw failure;

        Assert.Same(failure, Record.Exception(() => _database.LoadNow<Hero>(Id(1)).ToResult().ThrowIfFailed()));

        Assert.False(_database.TryGetRecord(Id(1), out _));
        stream.BeforeRead = null;
        Assert.True(_database.LoadNow<Hero>(Id(1)).IsSuccess);
        Assert.Single(_heroes.Calls);
    }

    [Fact]
    public void DisposedPack_IsUnavailable()
    {
        AssetPack pack = Mount(
            Entry(1, "hero", [1]),
            Entry(2, "hero", []),
            Entry(3, "hero", new byte[40]) with { Compression = PackCompression.Brotli },
            Entry(4, "strm", [4]));
        pack.Dispose();

        for (int number = 1; number <= 4; number++)
        {
            Assert.Equal(
                new EngineError(ErrorKind.Unavailable, $"asset {Id(number)}: its content can't be read, because its pack game.bepack, or the pack's stream, is disposed"),
                _database.LoadNow<Hero>(Id(number)).Error);
            Assert.False(_database.TryGetRecord(Id(number), out _));
        }

        Assert.Empty(_heroes.Calls);
        Assert.Empty(_streaming.Calls);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("stale")]
    [InlineData("foreign slot")]
    [InlineData("foreign type")]
    public void InvalidHandles_Throw(string invalid)
    {
        // Here, slot 0 holds bytes and nothing else is loaded. In the other database, slots 0 and 1 hold heroes.
        AssetPack pack = Mount(Entry(1, "BLOB", [1]), Entry(2, "hero", [2]), Entry(3, "hero", [3]));
        AssetHandle<BytesAsset> live = _database.LoadNow<BytesAsset>(Id(1)).Value;
        using AssetDatabase another = Create();
        another.RegisterLoader(new TestLoader("hero"));
        another.MountPack(pack).ThrowIfFailed();
        AssetHandle<Hero> sameSlot = another.LoadNow<Hero>(Id(2)).Value;
        AssetHandle<Hero> nextSlot = another.LoadNow<Hero>(Id(3)).Value;
        Assert.Equal(live.Value, sameSlot.Value);

        // The stale handle is made by hand: the live one's slot, once reused.
        AssetHandle<Hero> handle = invalid switch
        {
            "default" => default,
            "stale" => new(new Handle(live.Value.Index, live.Value.Generation + 1)),
            "foreign slot" => nextSlot,
            _ => sameSlot,
        };

        Exception?[] thrown =
        [
            Record.Exception(() => _database.TryGet(handle, out _)),
            Record.Exception(() => _database.Get(handle)),
            Record.Exception(() => _database.GetId(handle)),
            Record.Exception(() => _database.GetState(handle)),
            Record.Exception(() => _database.GetError(handle)),
        ];

        if (invalid is "stale" or "foreign slot")
        {
            Assert.All(thrown, e => Assert.Equal(handle.Value, Assert.IsType<StaleHandleException>(e).Handle));
            return;
        }

        string message = invalid == "default"
            ? "The handle is default(AssetHandle<Hero>), which names no asset."
            : $"Asset<Hero>(0:1) is a handle from another asset database: here, it is the handle of asset {Id(1)}, whose object isn't a {typeof(Hero)}.";
        Assert.All(thrown, e =>
        {
            ArgumentException refused = Assert.IsType<ArgumentException>(e);
            Assert.Equal("handle", refused.ParamName);
            Assert.StartsWith(message, refused.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void LoadNow_ManyAssets_EachKeepsItsHandle()
    {
        // Past every capacity the first loads reserve.
        int[] numbers = [.. Enumerable.Range(1, 40)];
        Mount([.. numbers.Select(i => Entry(i, "BLOB", [(byte)i]))]);

        AssetHandle<BytesAsset>[] handles = [.. numbers.Select(i => _database.LoadNow<BytesAsset>(Id(i)).Value)];

        Assert.Equal(numbers, handles.Select(handle => (int)_database.Get(handle).Data.Span[0]));
        Assert.Equal(numbers.Select(Id), handles.Select(_database.GetId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamLoader_GetsASource(bool releaseThrows)
    {
        // The releases run in the reverse order, and each still reads its own asset's content.
        List<string> readOnRelease = [];
        using AssetDatabase database = Create();
        TestLoader? loader = null;
        loader = new("strm")
        {
            TraitsToGive = new() { Content = AssetContentMode.Stream },
            OnRelease = (hero, _) =>
            {
                readOnRelease.Add(ReadAll(loader!.Sources[loader.Loaded.IndexOf(hero)]));
                if (releaseThrows)
                {
                    throw new TimeoutException("not ready");
                }
            },
        };
        database.RegisterLoader(loader);
        AssetPack pack = Open(Entry(1, "strm", [1, 2, 3]), Entry(2, "strm", [4, 5]));
        database.MountPack(pack).ThrowIfFailed();

        AssetHandle<Hero> first = database.LoadNow<Hero>(Id(1)).Value;
        _ = database.LoadNow<Hero>(Id(2)).Value;

        // Nothing is read before the loader or its object does.
        Assert.Equal(0, pack.ReadLockHolds);
        Assert.Equal([(string.Empty, true), (string.Empty, true)], loader.Calls.Select(call => (call.Data, call.HasContent)));
        Assert.Same(loader.Loaded[0], database.Get(first));
        Assert.Equal([3L, 2L], loader.Sources.Select(source => source.Length));
        Assert.Equal(["010203", "0405"], loader.Sources.Select(ReadAll));

        database.Dispose();

        Assert.Equal(["0405", "010203"], readOnRelease);
        Assert.All(loader.Sources, source => Assert.Equal(ErrorKind.Unavailable, source.OpenRead().Error.Kind));
    }

    [Theory]
    [InlineData("error")]
    [InlineData("throws")]
    [InlineData("null")]
    public void StreamLoader_Fails_EndsItsSource(string cause)
    {
        Mount(Entry(1, "strm", [1]));
        _streaming.OnCall = cause == "throws" ? () => throw new TimeoutException("not ready") : null;
        _streaming.ResultToGive = cause == "null" ? new Result<Hero>((Hero)null!) : new EngineError(ErrorKind.InvalidData, "a hero needs a sword");

        Assert.True(_database.LoadNow<Hero>(Id(1)).IsFailure);

        Assert.Equal(ErrorKind.Unavailable, Assert.Single(_streaming.Sources).OpenRead().Error.Kind);
    }

    [Fact]
    public void StreamLoader_LogFails_EndsItsSource()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [new FullSink()] });
        using AssetDatabase database = InlineDatabase.Create(new() { Logger = logger });
        database.RegisterLoader(_streaming);
        database.MountPack(Open(Entry(1, "strm", [1]))).ThrowIfFailed();
        _streaming.OnCall = () => throw new TimeoutException("not ready");

        Assert.Throws<InsufficientMemoryException>(() => database.LoadNow<Hero>(Id(1)).ToResult().ThrowIfFailed());

        Assert.Equal(ErrorKind.Unavailable, Assert.Single(_streaming.Sources).OpenRead().Error.Kind);
        Assert.False(database.TryGetRecord(Id(1), out _));
    }

    [Theory]
    [InlineData(TextlessException.Throws, TextlessException.Throws)]
    [InlineData(TextlessException.Throws, "a text")]
    [InlineData("a message", TextlessException.Throws)]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("", "a text")]
    public void LoaderExceptionWithoutText_FailsItsLoad(string? message, string? text)
    {
        Mount(Entry(1, "strm", [1]));
        _streaming.OnCall = () => throw new TextlessException(message, text);

        EngineError error = _database.LoadNow<Hero>(Id(1)).Error;

        // Whichever text is missing or can't be read, the exception's type stands in for it.
        string inError = message == "a message" ? message : typeof(TextlessException).ToString();
        string inLog = text == "a text" ? text : typeof(TextlessException).ToString();
        Assert.Equal(new EngineError(ErrorKind.Unspecified, $"asset {Id(1)}: its loader {typeof(TestLoader)} threw: {inError}"), error);
        Assert.Equal([$"Error Assets: Asset {Id(1)} failed to load, because its loader {typeof(TestLoader)} threw: {inLog}"], _sink.Entries);
        Assert.Equal(ErrorKind.Unavailable, Assert.Single(_streaming.Sources).OpenRead().Error.Kind);

        // Nothing is kept, and the database works afterwards.
        _streaming.OnCall = null;
        Assert.True(_database.LoadNow<Hero>(Id(1)).IsSuccess);
    }

    // From inside Load, the arguments are wrong as well: the loader's mistake is reported before them. And the wrong thread
    // is reported before both.
    [Theory]
    [InlineData("Load")]
    [InlineData("Load by reference")]
    [InlineData("Load by path")]
    [InlineData("LoadNow")]
    [InlineData("RegisterLoader")]
    [InlineData("UnregisterLoader")]
    [InlineData("MountPack")]
    [InlineData("UnmountPack")]
    [InlineData("Dispose")]
    [InlineData("AddReference")]
    [InlineData("Release")]
    [InlineData("ProcessCompletions")]
    [InlineData("CreateGroup")]
    public void LoaderCallingTheDatabase_Throws(string member)
    {
        var path = VfsPath.Parse("res://2.bin");
        Mount(Entry(1, "hero", [1]), Entry(2, "BLOB", [2]) with { Path = "2.bin" });
        AssetPack idle = Mount(Entry(3, "BLOB", [3]));
        AssetPack spare = Open(Entry(4, "BLOB", [4]));
        AssetHandle<BytesAsset> bytes = _database.LoadNow<BytesAsset>(Id(2)).Value;
        Exception? thrown = null;
        Exception? elsewhere = null;
        int queries = 0;
        _heroes.OnCall = () =>
        {
            thrown = Record.Exception(() => Call(valid: false));
            Thread helper = new(() => elsewhere = Record.Exception(() => Call(valid: false)));
            helper.Start();
            Assert.True(helper.Join(_timeout));
            Assert.True(_database.Contains(Id(1)));
            Assert.True(_database.TryGetKind(Id(3), out _));
            Assert.True(_database.TryGet(bytes, out BytesAsset? asset));
            Assert.Same(asset, _database.Get(bytes));
            Assert.True(_database.TryGet(new AssetRef<BytesAsset>(Id(2)), out BytesAsset? read));
            Assert.Same(asset, read);
            Assert.Equal(Id(2), _database.GetId(bytes));
            Assert.Equal(1, _database.GetReferenceCount(bytes));
            Assert.Equal(AssetState.Loaded, _database.GetState(bytes));
            Assert.True(_database.TryResolve(path, out AssetId found));
            Assert.True(_database.TryGetSourcePath(found, out VfsPath foundPath));
            Assert.Equal((Id(2), path), (found, foundPath));
            Assert.True(_database.CanLoad<BytesAsset>(Id(3)));
            List<AssetSource> all = [];
            _database.GetCatalogue(all);
            Assert.Equal((3, 3), (all.Count, _database.CatalogueCount));
            Assert.Null(_database.Graphics);
            Assert.True(_database.HasLoader(AssetKind.Bytes));
            queries++;
        };

        AssetHandle<Hero> hero = _database.LoadNow<Hero>(Id(1)).Value;

        string api = $"AssetDatabase.{member.Split(' ')[0]}";
        Assert.Equal(
            $"{api} was called by a loader, but a loader can't change the asset database that is calling it.",
            Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Equal(api, Assert.IsType<WrongThreadException>(elsewhere).ApiName);
        Assert.Same(Assert.Single(_heroes.Loaded), _database.Get(hero));
        Assert.Equal((1, 1, 1), (References(1), References(2), queries));

        // Once the load is over, the member works.
        _heroes.OnCall = null;
        Call(valid: true);

        void Call(bool valid)
        {
            switch (member)
            {
                case "Load":
                    _database.Load<BytesAsset>(Id(2), (AssetPriority)(valid ? 0 : 9)).ToResult().ThrowIfFailed();
                    break;
                case "Load by reference":
                    _database.Load(new AssetRef<BytesAsset>(valid ? Id(2) : default)).ToResult().ThrowIfFailed();
                    break;
                case "Load by path":
                    _database.Load<BytesAsset>(valid ? path : default).ToResult().ThrowIfFailed();
                    break;
                case "LoadNow":
                    _database.LoadNow<BytesAsset>(valid ? Id(2) : default).ToResult().ThrowIfFailed();
                    break;
                case "RegisterLoader":
                    _database.RegisterLoader(valid ? new TestLoader("boss") : null!);
                    break;
                case "UnregisterLoader":
                    if (valid)
                    {
                        _database.RegisterLoader(new TestLoader("boss"));
                    }

                    _database.UnregisterLoader(AssetKind.FromCode("boss"));
                    break;
                case "MountPack":
                    _database.MountPack(valid ? spare : null!).ThrowIfFailed();
                    break;
                case "UnmountPack":
                    _database.UnmountPack(valid ? idle : null!);
                    break;
                case "AddReference":
                    _database.AddReference(valid ? bytes : default);
                    break;
                case "Release":
                    _database.Release(valid ? bytes : default);
                    break;
                case "ProcessCompletions":
                    _database.ProcessCompletions();
                    break;
                case "CreateGroup":
                    _database.CreateGroup(valid ? "level" : null!).Dispose();
                    break;
                default:
                    _database.Dispose();
                    break;
            }
        }
    }

    [Fact]
    public void LoaderCallingTheDatabase_LetsItEscape_FailsItsLoad()
    {
        Mount(Entry(1, "hero", [1]), Entry(2, "hero", [2]));
        _heroes.OnCall = () => _ = _database.LoadNow<Hero>(Id(2)).Value;

        EngineError error = _database.LoadNow<Hero>(Id(1)).Error;

        const string Refusal = "AssetDatabase.LoadNow was called by a loader, but a loader can't change the asset database that is calling it.";
        Assert.Equal(
            new EngineError(ErrorKind.Unspecified, $"asset {Id(1)}: its loader {typeof(TestLoader)} threw: {Refusal}"), error);
        Assert.Contains($"System.InvalidOperationException: {Refusal}", Assert.Single(_sink.Entries), StringComparison.Ordinal);
        Assert.Single(_heroes.Calls);
        Assert.False(_database.TryGetRecord(Id(1), out _));

        // The database works afterwards.
        _heroes.OnCall = null;
        Assert.True(_database.LoadNow<Hero>(Id(2)).IsSuccess);
        Assert.True(_database.LoadNow<Hero>(Id(1)).IsSuccess);
    }

    [Fact]
    public void Readers_DoNotAllocate()
    {
        Mount(Entry(1, "BLOB", [1, 2]), Entry(2, "hero", [2]));
        AssetHandle<BytesAsset> bytes = _database.LoadNow<BytesAsset>(Id(1)).Value;
        AssetHandle<Hero> hero = _database.LoadNow<Hero>(Id(2)).Value;
        AssetId[] ids = [Id(1), Id(2)];
        _ = Exercise(bytes, hero, ids, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = Exercise(bytes, hero, ids, AllocationRounds);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Per round: 2 bytes twice, the name's 36 characters twice, and the two ids.
        Assert.Equal(AllocationRounds * (4L + 72L + 2L), checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private long Exercise(AssetHandle<BytesAsset> bytes, AssetHandle<Hero> hero, AssetId[] ids, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            checksum += _database.TryGet(bytes, out BytesAsset? asset) ? asset.Data.Length : 0;
            checksum += _database.TryGet(hero, out Hero? loaded) ? loaded.Name.Length : 0;
            checksum += _database.Get(bytes).Data.Length + _database.Get(hero).Name.Length;
            checksum += _database.GetId(bytes) == ids[0] ? 1 : 0;
            checksum += _database.GetId(hero) == ids[1] ? 1 : 0;
        }

        return checksum;
    }

    private static string ReadAll(AssetContentSource source)
    {
        using Stream stream = source.OpenRead().Value;
        byte[] content = new byte[stream.Length];
        stream.ReadExactly(content);
        return Convert.ToHexString(content);
    }

    private int References(int number)
    {
        Assert.True(_database.TryGetRecord(Id(number), out AssetRecord? record));
        return record.References;
    }

    private AssetDatabase Create(long? maxAssetBytes = null)
    {
        AssetDatabaseOptions options = new() { Logger = _logger };
        return InlineDatabase.Create(maxAssetBytes is long bytes ? options with { MaxAssetBytes = bytes } : options);
    }

    // Opens a pack of the entries over game.bepack, which the test disposes, and mounts it.
    private AssetPack Mount(params PackEntry[] entries)
    {
        AssetPack pack = Open(entries);
        _database.MountPack(pack).ThrowIfFailed();
        return pack;
    }

    private AssetPack Open(params PackEntry[] entries) => Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack");

    private AssetPack Open(Stream stream, string name)
    {
        AssetPack pack = AssetPack.Open(stream, name).Value;
        _opened.Add(pack);
        return pack;
    }

    private void MountOver(Stream stream, string name) => _database.MountPack(Open(stream, name)).ThrowIfFailed();

    private static PackEntry Entry(int number, string kind, byte[] content) => new(Id(number).ToString(), kind, content);

    // The ids sort by number, so a pack's entries are in the order of theirs.
    private static AssetId Id(int number) => AssetId.Parse($"0f8fad5b-d9cb-469f-a165-7086772895{number:00}");
}
