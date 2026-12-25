using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Loaders;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// The assets of the sidecars at <c>res://</c>, which a database in development mode finds when it is created
/// (docs/design/assets.md section 7, "Sources").
/// </summary>
public sealed partial class SourceCatalogueTests : IDisposable
{
    private const int Io = 5;

    private readonly SourceRig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public void Create_CataloguesSidecars()
    {
        _rig.AddSource("hero.png", (Id(1), "TXTR"), (Id(2), "anim")).AddSource("ui/deep/a.txt", (Id(3), "BLOB")).AddSource("part.png");

        using (AssetDatabase database = AssetDatabase.Create(_rig.Options).Value)
        {
            Assert.True(database.IsDevelopmentMode);
            Assert.Equal(["TXTR", "anim", "BLOB", null], Kinds(database, 1, 2, 3, 4));
            Assert.Equal(new AssetStatistics(), database.Statistics);
        }

        // Once each. Nothing is imported yet, and there is nothing to report.
        Assert.Equal(["hero.png.meta", "part.png.meta", "ui/deep/a.txt.meta"], _rig.Importer.Read);
        Assert.Empty(_rig.Importer.Imports);
        Assert.Empty(_rig.Sink.Entries);
        Assert.Same(_rig.Files, _rig.Importer.Files);
        Assert.Equal(0, _rig.Importer.Disposals);

        // Files alone change nothing: it is the importer that makes the mode.
        using AssetDatabase release = AssetDatabase.Create(_rig.Options with { Importer = null }).Value;
        Assert.False(release.IsDevelopmentMode);
        Assert.Equal([null], Kinds(release, 1));
        Assert.Equal(3, _rig.Importer.Read.Count);
    }

    [Fact]
    public void EmptyFolder_IsDevelopmentModeToo()
    {
        using AssetDatabase database = AssetDatabase.Create(_rig.Options).Value;

        Assert.True(database.IsDevelopmentMode);
        Assert.Empty(_rig.Sink.Entries);
    }

    // What is wrong, and the exception or the error that comes of it. The database would have two threads and a device.
    [Theory]
    [InlineData("no files", nameof(ArgumentException))]
    [InlineData("no files, and too many workers", nameof(ArgumentOutOfRangeException))]
    [InlineData("nothing at res://", nameof(ErrorKind.NotFound))]
    [InlineData("res:// can't be listed", nameof(ErrorKind.Io))]
    [InlineData("the file system throws", nameof(TimeoutException))]
    [InlineData("the logger is disposed", nameof(ObjectDisposedException))]
    [InlineData("the log is full", nameof(InsufficientMemoryException))]
    [InlineData("nothing", "")]
    public void Create_InvalidOrFailing_StartsNothing(string problem, string expected)
    {
        using DeviceRig device = new();
        using Logger full = new(new LoggerOptions { Sinks = [new FullSink()] });
        List<Thread> started = [];
        AssetDatabaseOptions options = _rig.AddSource("a.png", (Id(1), "BLOB")).Options with { Graphics = device.Device, WorkerCount = 2 };
        switch (problem)
        {
            case "no files":
                options = options with { Files = null };
                break;
            case "no files, and too many workers":
                options = options with { Files = null, WorkerCount = 9 };
                break;
            case "nothing at res://":
                _ = _rig.Files.Unmount("res");
                break;
            case "res:// can't be listed":
                _rig.Folder.Listing = _ => new EngineError(ErrorKind.Io, "bad disk", Io);
                break;
            case "the file system throws":
                _rig.Folder.Listing = _ => throw new TimeoutException();
                break;
            case "the logger is disposed":
                _rig.Logger.Dispose();
                break;
            case "the log is full":
                _rig.Add("no sidecar.txt");
                options = options with { Logger = full };
                break;
        }

        Result<AssetDatabase>? created = null;
        Exception? thrown = Record.Exception(() => created = AssetDatabase.CreateWith(options, thread =>
        {
            started.Add(thread);
            thread.Start();
        }));

        // The first owner is the rig's own database.
        bool isCreated = expected.Length == 0;
        Assert.Equal(expected, thrown?.GetType().Name ?? (created!.Value.TryGetError(out EngineError error) ? error.Kind.ToString() : ""));
        Assert.Equal((isCreated ? 2 : 0, isCreated ? 2 : 1), (started.Count, device.Owners));
        if (thrown is ArgumentException refused && problem.StartsWith("no files", StringComparison.Ordinal))
        {
            Assert.Equal("options", refused.ParamName);
            Assert.Contains(problem == "no files" ? "AssetDatabaseOptions.Files must not be null when there is an Importer." : "WorkerCount", refused.Message, StringComparison.Ordinal);
        }

        if (expected == nameof(ErrorKind.Io))
        {
            Assert.Equal(new EngineError(ErrorKind.Io, "bad disk", Io), created!.Value.Error);
        }

        if (isCreated)
        {
            created!.Value.Value.Dispose();
        }
    }

    // Sidecar b declares asset 2 and what the row says. The ones around it, and the log line.
    [Theory]
    [InlineData("fails", "no such version")]
    [InlineData("throws", "BrutalEngine.Assets.Tests.Database.FakeImporter threw: System.TimeoutException: too late")]
    [InlineData("throws a cancellation", "BrutalEngine.Assets.Tests.Database.FakeImporter threw: System.OperationCanceledException: ")]
    [InlineData("throws without a text", "BrutalEngine.Assets.Tests.Database.FakeImporter threw: BrutalEngine.Assets.Tests.Database.TextlessException")]
    [InlineData("null", "BrutalEngine.Assets.Tests.Database.FakeImporter returned null")]
    [InlineData("a list that throws", "BrutalEngine.Assets.Tests.Database.FakeImporter threw: System.NotSupportedException: no list")]
    [InlineData("no id", "BrutalEngine.Assets.Tests.Database.FakeImporter gave an asset without an id or a kind, or of another source: AssetSource { Id = 00000000-0000-0000-0000-000000000000, Kind = BLOB, SourcePath = res://b.png }")]
    [InlineData("no kind", "FakeImporter gave an asset without an id or a kind, or of another source: AssetSource { Id = 0f8fad5b-d9cb-469f-a165-000000000009, Kind = ")]
    [InlineData("another source", "SourcePath = res://B.png }")]
    [InlineData("no source", "SourcePath =  }")]
    public void BrokenSidecar_IsSkipped(string problem, string reason)
    {
        _rig.AddSource("a.png", (Id(1), "BLOB")).AddSource("b.png").AddSource("c.png", (Id(3), "BLOB"));
        AssetSource good = new(Id(2), AssetKind.Bytes, SourceRig.Path("b.png"));
        AssetSource other = good with { Id = Id(9) };
        _rig.Importer.Sidecars["b.png.meta"] = () => problem switch
        {
            "fails" => new EngineError(ErrorKind.Unsupported, reason),
            "throws" => throw new TimeoutException("too late"),
            "throws a cancellation" => throw new OperationCanceledException(),
            "throws without a text" => throw new TextlessException(TextlessException.Throws, TextlessException.Throws),
            "null" => new Result<IReadOnlyList<AssetSource>>(value: null!),
            "a list that throws" => new BrokenList(good),
            "no id" => new[] { good, other with { Id = default } },
            "no kind" => new[] { good, other with { Kind = default } },
            "another source" => new[] { good, other with { SourcePath = SourceRig.Path("B.png") } },
            _ => new[] { good, other with { SourcePath = default } },
        };

        using AssetDatabase database = AssetDatabase.Create(_rig.Options).Value;

        Assert.Equal(["BLOB", null, "BLOB", null], Kinds(database, 1, 2, 3, 9));
        Assert.Equal(["a.png.meta", "b.png.meta", "c.png.meta"], _rig.Importer.Read);
        string line = Assert.Single(_rig.Sink.Entries);
        Assert.StartsWith("Error Assets: res://b.png.meta: the assets of this sidecar aren't loaded: ", line, StringComparison.Ordinal);
        Assert.Contains(reason, line, StringComparison.Ordinal);
    }

    // 1,024 characters of what the exception says, or one less when that would end in half a character.
    [Theory]
    [InlineData("x", 1_024)]
    [InlineData("\U0001F600", 1_023)]
    public void LongException_IsCut(string end, int length)
    {
        string text = new string('a', 1_023) + end + "bbb";
        _rig.AddSource("a.png");
        _rig.Importer.Sidecars["a.png.meta"] = () => throw new TextlessException("short", text);

        AssetDatabase.Create(_rig.Options).Value.Dispose();

        Assert.EndsWith($" threw: {text[..length]}", Assert.Single(_rig.Sink.Entries), StringComparison.Ordinal);
    }

    // Asset 2 is in both sidecars, and in a pack. Its kind is that of the first one.
    [Fact]
    public void DuplicateId_FailsToLoad()
    {
        using AssetPack pack = Open(Entry(2, "BLOB"), Entry(4, "BLOB", 2));
        _rig.AddSource("b.png", (Id(2), "TXTR"), (Id(3), "BLOB")).AddSource("a.png", (Id(1), "BLOB"), (Id(2), "BLOB"));
        _rig.Importer.Assets[Id(1)] = _rig.Importer.Assets[Id(3)] = _ => new ImportedAsset { Data = new byte[] { 7 } };
        using AssetDatabase database = AssetDatabase.Create(_rig.Options).Value;
        string found = "is declared 2 times: in res://a.png.meta, res://b.png.meta";
        Assert.Equal([$"Error Assets: Asset {Id(2)} can't be loaded, because it {found}"], _rig.Sink.Entries);
        Assert.Equal(["BLOB", "BLOB", "BLOB"], Kinds(database, 1, 2, 3));
        database.MountPack(pack).ThrowIfFailed();

        AssetHandle<BytesAsset> handle = database.Load<BytesAsset>(Id(2)).Value;
        AssetHandle<BytesAsset> dependant = database.Load<BytesAsset>(Id(4)).Value;
        database.ProcessCompletions();

        EngineError error = new(ErrorKind.InvalidData, $"asset {Id(2)}: it {found}");
        Assert.Equal(error, database.GetError(handle));
        Assert.Equal(new EngineError(ErrorKind.InvalidData, $"dependency {Id(2)} failed: {error.Message}"), database.GetError(dependant));
        Assert.Equal(error, database.LoadNow<BytesAsset>(Id(2)).Error);

        // The other assets of the two sources have nothing to do with it.
        Assert.True(database.LoadNow<BytesAsset>(Id(1)).IsSuccess);
        Assert.True(database.LoadNow<BytesAsset>(Id(3)).IsSuccess);
        Assert.Equal([Id(1), Id(3)], _rig.Importer.Imports.Select(request => request.Source.Id));
    }

    // The number of sidecars that declare the asset, 0 for one that declares it twice, and what the line names.
    [Theory]
    [InlineData(0, "2 times: in res://s0.png.meta, res://s0.png.meta")]
    [InlineData(8, "8 times: in res://s0.png.meta, res://s1.png.meta, res://s2.png.meta, res://s3.png.meta, res://s4.png.meta, res://s5.png.meta, res://s6.png.meta, res://s7.png.meta")]
    [InlineData(9, "9 times: in res://s0.png.meta, res://s1.png.meta, res://s2.png.meta, res://s3.png.meta, res://s4.png.meta, res://s5.png.meta, res://s6.png.meta, res://s7.png.meta and 1 more")]
    public void DuplicateId_NamesEightSidecars(int count, string found)
    {
        _rig.AddSource("s0.png", count == 0 ? [(Id(1), "BLOB"), (Id(1), "BLOB")] : [(Id(1), "BLOB")]);
        for (int i = 1; i < count; i++)
        {
            _rig.AddSource($"s{i}.png", (Id(1), "BLOB"));
        }

        using AssetDatabase database = AssetDatabase.Create(_rig.Options).Value;

        Assert.Equal([$"Error Assets: Asset {Id(1)} can't be loaded, because it is declared {found}"], _rig.Sink.Entries);
        Assert.Equal(new EngineError(ErrorKind.InvalidData, $"asset {Id(1)}: it is declared {found}"), database.LoadNow<BytesAsset>(Id(1)).Error);
    }

    // The pack has assets 1 and 2 as other kinds than the source has them. It is mounted before anything asks for the source, or
    // while that has a handle.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Source_ShadowsThePack(bool hasHandle)
    {
        using AssetPack pack = Open(Entry(1, "hero"), Entry(2, "hero"), Entry(3, "BLOB"));
        _rig.AddSource("a.png", (Id(1), "BLOB"), (Id(2), "anim"));
        using AssetDatabase database = AssetDatabase.Create(_rig.Options).Value;
        AssetHandle<BytesAsset> handle = hasHandle ? database.Load<BytesAsset>(Id(1)).Value : default;

        database.MountPack(pack).ThrowIfFailed();

        Assert.Equal(["BLOB", "anim", "BLOB"], Kinds(database, 1, 2, 3));
        Assert.Equal(
            [
                $"Debug Assets: Asset {Id(1)} comes from its source res://a.png, and not from game.bepack.",
                $"Debug Assets: Asset {Id(2)} comes from its source res://a.png, and not from game.bepack.",
            ],
            _rig.Sink.Entries);

        // An asset with a handle would keep the pack mounted, if it were the pack's.
        Assert.Equal(hasHandle, database.Load<BytesAsset>(Id(1)).Value == handle);
        database.UnmountPack(pack);
        Assert.Equal(["BLOB", "anim", null], Kinds(database, 1, 2, 3));
        _rig.Importer.Assets[Id(1)] = _ => new ImportedAsset { Data = new byte[] { 4, 2 } };
        Assert.Equal([4, 2], database.Get(database.LoadNow<BytesAsset>(Id(1)).Value).Data.ToArray());
    }

    [Fact]
    public void Source_KeepsTheRulesOfMounting()
    {
        using AssetPack pack = Open(Entry(1, "BLOB"), Entry(2, "BLOB"));
        using AssetPack other = AssetPack.Open(new MemoryStream(PackWriter.Write([Entry(1, "BLOB")])), "other.bepack").Value;
        _rig.AddSource("a.png", (Id(1), "BLOB"));
        using AssetDatabase database = AssetDatabase.Create(_rig.Options).Value;
        database.MountPack(pack).ThrowIfFailed();

        // Two packs with the same asset clash all the same.
        EngineError clash = database.MountPack(other).Error;

        Assert.Equal((ErrorKind.InvalidData, $"other.bepack: the pack can't be mounted, because asset {Id(1)} is also in game.bepack, which is mounted"), (clash.Kind, clash.Message));
        Assert.Single(_rig.Sink.Entries);

        // A log call that throws leaves nothing of the pack behind.
        using Logger full = new(new LoggerOptions { Sinks = [new FullSink()], MinimumLevel = LogLevel.Debug });
        using AssetDatabase unlogged = AssetDatabase.Create(_rig.Options with { Logger = full }).Value;
        for (int i = 0; i < 2; i++)
        {
            Assert.Throws<InsufficientMemoryException>(() => unlogged.MountPack(pack));
            Assert.Equal(["BLOB", null], Kinds(unlogged, 1, 2));
            Assert.Equal(1, unlogged.CatalogueCount);
        }
    }

    private static AssetPack Open(params PackEntry[] entries) => AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack").Value;

    // The kind of each asset, or null for one that isn't in the catalogue.
    private static string?[] Kinds(AssetDatabase database, params int[] numbers) =>
        [.. numbers.Select(number => (database.TryGetKind(Id(number), out AssetKind kind), database.Contains(Id(number))) switch
        {
            (true, true) => kind.ToString(),
            (false, false) => null,
            _ => "Contains and TryGetKind differ",
        })];

    // Has two assets, and gives only the first.
    private sealed class BrokenList(AssetSource first) : IReadOnlyList<AssetSource>
    {
        public int Count => 2;

        public AssetSource this[int index] => index == 0 ? first : throw new NotSupportedException("no list");

        public IEnumerator<AssetSource> GetEnumerator()
        {
            yield return this[0];
            yield return this[1];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
