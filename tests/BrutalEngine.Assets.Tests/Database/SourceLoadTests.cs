using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Loading assets from their sources in development mode: the import, the dependencies it names, and the loader after them
/// (docs/design/assets.md section 7, "Sources"). The kind <c>hero</c> has the loader that the rows watch.
/// </summary>
public sealed partial class SourceLoadTests : IDisposable
{
    private readonly SourceRig _rig = new();
    private readonly List<AssetPack> _packs = [];
    private TestLoader _heroes = new("hero");
    private AssetDatabase? _created;

    private AssetDatabase Database => _created!;

    public void Dispose()
    {
        _created?.Dispose();
        _packs.ForEach(pack => pack.Dispose());
        _rig.Dispose();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Load_ImportsAndLoads(int workers)
    {
        _rig.AddImport("ui/a.png", Id(1), "hero", new byte[] { 1, 2, 3 });
        Create(workers);

        AssetHandle<Hero> hero = Load(1);
        Assert.Empty(_rig.Importer.Imports);
        Assert.Equal(new AssetStatistics { Live = 1, Loading = 1 }, Database.Statistics);
        ProcessUntilDone(hero);

        Assert.Equal(new Hero("ui/a.png"), Database.Get(hero));
        Assert.Equal([new LoadCall(Id(1), AssetKind.FromCode("hero"), "ui/a.png", "010203", false, 0, false)], _heroes.Calls);
        AssetImportRequest request = Assert.Single(_rig.Importer.Imports);
        Assert.Equal(new AssetSource(Id(1), AssetKind.FromCode("hero"), SourceRig.Path("ui/a.png")), request.Source);
        Assert.Equal((SourceRig.Path("ui/a.png.meta"), false), (request.MetaPath, request.CancellationToken.IsCancellationRequested));
        Assert.Same(_rig.Files, request.Files);
        Assert.Equal(workers == 0, _rig.Importer.Threads[0] == Thread.CurrentThread);
        Assert.Equal(new AssetStatistics { Live = 1, ResidentBytes = 3, LoadsCompleted = 1 }, Database.Statistics);

        // Nothing of the first import is left after the unload.
        Database.Release(hero);
        Database.ProcessCompletions();
        Assert.Equal(new AssetStatistics { LoadsCompleted = 1 }, Database.Statistics);
        ProcessUntilDone(Load(1));
        Assert.Equal((2, 2), (_rig.Importer.Imports.Count, _heroes.CallCount));
        Assert.Empty(_rig.Sink.Entries);
    }

    // Asset 1 needs asset 2, which is in a pack, and asset 3, which needs asset 4.
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void LoadNow_ImportsAndLoads(int workers)
    {
        _rig.AddImport("1", Id(1), "hero", new byte[] { 1 }, Id(3), Id(2)).AddImport("3", Id(3), "hero", new byte[] { 3, 3 }, Id(4)).AddImport("4", Id(4), "hero", new byte[] { 4 });
        Create(workers, packed: Entry(2, "hero"));

        AssetHandle<Hero> hero = Database.LoadNow<Hero>(Id(1)).Value;

        Assert.Equal([1, 3, 4], Imported());
        Assert.Equal([2, 4, 3, 1], Loaded());
        Assert.Equal((true, true), (_rig.Importer.Threads.All(thread => thread == Thread.CurrentThread), _heroes.Threads.All(thread => thread == Thread.CurrentThread)));
        Assert.Equal(["", "04", "0303", "01"], _heroes.Calls.Select(call => call.Data));
        Assert.Equal(new AssetStatistics { Live = 4, ResidentBytes = 4, LoadsCompleted = 4 }, Database.Statistics);
        Assert.Equal(1, Database.GetReferenceCount(hero));

        Assert.Equal(hero, Database.LoadNow<Hero>(Id(1)).Value);
        Assert.Equal(3, _rig.Importer.Imports.Count);
        Database.Release(hero);
        Database.Release(hero);
        Database.ProcessCompletions();
        Assert.Equal(new AssetStatistics { LoadsCompleted = 4 }, Database.Statistics);
    }

    // What the import does, the error that comes of it, and whether a line is logged. The asset may have 3 bytes. Memory from a pool
    // that the importer has given back already throws when it's read, whatever the loader takes.
    [Theory]
    [InlineData("fails", ErrorKind.Unsupported, "no such importer", false)]
    [InlineData("the file is gone", ErrorKind.NotFound, "a.png", false)]
    [InlineData("is cancelled by itself", ErrorKind.Cancelled, "stopped", false)]
    [InlineData("throws", ErrorKind.Unspecified, "asset {1}: its importer BrutalEngine.Assets.Tests.Database.FakeImporter threw: too late", true)]
    [InlineData("throws without a text", ErrorKind.Unspecified, "asset {1}: its importer BrutalEngine.Assets.Tests.Database.FakeImporter threw: BrutalEngine.Assets.Tests.Database.TextlessException", true)]
    [InlineData("throws a cancellation", ErrorKind.Unspecified, "asset {1}: its importer BrutalEngine.Assets.Tests.Database.FakeImporter threw: The operation was canceled.", true)]
    [InlineData("null", ErrorKind.Unspecified, "asset {1}: its importer BrutalEngine.Assets.Tests.Database.FakeImporter returned null", true)]
    [InlineData("no list", ErrorKind.Unspecified, "asset {1}: its importer BrutalEngine.Assets.Tests.Database.FakeImporter returned null", true)]
    [InlineData("a list that throws", ErrorKind.Unspecified, "asset {1}: its importer BrutalEngine.Assets.Tests.Database.FakeImporter threw: no list", true)]
    [InlineData("memory given back", ErrorKind.Unspecified, "asset {1}: its importer BrutalEngine.Assets.Tests.Database.FakeImporter threw: given back", true)]
    [InlineData("memory given back, for a stream", ErrorKind.Unspecified, "asset {1}: its importer BrutalEngine.Assets.Tests.Database.FakeImporter threw: given back", true)]
    [InlineData("a byte too many", ErrorKind.Unsupported, "asset {1}: its content is 4 bytes, but AssetDatabaseOptions.MaxAssetBytes is 3", false)]
    [InlineData("a byte too many of memory given back", ErrorKind.Unsupported, "asset {1}: its content is 4 bytes, but AssetDatabaseOptions.MaxAssetBytes is 3", false)]
    public void FailedImport_FailsTheAsset(string problem, ErrorKind kind, string message, bool isLogged)
    {
        _rig.AddSource("a.png", (Id(1), "hero"));
        ImportedAsset good = new() { Data = new byte[] { 1, 2, 3 } };
        bool isStream = problem.EndsWith("for a stream", StringComparison.Ordinal);
        if (isStream)
        {
            _heroes = new TestLoader("hero") { TraitsToGive = new() { Content = AssetContentMode.Stream } };
        }

        _rig.Importer.Assets[Id(1)] = request => problem switch
        {
            "fails" => new EngineError(ErrorKind.Unsupported, "no such importer"),
            "the file is gone" => request.Files.ReadAllBytes(request.Source.SourcePath).Error,
            "is cancelled by itself" => new EngineError(ErrorKind.Cancelled, "stopped"),
            "throws" => throw new TimeoutException("too late"),
            "throws without a text" => throw new TextlessException(TextlessException.Throws, TextlessException.Throws),
            "throws a cancellation" => throw new OperationCanceledException(),
            "null" => new Result<ImportedAsset>(value: null!),
            "no list" => good with { Dependencies = null! },
            "a list that throws" => good with { Dependencies = new BrokenIds() },
            "memory given back" or "memory given back, for a stream" => good with { Data = new OwnedBytes([1, 2, 3]) { IsGivenBack = true }.Memory },
            "a byte too many of memory given back" => good with { Data = new OwnedBytes([1, 2, 3, 4]) { IsGivenBack = true }.Memory },
            _ => good with { Data = new byte[4] },
        };
        Create(0, maxAssetBytes: 3);
        _rig.Folder.Memory.Delete("a.png").ThrowIfFailed();

        // Nothing is kept of the first call, and the second one's asset has the error for whoever has the handle.
        EngineError now = Database.LoadNow<Hero>(Id(1)).Error;
        Assert.Equal(new AssetStatistics { LoadsCompleted = 1 }, Database.Statistics);
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();

        Assert.Equal(new AssetStatistics { Live = 1, Failed = 1, LoadsCompleted = 2 }, Database.Statistics);
        Assert.Equal(now, Database.GetError(hero));
        Assert.Equal(kind, now.Kind);
        Assert.Contains(Text(message), now.Message, StringComparison.Ordinal);
        string start = $"Error Assets: Asset {Id(1)} failed to load, because its importer BrutalEngine.Assets.Tests.Database.FakeImporter ";
        Assert.Equal(isLogged ? 2 : 0, _rig.Sink.Entries.Count);
        Assert.All(_rig.Sink.Entries, line => Assert.StartsWith(start, line, StringComparison.Ordinal));
        Assert.Empty(_heroes.Calls);

        // It is imported again once the failed one is unloaded.
        _rig.Importer.Assets[Id(1)] = _ => good;
        Assert.False(Database.LoadNow<Hero>(Id(1)).IsSuccess);
        Database.Release(hero);
        Database.ProcessCompletions();
        ProcessUntilDone(Load(1));
        Assert.Equal((3, isStream ? "" : "010203"), (_rig.Importer.Imports.Count, Assert.Single(_heroes.Calls).Data));
    }

    // Asset 1 names what it needs in no order and one of them twice: 5 is in a pack, and 3 is a source that needs asset 4. Asset 6
    // needs 3, which mostly waits for 4 by the time that 6 is imported.
    [Theory]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void ImportedDependencies_LoadFirst(int workers, bool isNow)
    {
        _rig.AddImport("1", Id(1), "hero", new byte[1], Id(5), Id(6), Id(3), Id(5)).AddImport("3", Id(3), "hero", new byte[1], Id(4)).AddImport("4", Id(4), "hero", new byte[1]);
        _rig.AddImport("6", Id(6), "hero", new byte[1], Id(3));
        List<string> seen = [];
        _heroes.OnLoad = (in AssetLoadContext context) =>
        {
            List<string> needs = [];
            foreach (AssetId id in context.Dependencies)
            {
                needs.Add($"{Number(id)}={context.GetDependency<Hero>(id).Name}");
            }

            lock (seen)
            {
                seen.Add($"{Number(context.Id)}: {string.Join(' ', needs)}");
            }

            return null;
        };
        Create(workers, packed: Entry(5, "hero"));

        AssetHandle<Hero> hero = isNow ? Database.LoadNow<Hero>(Id(1)).Value : Load(1);
        ProcessUntilDone(hero);

        Assert.Equal(AssetState.Loaded, Database.GetState(hero));
        Assert.Equal([$"1: 3=3 5={Id(5)} 6=6", "3: 4=4", "4: ", "5: ", "6: 3=3"], seen.Order(StringComparer.Ordinal));
        Assert.StartsWith("1: ", seen[^1], StringComparison.Ordinal);
        Assert.True(seen.IndexOf("4: ") < seen.IndexOf("3: 4=4") && seen.IndexOf("3: 4=4") < seen.IndexOf("6: 3=3"));

        // Each is held by what needs it, and by nothing else.
        Assert.Equal((2, 1, 1, 1), (References(3), References(4), References(5), References(6)));
        Database.Release(hero);
        Database.ProcessCompletions();
        Assert.Equal(0, Database.Statistics.Live);
        Assert.Equal(5, _heroes.Released.Count);
    }

    // What asset 1 needs, and its error. Asset 2 is a source too, 6 is in a pack, and two sidecars have asset 8.
    [Theory]
    [InlineData("itself", ErrorKind.InvalidData, "asset {1}: it depends on itself: {1} -> {1}")]
    [InlineData("a source that needs it", ErrorKind.InvalidData, "asset {2}: it depends on itself: {1} -> {2} -> {1}")]
    [InlineData("a pack's asset that needs it", ErrorKind.InvalidData, "asset {1}: it depends on itself: {1} -> {6} -> {1}")]
    [InlineData("nothing that there is", ErrorKind.NotFound, "dependency {7} failed: asset {7}: no mounted pack has it")]
    [InlineData("no loader", ErrorKind.Unsupported, "dependency {9} failed: asset {9}: no loader is registered for its kind none")]
    [InlineData("a shared id", ErrorKind.InvalidData, "dependency {8} failed: asset {8}: it is declared 2 times: in res://8.meta, res://9.meta")]
    [InlineData("a source that fails", ErrorKind.Io, "dependency {2} failed: bad disk")]
    public void BrokenDependencies_Fail(string needs, ErrorKind kind, string message)
    {
        int needed = needs switch { "itself" => 1, "a pack's asset that needs it" => 6, "nothing that there is" => 7, "no loader" => 9, "a shared id" => 8, _ => 2 };
        _rig.AddImport("1", Id(1), "hero", new byte[1], Id(needed)).AddImport("2", Id(2), "hero", new byte[1], Id(1));
        _rig.AddSource("8", (Id(8), "hero")).AddSource("9", (Id(8), "hero"), (Id(9), "none"));
        if (needs == "a source that fails")
        {
            _rig.Importer.Assets[Id(2)] = _ => new EngineError(ErrorKind.Io, "bad disk");
        }

        Create(0, packed: Entry(6, "hero", 1));
        _rig.Sink.Entries.Clear();

        // A cycle is named by the asset where it closes: with a queue, that is the last one that is imported.
        EngineError expected = new(kind, Text(message));
        string onlyNow = needs == "a source that needs it" ? Text("asset {1}: it depends on itself: {1} -> {2} -> {1}") : expected.Message;
        Assert.Equal(new EngineError(kind, onlyNow), Database.LoadNow<Hero>(Id(1)).Error);
        Assert.Equal(0, Database.Statistics.Live);
        foreach (int workers in (int[])[0, 1])
        {
            _created!.Dispose();
            Create(workers, packed: Entry(6, "hero", 1));
            AssetHandle<Hero> hero = Load(1);
            ProcessUntilDone(hero);
            Assert.Equal(needs == "a source that needs it" ? new(kind, Text("dependency {2} failed: ") + expected.Message) : expected, Database.GetError(hero));

            // Nothing is left of what it needs.
            Database.Release(hero);
            LoadGate.WaitUntil(() => Database.Statistics.Live == 0, Database.ProcessCompletions);
        }

        Assert.Empty(_heroes.Calls);
    }

    // Two streams read the bytes at once, each at its own place. They are the imported ones, not a copy, unless they aren't an array.
    [Theory]
    [InlineData("array")]
    [InlineData("part of an array")]
    [InlineData("no array")]
    public void StreamLoader_ReadsImportedBytes(string memory)
    {
        using OwnedBytes owned = new([1, 2, 3, 4]);
        ReadOnlyMemory<byte> data = memory switch
        {
            "array" => new byte[] { 1, 2, 3, 4 },
            "part of an array" => new byte[] { 9, 1, 2, 3, 4, 9 }.AsMemory(1, 4),
            _ => owned.Memory,
        };
        _heroes = new TestLoader("hero") { TraitsToGive = new() { Content = AssetContentMode.Stream } };
        _rig.AddImport("a.ogg", Id(1), "hero", data);
        Create(0);
        AssetHandle<Hero> hero = Database.LoadNow<Hero>(Id(1)).Value;
        AssetContentSource source = Assert.Single(_heroes.Sources);
        using Stream first = source.OpenRead().Value;
        using Stream second = source.OpenRead().Value;
        byte[] read = new byte[8];

        Assert.Equal((4, 4, true, true, false), (source.Length, first.Length, first.CanRead, first.CanSeek, first.CanWrite));
        Assert.Equal([1, 2], read.AsSpan(0, first.Read(read, 0, 2)).ToArray());
        second.Position = 1;
        Assert.Equal([2, 3, 4], read.AsSpan(0, second.Read(read, 0, 8)).ToArray());
        Assert.Equal([3, 4], read.AsSpan(0, first.Read(read, 0, 8)).ToArray());
        Assert.Equal("", Assert.Single(_heroes.Calls).Data);

        // They stay in memory as long as the asset is loaded.
        Assert.Equal(4, Database.Statistics.ResidentBytes);
        Database.Release(hero);
        Database.ProcessCompletions();
        Assert.Equal(0, Database.Statistics.ResidentBytes);
        Assert.Equal(new EngineError(ErrorKind.Unavailable, $"asset {Id(1)}: its content can't be opened, because the asset was unloaded or its pack disposed"), source.OpenRead().Error);
        first.Position = 0;
        Assert.Equal(4, first.Read(read, 0, 8));

        // Nobody writes to them but this row, to see whose they are.
        MemoryMarshal.AsMemory(data).Span[0] = 7;
        first.Position = 0;
        Assert.Equal(memory == "no array" ? 1 : 7, first.ReadByte());
    }

    // LoadNow also takes an import back that no worker has started. The loader of asset 3, which is unloaded after that, is still a
    // loader.
    [Theory]
    [InlineData("LoadNow")]
    [InlineData("LoadNow, from the queue")]
    [InlineData("ProcessCompletions")]
    public void Importer_CallsTheDatabase_IsRefused(string call)
    {
        using LoadGate gate = new();
        _rig.AddSource("1", (Id(1), "hero")).AddSource("2", (Id(2), "hero"));
        _rig.Importer.Assets[Id(1)] = _ => throw Assert.Throws<InvalidOperationException>(() => Load(1));
        _rig.Importer.Assets[Id(2)] = _ =>
        {
            gate.Hold();
            return new ImportedAsset { Data = new byte[1] };
        };
        bool isQueued = call == "LoadNow, from the queue";
        Create(isQueued ? 1 : 0, packed: Entry(3, "hero"));
        AssetHandle<Hero> loaded = Database.LoadNow<Hero>(Id(3)).Value;
        if (isQueued)
        {
            _ = Load(2);
            Database.ProcessCompletions();
            gate.WaitUntilHeld();
        }

        AssetHandle<Hero> hero = Load(1);
        if (isQueued)
        {
            Database.ProcessCompletions();
        }

        EngineError? error = call == "ProcessCompletions" ? null : Database.LoadNow<Hero>(Id(1)).Error;
        Exception? refused = null;
        _heroes.OnCall = () => refused = Record.Exception(() => Load(1));
        Database.Release(loaded);
        Database.ProcessCompletions();
        _heroes.OnCall = null;
        error ??= Database.GetError(hero);

        Assert.EndsWith("threw: AssetDatabase.Load was called by the importer, but the importer can't change the asset database that is calling it.", error.Value.Message, StringComparison.Ordinal);
        Assert.Same(Thread.CurrentThread, _rig.Importer.Threads[^1]);
        Assert.Equal("AssetDatabase.Load was called by a loader, but a loader can't change the asset database that is calling it.", refused?.Message);
    }

    private static int Number(AssetId id) => int.Parse(id.ToString()[^12..], CultureInfo.InvariantCulture);

    private void Create(int workers, long maxAssetBytes = 1_000, long maxInFlightBytes = 1_000, params PackEntry[] packed)
    {
        _created = AssetDatabase.Create(_rig.Options with { WorkerCount = workers, MaxAssetBytes = maxAssetBytes, MaxInFlightBytes = maxInFlightBytes }).Value;
        Database.RegisterLoader(_heroes);
        _packs.Add(AssetPack.Open(new MemoryStream(PackWriter.Write(packed)), "game.bepack").Value);
        Database.MountPack(_packs[^1]).ThrowIfFailed();
    }

    private AssetHandle<Hero> Load(int number, AssetPriority priority = AssetPriority.Normal) => Database.Load<Hero>(Id(number), priority).Value;

    private void ProcessUntilDone(params AssetHandle<Hero>[] heroes) =>
        LoadGate.WaitUntil(() => heroes.All(hero => Database.GetState(hero) != AssetState.Loading), Database.ProcessCompletions);

    private int References(int number)
    {
        Assert.True(Database.TryGetRecord(Id(number), out Internal.AssetRecord? record));
        return record.References;
    }

    private int[] Imported() => Numbers(_rig.Importer.Imports, request => request.Source.Id);

    private int[] Loaded() => Numbers(_heroes.Calls, call => call.Id);

    private static int[] Numbers<T>(List<T> calls, Func<T, AssetId> idOf)
    {
        lock (calls)
        {
            return [.. calls.Select(call => Number(idOf(call)))];
        }
    }

    private sealed class BrokenIds : IReadOnlyList<AssetId>
    {
        public int Count => 1;

        public AssetId this[int index] => throw new NotSupportedException("no list");

        public IEnumerator<AssetId> GetEnumerator() => throw new NotSupportedException("no list");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Memory that isn't an array's as far as anybody can tell.</summary>
    private sealed class OwnedBytes(byte[] bytes) : MemoryManager<byte>
    {
        public bool IsGivenBack { get; init; }

        // The one of the base class reads the bytes for their length.
        public override Memory<byte> Memory => CreateMemory(bytes.Length);

        public override Span<byte> GetSpan() => IsGivenBack ? throw new InvalidOperationException("given back") : bytes;

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin() => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
        }
    }
}
