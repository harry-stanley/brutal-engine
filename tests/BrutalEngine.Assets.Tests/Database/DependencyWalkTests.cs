using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// The walk over what an asset depends on (docs/design/assets.md section 3), over the dependency lists of real packs.
/// </summary>
/// <remarks>
/// A graph is written as <c>1:2,3 2: 3!: | 4:1</c>: assets 1 to 3 in one pack, of which 1 depends on 2 and 3, and asset 4
/// in another. A <c>!</c> marks an asset whose kind has no loader. In a message, <c>{1}</c> stands for the id of asset 1.
/// </remarks>
public sealed class DependencyWalkTests : IDisposable
{
    private const int Many = 100_000;

    private readonly List<AssetPack> _packs = [];

    public void Dispose() => _packs.ForEach(pack => pack.Dispose());

    [Theory]
    [InlineData("alone", "1:", 1, "1")]
    [InlineData("a chain", "1:2 2:3 3:", 1, "3 2 1")]
    [InlineData("a chain against the ids", "1: 2:1 3:2", 3, "1 2 3")]
    [InlineData("a diamond", "1:2,3 2:4 3:4 4:", 1, "4 2 3 1")]
    [InlineData("a shared one, first found deeper", "1:2,3 2:3 3:", 1, "3 2 1")]
    [InlineData("depth first", "1:2,5 2:3,6 3:4 4: 5: 6:", 1, "4 3 6 2 5 1")]
    [InlineData("across packs", "1:2,3 | 2:4 | 3: 4:", 1, "4 2 3 1")]
    [InlineData("nothing else", "1:2 2: 3:1 4:9 5:6 6:5", 1, "2 1")]
    public void Find_DependenciesFirst(string graph, string assets, int root, string expected)
    {
        _ = graph;

        DependencyWalk.Plan plan = DependencyWalk.Find(Id(root), Read(assets));

        Assert.Equal(Ids(expected), plan.Assets);
    }

    [Fact]
    public void Find_StopsAtLoadedAssets()
    {
        // What the loaded asset depends on would be a problem, and so would the way back from it.
        Catalogue catalogue = Read("1:2,3 2:1,9 3:2");
        catalogue.Loaded.Add(Id(2));

        DependencyWalk.Plan plan = DependencyWalk.Find(Id(1), catalogue);

        Assert.Equal(Ids("3 1"), plan.Assets);
        Assert.DoesNotContain(Id(2), catalogue.Entered);
    }

    [Theory]
    [InlineData(2, "3 4 1")]
    [InlineData(3, "2 4 1")]
    [InlineData(4, "2 3 1")]
    public void Find_SkipsALoadedAssetAnywhereInAList(int loaded, string expected)
    {
        Catalogue catalogue = Read("1:2,3,4 2: 3: 4:");
        catalogue.Loaded.Add(Id(loaded));

        Assert.Equal(Ids(expected), DependencyWalk.Find(Id(1), catalogue).Assets);
    }

    // Asset n depends on the next 100. A closure for each of the 95,000 steps would take over 3 MB.
    [Fact]
    public void Find_AllocatesNoClosures()
    {
        const int Count = 1_000;
        Catalogue catalogue = Read([.. Enumerable.Range(1, Count).Select(number =>
            Entry(number, "hero", [.. Enumerable.Range(number + 1, Math.Min(100, Count - number))]))]);
        _ = DependencyWalk.Find(Id(1), catalogue);

        long before = GC.GetAllocatedBytesForCurrentThread();
        DependencyWalk.Plan plan = DependencyWalk.Find(Id(1), catalogue);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(Count, plan.Assets.Count);
        Assert.InRange(allocated, 1, 1_000_000);
    }

    [Theory]
    [InlineData("two", "1:2 2:1", 1, "asset {1}: it depends on itself: {1} -> {2} -> {1}")]
    [InlineData("two, from the higher", "1:2 2:1", 2, "asset {2}: it depends on itself: {1} -> {2} -> {1}")]
    [InlineData("three", "1:3 2:1 3:2", 1, "asset {1}: it depends on itself: {1} -> {3} -> {2} -> {1}")]
    [InlineData("three, from the middle", "1:3 2:1 3:2", 3, "asset {3}: it depends on itself: {1} -> {3} -> {2} -> {1}")]
    [InlineData("from outside", "1:3 2:3 3:2", 1, "dependency {3} failed: asset {3}: it depends on itself: {2} -> {3} -> {2}")]
    [InlineData("from far outside", "1:4 2:3 3:2 4:3", 1, "dependency {4} failed: dependency {3} failed: asset {3}: it depends on itself: {2} -> {3} -> {2}")]
    [InlineData("beside finished ones", "1:2,3 2:4 3:4,5 4: 5:1", 1, "asset {1}: it depends on itself: {1} -> {3} -> {5} -> {1}")]
    [InlineData("before another problem", "1:2,9 2:1", 1, "asset {1}: it depends on itself: {1} -> {2} -> {1}")]
    [InlineData("across packs", "1:2 | 2:1", 1, "asset {1}: it depends on itself: {1} -> {2} -> {1}")]
    public void Find_Cycle_NamesIt(string cycle, string assets, int root, string message)
    {
        _ = cycle;

        Assert.Equal(new EngineError(ErrorKind.InvalidData, Text(message)), DependencyWalk.Find(Id(root), Read(assets)).Problem!.Error);
    }

    // The walk ends at the first problem in id order, depth first, and a missing loader comes before what the asset
    // depends on.
    [Theory]
    [InlineData("missing", "1:2,9 2:", ErrorKind.NotFound, "dependency {9} failed: asset {9}: no mounted pack has it")]
    [InlineData("missing, deeper", "1:2 2:3 3:9", ErrorKind.NotFound, "dependency {2} failed: dependency {3} failed: dependency {9} failed: asset {9}: no mounted pack has it")]
    [InlineData("without a loader", "1:2 2!:9", ErrorKind.Unsupported, "dependency {2} failed: asset {2}: no loader is registered for its kind lost")]
    [InlineData("two, the deeper first", "1:2,3 2:4 3!: 4:9", ErrorKind.NotFound, "dependency {2} failed: dependency {4} failed: dependency {9} failed: asset {9}: no mounted pack has it")]
    [InlineData("two in one list", "1:2,9 2!:", ErrorKind.Unsupported, "dependency {2} failed: asset {2}: no loader is registered for its kind lost")]
    public void Find_Problem_NamesTheDependency(string problem, string assets, ErrorKind kind, string message)
    {
        _ = problem;

        Assert.Equal(new EngineError(kind, Text(message)), DependencyWalk.Find(Id(1), Read(assets)).Problem!.Error);
    }

    // The walk doesn't go into a failed asset, whose error it gives, and a problem before that one still comes first.
    [Theory]
    [InlineData("1:2,3 2: 3:4 4:1,9", ErrorKind.Io, "dependency {3} failed: dependency {4} failed: no disk", 7)]
    [InlineData("1:2,4 2:9 4:", ErrorKind.NotFound, "dependency {2} failed: dependency {9} failed: asset {9}: no mounted pack has it", 0)]
    public void Find_FailedDependency_GivesItsError(string assets, ErrorKind kind, string message, int nativeCode)
    {
        Catalogue catalogue = Read(assets);
        catalogue.Failed.Add(Id(4), new AssetFailure(new EngineError(ErrorKind.Io, "no disk", 7)));

        Assert.Equal(new EngineError(kind, Text(message), nativeCode), DependencyWalk.Find(Id(1), catalogue).Problem!.Error);
        Assert.DoesNotContain(Id(4), catalogue.Entered);
    }

    // Asset 4 was found through asset 2, although asset 3 depends on it as well.
    [Theory]
    [InlineData(1, "")]
    [InlineData(2, "dependency {2} failed: ")]
    [InlineData(3, "dependency {3} failed: ")]
    [InlineData(4, "dependency {2} failed: dependency {4} failed: ")]
    public void Fail_NestsTheError(int failed, string prefix)
    {
        DependencyWalk.Plan plan = DependencyWalk.Find(Id(1), Read("1:2,3 2:4 3:4 4:"));

        EngineError error = plan.Fail(Id(failed), new AssetFailure(new EngineError(ErrorKind.Io, "asset x: no disk", 7))).Error;

        Assert.Equal(new EngineError(ErrorKind.Io, Text(prefix) + "asset x: no disk", 7), error);
    }

    [Fact]
    public void LongChain_DoesNotRecurse()
    {
        DependencyWalk.Plan plan = DependencyWalk.Find(Id(1), Read(Chain(Many)));

        Assert.Equal(Enumerable.Range(1, Many).Reverse().Select(Id), plan.Assets);
        Assert.InRange(plan.Fail(Id(Many), new AssetFailure(new EngineError(ErrorKind.Io, "no disk"))).Error.Message.Length, 1, 4_095);
    }

    // Each asset depends on the next one, and the last on one that is missing: of 1 to n, with n + 1 missing, the message
    // nests n dependencies, 2 to n + 1.
    [Theory]
    [InlineData(16, "")]
    [InlineData(17, "dependency {9} failed: ... (1 more) ... dependency {11} failed: ")]
    [InlineData(Many, "dependency {9} failed: ... (99984 more) ... dependency {99994} failed: ")]
    public void LongPath_KeepsTheMessageShort(int count, string middle)
    {
        string message = DependencyWalk.Find(Id(1), Read(Chain(count, last: count + 1))).Problem!.Error.Message;

        Assert.Equal(16, Regex.Count(message, "dependency "));
        Assert.Equal(middle.Length > 0, message.Contains("more", StringComparison.Ordinal));
        Assert.Contains(Text(middle), message, StringComparison.Ordinal);
        Assert.StartsWith(Text("dependency {2} failed: dependency {3} failed: "), message, StringComparison.Ordinal);
        Assert.EndsWith(
            Text($"dependency {{{count}}} failed: dependency {{{count + 1}}} failed: asset {{{count + 1}}}: no mounted pack has it"),
            message,
            StringComparison.Ordinal);
        Assert.InRange(message.Length, 1, 4_095);
    }

    // Each asset depends on the next one, and the last on the first or on a later one. The path of a cycle names its
    // lowest id twice, so one of 15 assets has 16 ids.
    [Theory]
    [InlineData(15, 1, "")]
    [InlineData(16, 1, "{8} -> ... (1 more) ... -> {10} -> ")]
    [InlineData(Many, 1, "{8} -> ... (99985 more) ... -> {99994} -> ")]
    [InlineData(Many, 50_001, "{50008} -> ... (49985 more) ... -> {99994} -> ")]
    public void LongCycle_KeepsTheMessageShort(int count, int back, string middle)
    {
        string message = DependencyWalk.Find(Id(1), Read(Chain(count, last: back))).Problem!.Error.Message;

        string cycle = message[(message.IndexOf("itself: ", StringComparison.Ordinal) + 8)..];
        Assert.Equal(15, Regex.Count(cycle, " -> ") - (middle.Length > 0 ? 1 : 0));
        Assert.Contains(Text(middle), cycle, StringComparison.Ordinal);
        Assert.StartsWith(Text($"{{{back}}} -> {{{back + 1}}} -> "), cycle, StringComparison.Ordinal);
        Assert.EndsWith(Text($" -> {{{count}}} -> {{{back}}}"), cycle, StringComparison.Ordinal);
        Assert.InRange(message.Length, 1, 4_095);
    }

    // A chain of assets 1 to count, whose last one depends on the asset given, or on nothing.
    internal static PackEntry[] Chain(int count, int last = 0) =>
    [
        .. Enumerable.Range(1, count).Select(number => number < count || last > 0
            ? Entry(number, "hero", number < count ? number + 1 : last)
            : Entry(number, "hero")),
    ];

    internal static PackEntry Entry(int number, string kind, params int[] dependencies) =>
        new(Id(number).ToString(), kind, []) { Dependencies = [.. dependencies.Select(dependency => Id(dependency).ToString())] };

    internal static AssetId Id(int number) => AssetId.Parse($"0f8fad5b-d9cb-469f-a165-{number:000000000000}");

    private static IEnumerable<AssetId> Ids(string numbers) => numbers.Split(' ').Select(number => Id(Number(number)));

    internal static string Text(string message) => Regex.Replace(message, @"\{(\d+)\}", match => Id(Number(match.Groups[1].Value)).ToString());

    private static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

    private Catalogue Read(string assets) => Read([.. assets.Split('|').Select(ReadPack)]);

    internal static PackEntry[] ReadPack(string assets) =>
    [
        .. assets.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(asset => asset.Split(':')).Select(asset => Entry(
            Number(asset[0].TrimEnd('!')),
            asset[0].EndsWith('!') ? "lost" : "hero",
            [.. asset[1].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Number)])),
    ];

    private Catalogue Read(params PackEntry[][] packs)
    {
        foreach (PackEntry[] entries in packs)
        {
            _packs.Add(AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack").Value);
        }

        return new Catalogue(_packs);
    }

    // The packs, without a database. The kind "hero" has a loader.
    private sealed class Catalogue(List<AssetPack> packs) : DependencyWalk.ICatalogue
    {
        public HashSet<AssetId> Loaded { get; } = [];

        public Dictionary<AssetId, AssetFailure> Failed { get; } = [];

        /// <summary>The assets whose dependencies the walk has asked for.</summary>
        public HashSet<AssetId> Entered { get; } = [];

        public bool IsLoaded(AssetId id) => Loaded.Contains(id);

        public bool TryGetFailure(AssetId id, [NotNullWhen(true)] out AssetFailure? failure) => Failed.TryGetValue(id, out failure);

        public bool TryGetKind(AssetId id, out AssetKind kind)
        {
            foreach (AssetPack pack in packs)
            {
                if (pack.TryFind(id, out int index))
                {
                    kind = pack.GetEntry(index).Kind;
                    return true;
                }
            }

            kind = default;
            return false;
        }

        public bool HasLoader(AssetKind kind) => kind == AssetKind.FromCode("hero");

        public ReadOnlySpan<AssetId> GetDependencies(AssetId id)
        {
            Entered.Add(id);
            foreach (AssetPack pack in packs)
            {
                if (pack.TryFind(id, out int index))
                {
                    return pack.GetDependencies(index);
                }
            }

            throw new InvalidOperationException($"The walk went into asset {id}, which no pack has.");
        }
    }
}
