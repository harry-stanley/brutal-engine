using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

public sealed class RadixSortTests
{
    // Every choice of the four 16-bit digits that vary, by bit: from none (no pass runs) to all four.
    public static TheoryData<int> VaryingDigits => [.. Enumerable.Range(0, 16)];

    [Theory]
    [MemberData(nameof(VaryingDigits))]
    public void PassSkipping_SameResult(int varying)
    {
        const int Count = 500;
        ulong[] keys = [.. Enumerable.Range(0, Count).Select(i => Key(i, varying))];
        uint[] indices = [.. Enumerable.Range(0, Count).Select(i => (uint)(1000 + i))];

        // The reference: LINQ's OrderBy is a stable comparison sort, and only one stable order exists. Three values per
        // digit give at most 81 different keys, so every row has ties.
        int[] order = [.. Enumerable.Range(0, Count).OrderBy(i => keys[i])];
        ulong[] expectedKeys = [.. order.Select(i => keys[i])];
        uint[] expectedIndices = [.. order.Select(i => indices[i])];
        Assert.True(expectedKeys.Distinct().Count() <= 81);

        // Without skipping: a key of 0 in front and one of all ones at the end differ in every digit, so all four passes
        // run, and taking the two out again leaves the order of the rest.
        ulong[] allKeys = [0, .. keys, ulong.MaxValue];
        uint[] allIndices = [0, .. indices, 1];
        using SpritePlanScratch scratch = new(new PlanningAllocator(), Count + 2);
        Assert.Equal(4, RadixSort.SortStable(allKeys, allIndices, scratch));
        Assert.Equal(expectedKeys, allKeys[1..^1]);
        Assert.Equal(expectedIndices, allIndices[1..^1]);

        int passes = RadixSort.SortStable(keys, indices, scratch);

        Assert.Equal(BitOperations.PopCount((uint)varying), passes);
        Assert.Equal(expectedKeys, keys);
        Assert.Equal(expectedIndices, indices);
    }

    [Fact]
    public void SingleKey_ZeroPasses()
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        ulong[] keys = [0xFEDC_BA98_7654_3210];
        uint[] indices = [7];

        Assert.Equal(0, RadixSort.SortStable(keys, indices, scratch));
        Assert.Equal([0xFEDC_BA98_7654_3210], keys);
        Assert.Equal([7u], indices);

        // No key at all is no pass either.
        Assert.Equal(0, RadixSort.SortStable([], [], scratch));
    }

    [Fact]
    public void SortStable_InvalidInput_ThrowsAndMovesNothing()
    {
        SpritePlanScratch scratch = new(new PlanningAllocator(), 3);
        ulong[] keys = [4, 3, 2, 1];
        uint[] indices = [0, 1, 2, 3];

        // One index short, then one key more than the scratch has room for.
        Assert.Equal("indices", Assert.Throws<ArgumentException>(() => RadixSort.SortStable(keys, indices.AsSpan(1), scratch)).ParamName);
        Assert.Equal("scratch", Assert.Throws<ArgumentException>(() => RadixSort.SortStable(keys, indices, scratch)).ParamName);
        scratch.Dispose();
        Assert.Throws<ObjectDisposedException>(() => RadixSort.SortStable(keys, indices.AsSpan(1), scratch));

        Assert.Equal([4, 3, 2, 1], keys);
        Assert.Equal([0, 1, 2, 3], indices);
    }

    [Fact]
    public void Scratch_FreesEverything()
    {
        PlanningAllocator allocator = new();
        SpritePlanScratch scratch = new(allocator, 1);
        for (uint i = 0; i < 300; i++)
        {
            _ = scratch.AssignTextureSlot(Unsafe.BitCast<ulong, TextureViewHandle>(i));
            _ = scratch.AssignMaterialSlot(Unsafe.BitCast<uint, MaterialHandle>(i));
        }

        scratch.EnsureCapacity(1_000);
        _ = RadixSort.SortStable([2, 1], [0, 1], scratch);

        // The entries, the counters and the two tables; every block they grew out of is already freed.
        Assert.Equal(4, allocator.LiveAllocations);
        scratch.Dispose();
        allocator.ThrowIfLeaks();

        // A second Dispose does nothing.
        scratch.Dispose();
    }

    // Each varying digit is 0, 0x5555 or 0xAAAA; the others are the same in every key.
    private static ulong Key(int i, int varying)
    {
        ulong key = 0x1111_2222_3333_4444;
        for (int digit = 0; digit < 4; digit++)
        {
            if ((varying & (1 << digit)) != 0)
            {
                ulong value = (Mix(i) >> (40 + (digit * 4))) % 3 * 0x5555;
                key = (key & ~(0xFFFFul << (16 * digit))) | (value << (16 * digit));
            }
        }

        return key;
    }

    // A fixed scramble of i (SplitMix64's finaliser), so every run sorts the same data.
    private static ulong Mix(int i)
    {
        ulong z = unchecked((ulong)(i + 1) * 0x9E37_79B9_7F4A_7C15);
        z = unchecked((z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9);
        z = unchecked((z ^ (z >> 27)) * 0x94D0_49BB_1331_11EB);
        return z ^ (z >> 31);
    }
}
