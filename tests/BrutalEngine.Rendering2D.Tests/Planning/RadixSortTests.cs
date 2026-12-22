using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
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

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(20, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void FewEntries_SkipTheCounters(int count, bool skipped)
    {
        // Two of the four digits vary, with three values each, so most keys tie; ties keep the order of the indices.
        ulong[] keys = [.. Enumerable.Range(0, count).Select(i => Key(i, 0b0101))];
        uint[] indices = [.. Enumerable.Range(0, count).Select(i => (uint)(1000 - i))];
        int[] order = [.. Enumerable.Range(0, count).OrderBy(i => keys[i])];
        ulong[] expectedKeys = [.. order.Select(i => keys[i])];
        uint[] expectedIndices = [.. order.Select(i => indices[i])];
        using SpritePlanScratch scratch = new(new PlanningAllocator(), count);
        scratch.Counters.Fill(uint.MaxValue);

        int passes = RadixSort.SortStable(keys, indices, scratch);

        Assert.Equal(expectedKeys, keys);
        Assert.Equal(expectedIndices, indices);
        Assert.Equal(skipped ? 0 : 2, passes);
        Assert.Equal(skipped, scratch.Counters.Count(uint.MaxValue) == SpritePlanScratch.CounterCount);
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
    public void SortAndBuild_DoNotAllocate()
    {
        // 100,000 entries over 4 layers, 3 modes, 300 textures and 200 materials: every pass runs, and the scratch grows
        // from 1 entry and both tables from 128 values inside the window.
        const int Count = 100_000;
        var modes = new LayerSortMode[RenderLayer.Count];
        (modes[1], modes[2]) = (LayerSortMode.YSort, LayerSortMode.Submission);
        var sprites = new Sprite2D[Count];
        uint[] visible = new uint[Count];
        for (int i = 0; i < Count; i++)
        {
            uint random = (uint)(Mix(i) >> 32);
            sprites[i].Layer = new RenderLayer((int)(random % 4));
            sprites[i].Order = (short)(random >> 16);
            sprites[i].Transform.M32 = random % 1000;
            sprites[i].Texture = Unsafe.BitCast<ulong, TextureViewHandle>(random % 300);
            sprites[i].Material = new MaterialHandle((ushort)(random % 200), 0);
            visible[i] = (uint)i;
        }

        // Warm-up: the same calls once on another scratch.
        HeapAllocator allocator = new();
        long warm = Frames(new SpritePlanScratch(allocator, 1), sprites, visible, modes);
        SpritePlanScratch scratch = new(allocator, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Frames(scratch, sprites, visible, modes);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(warm, checksum);
        Assert.NotEqual(0, checksum);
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

        // The entries, the counters, the two tables and the batches; every block they grew out of is already freed.
        Assert.Equal(5, allocator.LiveAllocations);
        scratch.Dispose();
        allocator.ThrowIfLeaks();

        // A second Dispose does nothing.
        scratch.Dispose();
    }

    // Three frames through the planner, then Dispose.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Frames(SpritePlanScratch scratch, Sprite2D[] sprites, uint[] visible, LayerSortMode[] modes)
    {
        long checksum = 0;
        for (int frame = 0; frame < 3; frame++)
        {
            scratch.BeginFrame();
            ReadOnlySpan<uint> order = SpritePlanner.Sort(sprites, visible, modes, scratch);
            for (int i = 0; i < order.Length; i++)
            {
                checksum += (long)i * order[i];
            }
        }

        scratch.Dispose();
        return checksum;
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
