using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using CsCheck;
using Xunit;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class AssetPackDependencyTests
{
    private const string PackName = "game.bepack";

    // Ids outside the pack, between and above the pack's own ids.
    private const string LowId = "22222222-0000-4000-8000-000000000001";
    private const string HighId = "33333333-0000-4000-8000-000000000002";
    private const string HigherId = "dddddddd-0000-4000-8000-000000000003";
    private const string ZeroId = "00000000-0000-0000-0000-000000000000";

    // Field offsets within an entry (docs/design/assets.md, section 6, the entry table).
    private const int StoredLengthOffset = 32;
    private const int FirstDependencyOffset = 52;
    private const int DependencyCountOffset = 56;

    // The dependency pack's table: 64 + 3 x 64. Entry 0's id is at index 0, entry 2's two ids at 1 and 2.
    private const int DependencyTable = 256;

    private const int AllocationIterations = 1_000;

    // Every dependency rule, each broken in the dependency pack: the pack and the expected message, by name. The ids
    // rows break entry 2's second id, after a good first one, unless they name entry 0.
    private static readonly Dictionary<string, (Func<byte[]> Pack, string Message)> _rules = new()
    {
        ["FirstDependencyAbove"] = (
            () => Patched(2, FirstDependencyOffset, Le32(2)),
            "entry 2 FirstDependency 2, expected 1"),
        ["FirstDependencyBelow"] = (
            () => Patched(2, FirstDependencyOffset, Le32(0)),
            "entry 2 FirstDependency 0, expected 1"),
        ["FirstDependencyFirstEntry"] = (
            () => Patched(0, FirstDependencyOffset, Le32(1)),
            "entry 0 FirstDependency 1, expected 0"),
        ["RangePastTable"] = (
            () => Patched(2, DependencyCountOffset, Le16(3)),
            "entry 2 DependencyCount 3, expected at most 2 (the header's DependencyCount 3 - FirstDependency 1)"),
        ["RangePastTableFirstEntry"] = (
            () => Patched(0, DependencyCountOffset, Le16(4)),
            "entry 0 DependencyCount 4, expected at most 3 (the header's DependencyCount 3 - FirstDependency 0)"),
        ["RangePastTableByMost"] = (
            () => Patched(2, DependencyCountOffset, Le16(ushort.MaxValue)),
            "entry 2 DependencyCount 65535, expected at most 2 (the header's DependencyCount 3 - FirstDependency 1)"),
        ["Unsorted"] = (
            () => WithDependencies(DependencyPack(), (1, LowId), (2, TestPacks.FirstId)),
            Text($"entry 2 dependency 1 Id {TestPacks.FirstId}, expected above dependency 0's Id {LowId}")),
        ["Duplicate"] = (
            () => WithDependencies(DependencyPack(), (2, TestPacks.FirstId)),
            Text($"entry 2 dependency 1 Id {TestPacks.FirstId}, expected above dependency 0's Id {TestPacks.FirstId}")),
        ["AllZero"] = (
            () => WithDependencies(DependencyPack(), (2, ZeroId)),
            "entry 2 dependency 1 Id is all zero"),
        ["AllZeroFirstEntry"] = (
            () => WithDependencies(DependencyPack(), (0, ZeroId)),
            "entry 0 dependency 0 Id is all zero"),
        ["OwnId"] = (
            () => WithDependencies(DependencyPack(), (2, TestPacks.ThirdId)),
            Text($"entry 2 dependency 1 Id {TestPacks.ThirdId} is the entry's own Id")),
        ["OwnIdFirstEntry"] = (
            () => WithDependencies(DependencyPack(), (0, TestPacks.FirstId)),
            Text($"entry 0 dependency 0 Id {TestPacks.FirstId} is the entry's own Id")),
    };

    // Two checks failing in one pack: the one reported comes first in the documented order.
    private static readonly Dictionary<string, (Func<byte[]> Pack, string Message)> _firstFailures = new()
    {
        ["FirstDependencyBeforeRange"] = (
            () => PackWriter.WithEntryBytes(Patched(2, FirstDependencyOffset, Le32(2)), 2, DependencyCountOffset, Le16(3)),
            "entry 2 FirstDependency 2, expected 1"),
        ["RangeBeforeIds"] = (
            () => WithDependencies(Patched(2, DependencyCountOffset, Le16(3)), (2, ZeroId)),
            "entry 2 DependencyCount 3, expected at most 2 (the header's DependencyCount 3 - FirstDependency 1)"),
        ["AscendingBeforeOwnId"] = (
            () => WithDependencies(DependencyPack(), (1, HigherId), (2, TestPacks.ThirdId)),
            Text($"entry 2 dependency 1 Id {TestPacks.ThirdId}, expected above dependency 0's Id {HigherId}")),
        ["EarlierEntryFirst"] = (
            () => PackWriter.WithEntryBytes(WithDependencies(DependencyPack(), (0, ZeroId)), 2, FirstDependencyOffset, Le32(0)),
            "entry 0 dependency 0 Id is all zero"),
        ["DependencySumBeforeDataEnd"] = (
            () => PackWriter.WithEntryBytes(Patched(2, DependencyCountOffset, Le16(1)), 2, StoredLengthOffset, [.. Le64(0), .. Le64(0)]),
            "the entries' DependencyCount sum 2, expected 3 (the header's DependencyCount)"),
    };

    public static TheoryData<string> Rules => [.. _rules.Keys];

    public static TheoryData<string> FirstFailures => [.. _firstFailures.Keys];

    // Entry 0 depends on an id above entry 2's first one, so each entry's ids are ordered on their own; entry 1 has
    // none; entry 2's (given out of order) include entry 0's id. FirstDependency is 0, 1 and 1.
    private static PackEntry[] DependencyEntries =>
    [
        new(TestPacks.ThirdId, "BLOB", [5]) { Dependencies = [LowId, TestPacks.FirstId] },
        new(TestPacks.FirstId, "BLOB", [1, 2, 3]) { Dependencies = [HighId] },
        new(TestPacks.SecondId, "BLOB", [4]),
    ];

    [Theory]
    [MemberData(nameof(Rules))]
    public void Open_DependencyRules_InvalidData(string rule)
    {
        AssertFailure(Open(_rules[rule].Pack()), "game.bepack: " + _rules[rule].Message);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(0, 1)]
    public void Open_UnusedDependencyIds_InvalidData(ushort lastCount, int sum)
    {
        // The last entry uses fewer ids than the table holds: the ids after them are never used.
        byte[] pack = Patched(2, DependencyCountOffset, Le16(lastCount));

        AssertFailure(Open(pack), Text($"game.bepack: the entries' DependencyCount sum {sum}, expected 3 (the header's DependencyCount)"));
    }

    [Theory]
    [MemberData(nameof(FirstFailures))]
    public void Open_TwoDependencyChecksFail_ReportsTheFirst(string failure)
    {
        AssertFailure(Open(_firstFailures[failure].Pack()), "game.bepack: " + _firstFailures[failure].Message);
    }

    [Fact]
    public void GetDependencies_WorkedExample()
    {
        using AssetPack pack = Open(TestPacks.WorkedExampleFixture()).Value;

        Assert.True(pack.GetDependencies(0).IsEmpty);
        Assert.Equal([AssetId.Parse(TestPacks.FirstId)], pack.GetDependencies(1).ToArray());
    }

    [Fact]
    public void GetDependencies_DependencyPack_EachEntrysIds()
    {
        using AssetPack pack = Open(DependencyPack()).Value;

        Assert.Equal([AssetId.Parse(HighId)], pack.GetDependencies(0).ToArray());
        Assert.True(pack.GetDependencies(1).IsEmpty);
        Assert.Equal([AssetId.Parse(TestPacks.FirstId), AssetId.Parse(LowId)], pack.GetDependencies(2).ToArray());
    }

    [Fact]
    public void GetDependencies_RandomPacks_MatchWriter()
    {
        Gen<PackEntry> entry =
            from id in Gen.Guid
            from dependencies in Gen.Guid.Array[0, 5]
            select new PackEntry(id.ToString(), "BLOB", []) { Dependencies = [.. dependencies.Select(d => d.ToString())] };

        entry.Array[0, 12].Sample(entries =>
        {
            using AssetPack pack = Open(PackWriter.Write(entries)).Value;

            PackEntry[] sorted = [.. entries.OrderBy(e => AssetId.Parse(e.Id))];
            for (int i = 0; i < sorted.Length; i++)
            {
                Assert.Equal(sorted[i].Dependencies.Select(AssetId.Parse).Order(), pack.GetDependencies(i).ToArray());
            }
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(3)] // EntryCount.
    [InlineData(int.MaxValue)]
    public void GetDependencies_OutOfRange_Throws(int index)
    {
        using AssetPack pack = Open(DependencyPack()).Value;

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => pack.GetDependencies(index));

        Assert.Equal("index", exception.ParamName);
    }

    [Fact]
    public void GetDependencies_EmptyPack_Throws()
    {
        using AssetPack pack = Open(PackWriter.Write([])).Value;

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => pack.GetDependencies(0));

        Assert.Equal("index", exception.ParamName);
    }

    [Fact]
    public void TryFind_MatchesSortedModel()
    {
        Gen<(Guid[] Ids, Guid[] Misses)> sets = Gen.Select(Gen.Guid.Array[0, 40], Gen.Guid.Array[0, 10]);

        sets.Sample(set =>
        {
            Guid[] ids = [.. set.Ids.Where(g => g != Guid.Empty).Distinct()];
            using AssetPack pack = Open(PackWriter.Write([.. ids.Select(g => new PackEntry(g.ToString(), "BLOB", []))])).Value;

            List<AssetId> model = [.. ids.Select(g => AssetId.Parse(g.ToString())).Order()];
            foreach (AssetId probe in model.Concat(set.Misses.Select(g => AssetId.FromGuid(g))).Append(default))
            {
                int expected = model.BinarySearch(probe);
                bool found = pack.TryFind(probe, out int index);

                Assert.Equal(expected >= 0, found);
                Assert.Equal(expected >= 0 ? expected : -1, index);
            }
        });
    }

    [Theory]
    [InlineData(3, TestPacks.FirstId, 0)] // The first entry.
    [InlineData(3, TestPacks.SecondId, 1)]
    [InlineData(3, TestPacks.ThirdId, 2)] // The last entry.
    [InlineData(3, "00000000-0000-0000-0000-000000000001", -1)] // Below the first.
    [InlineData(3, LowId, -1)] // Between the first and the second.
    [InlineData(3, "cccccccc-dddd-4eee-8fff-000000000001", -1)] // Just above the last.
    [InlineData(3, ZeroId, -1)] // default(AssetId).
    [InlineData(1, TestPacks.FirstId, 0)] // The only entry.
    [InlineData(1, "11111111-2222-4333-8444-555555555554", -1)] // Just below the only entry.
    [InlineData(1, "11111111-2222-4333-8444-555555555556", -1)] // Just above the only entry.
    [InlineData(0, TestPacks.FirstId, -1)] // No entries.
    public void TryFind_FirstLastOnly(int entryCount, string id, int expected)
    {
        PackEntry[] entries = [.. TestPacks.Typical.OrderBy(e => AssetId.Parse(e.Id)).Take(entryCount)];
        using AssetPack pack = Open(PackWriter.Write(entries)).Value;

        bool found = pack.TryFind(AssetId.FromGuid(Guid.Parse(id)), out int index);

        Assert.Equal(expected >= 0, found);
        Assert.Equal(expected, index);
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        using AssetPack pack = Open(DependencyPack()).Value;
        AssetId[] probes = [.. new[] { TestPacks.FirstId, TestPacks.SecondId, TestPacks.ThirdId, LowId, HigherId }.Select(AssetId.Parse)];

        // Warm up the measured calls, so first-use runtime work stays out of the window.
        long checksum = Exercise(pack, probes);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            checksum += Exercise(pack, probes);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [Fact]
    public void Lookups_AfterDispose_StillAnswer()
    {
        // The lookups read only the table of contents read at open, so they keep answering after Dispose; only reads
        // of entry data need the stream.
        AssetPack pack = Open(DependencyPack()).Value;
        pack.Dispose();

        Assert.Equal(AssetId.Parse(TestPacks.ThirdId), pack.GetEntry(2).Id);
        Assert.Equal([AssetId.Parse(TestPacks.FirstId), AssetId.Parse(LowId)], pack.GetDependencies(2).ToArray());
        Assert.True(pack.TryFind(AssetId.Parse(TestPacks.SecondId), out int index));
        Assert.Equal(1, index);
    }

    // Reads every entry's dependencies and finds each probe, folding the results into a checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(AssetPack pack, AssetId[] probes)
    {
        long checksum = 0;
        for (int i = 0; i < pack.EntryCount; i++)
        {
            foreach (AssetId dependency in pack.GetDependencies(i))
            {
                checksum += dependency.GetHashCode();
            }
        }

        foreach (AssetId probe in probes)
        {
            checksum += pack.TryFind(probe, out int index) ? index + 1 : -1;
        }

        return checksum;
    }

    private static byte[] DependencyPack() => PackWriter.Write(DependencyEntries);

    // The dependency pack with bytes written into one entry, its CRCs rewritten to match.
    private static byte[] Patched(int entry, int offset, params byte[] bytes) =>
        PackWriter.WithEntryBytes(DependencyPack(), entry, offset, bytes);

    // The pack with ids written at positions of the dependency table, its CRCs rewritten to match.
    private static byte[] WithDependencies(byte[] pack, params (int Position, string Id)[] ids)
    {
        foreach ((int position, string id) in ids)
        {
            PackWriter.WithTocBytes(pack, DependencyTable + (PackWriter.IdSize * position), PackWriter.IdBytes(id));
        }

        return pack;
    }

    private static byte[] Le16(ushort value)
    {
        byte[] bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Le32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Le64(ulong value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }

    private static Result<AssetPack> Open(byte[] pack) => AssetPack.Open(new TrackingStream(pack), PackName);

    private static void AssertFailure(Result<AssetPack> result, string message)
    {
        Assert.True(result.IsFailure, "Expected the pack to fail to open.");
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal(message, result.Error.Message);
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
