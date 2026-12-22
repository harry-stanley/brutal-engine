using System;
using System.Linq;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

public sealed class SpritePlanScratchTests
{
    [Fact]
    public void Constructor_InvalidArguments_Throw()
    {
        PlanningAllocator allocator = new();

        Assert.Equal("allocator", Assert.Throws<ArgumentNullException>(() => new SpritePlanScratch(null!, 1)).ParamName);
        Assert.Equal("capacity", Assert.Throws<ArgumentOutOfRangeException>(() => new SpritePlanScratch(allocator, 0)).ParamName);
        Assert.Equal(0, allocator.TotalAllocations);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    public void Constructor_AllocatorFails_FreesEverything(int succeeded, bool outOfMemory)
    {
        // The other failure is the type a tracking allocator throws when its inner allocator misbehaves.
        PlanningAllocator allocator = new() { FailAfter = succeeded };
        if (!outOfMemory)
        {
            allocator.Failure = new InvalidOperationException("Injected by the test.");
        }

        Exception thrown = Assert.ThrowsAny<Exception>(() => new SpritePlanScratch(allocator, 8));

        Assert.Same(allocator.Failure, thrown);
        Assert.Equal(succeeded, allocator.TotalAllocations);
        allocator.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(3, 0, 3)]
    [InlineData(3, 3, 3)]
    [InlineData(3, 4, 6)]
    [InlineData(3, 6, 6)]
    [InlineData(3, 13, 24)]
    public void EnsureCapacity_DoublesUntilItFits(int initial, int entries, int expected)
    {
        PlanningAllocator allocator = new();
        using SpritePlanScratch scratch = new(allocator, initial);

        scratch.EnsureCapacity(entries);
        Assert.Equal(expected, scratch.Capacity);
        Assert.Equal(expected == initial ? 5 : 6, allocator.TotalAllocations);
        Assert.Equal(5, allocator.LiveAllocations);

        // It never shrinks.
        scratch.EnsureCapacity(1);
        Assert.Equal(expected, scratch.Capacity);
    }

    [Fact]
    public void Spans_AfterGrowth_DontOverlap()
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 3);
        scratch.EnsureCapacity(20);

        scratch.Keys.Fill(1);
        scratch.KeysCopy.Fill(2);
        scratch.Indices.Fill(3);
        scratch.IndicesCopy.Fill(4);
        scratch.Counters.Fill(5);

        Assert.Equal((24, 24), (scratch.Keys.Length, scratch.Keys.Count(1ul)));
        Assert.Equal((24, 24), (scratch.KeysCopy.Length, scratch.KeysCopy.Count(2ul)));
        Assert.Equal((24, 24), (scratch.Indices.Length, scratch.Indices.Count(3u)));
        Assert.Equal((24, 24), (scratch.IndicesCopy.Length, scratch.IndicesCopy.Count(4u)));
        Assert.Equal((65_536, 65_536), (scratch.Counters.Length, scratch.Counters.Count(5u)));
    }

    [Theory]
    [InlineData(1_073_741_825)]
    [InlineData(int.MaxValue)]
    public void EnsureCapacity_PastTheLastDoubling_AsksForTheLargestCapacity(int entries)
    {
        // Doubling 2^30 would overflow an int. The request is refused, so nothing this large is really allocated.
        PlanningAllocator allocator = new();
        using SpritePlanScratch scratch = new(allocator, 4);
        scratch.Keys.Fill(7);
        allocator.FailAfter = 0;

        Assert.Throws<InsufficientMemoryException>(() => scratch.EnsureCapacity(entries));

        // 2,147,483,647 entries of 24 bytes: two keys and two indices each.
        Assert.Equal(51_539_607_528ul, allocator.LastByteCount);

        // The failed growth kept the old block and its contents.
        Assert.Equal(4, scratch.Capacity);
        Assert.Equal(4, scratch.Keys.Count(7ul));
    }

    [Fact]
    public void EnsureCapacity_Negative_Throws()
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 4);

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => scratch.EnsureCapacity(-1));

        Assert.Equal("entries", e.ParamName);
        Assert.Equal(4, scratch.Capacity);
    }

    [Fact]
    public void AddBatch_WhenFull_DoublesAndKeepsTheBatches()
    {
        PlanningAllocator allocator = new();
        using SpritePlanScratch scratch = new(allocator, 1);
        SpriteBatch[] batches = [.. Enumerable.Range(0, 200).Select(i => new SpriteBatch(i, i + 1, default, new MaterialHandle((ushort)i, 1), BatchKind.Sprites))];
        Assert.True(scratch.Batches.IsEmpty);

        // 64 fit, the 65th takes a block of 128 and the 129th one of 256. The entries' room stays as it is.
        for (int i = 0; i < batches.Length; i++)
        {
            scratch.AddBatch(batches[i]);
            Assert.Equal((i < 64 ? 64 : i < 128 ? 128 : 256, 1), (scratch.BatchCapacity, scratch.Capacity));
        }

        Assert.Equal(batches, scratch.Batches.ToArray());
        Assert.Equal((7, 5), (allocator.TotalAllocations, allocator.LiveAllocations));

        scratch.ClearBatches();
        Assert.True(scratch.Batches.IsEmpty);
        Assert.Equal(256, scratch.BatchCapacity);
    }

    [Fact]
    public void AddBatch_GrowthFails_LeavesTheScratchAsItWas()
    {
        PlanningAllocator allocator = new();
        using SpritePlanScratch scratch = new(allocator, 1);
        SpriteBatch[] batches = [.. Enumerable.Range(0, 64).Select(i => new SpriteBatch(i, 1, default, default, BatchKind.Sprites))];
        foreach (SpriteBatch batch in batches)
        {
            scratch.AddBatch(batch);
        }

        allocator.FailAfter = 0;

        Assert.Throws<InsufficientMemoryException>(() => scratch.AddBatch(default));

        Assert.Equal(64, scratch.BatchCapacity);
        Assert.Equal(batches, scratch.Batches.ToArray());
    }

    [Fact]
    public void Dispose_FreesEveryBlockOnce()
    {
        PlanningAllocator allocator = new();
        SpritePlanScratch scratch = new(allocator, 1);
        scratch.EnsureCapacity(1_000);
        for (ushort i = 0; i < 300; i++)
        {
            _ = scratch.AssignMaterialSlot(new MaterialHandle(i, 1));
        }

        // The entries, the counters, the two tables and the batches: each growth freed the block it replaced.
        Assert.Equal(5, allocator.LiveAllocations);
        scratch.Dispose();
        allocator.ThrowIfLeaks();

        // A second Dispose does nothing; the allocator throws for a block that's freed twice.
        scratch.Dispose();
    }

    [Theory]
    [InlineData("Keys")]
    [InlineData("KeysCopy")]
    [InlineData("Indices")]
    [InlineData("IndicesCopy")]
    [InlineData("Counters")]
    [InlineData("EnsureCapacity")]
    [InlineData("BeginFrame")]
    [InlineData("AssignTextureSlot")]
    [InlineData("AssignMaterialSlot")]
    [InlineData("Batches")]
    [InlineData("ClearBatches")]
    [InlineData("AddBatch")]
    public void Members_AfterDispose_Throw(string member)
    {
        SpritePlanScratch scratch = new(new PlanningAllocator(), 4);
        scratch.Dispose();

        // -1 is an argument EnsureCapacity rejects: the disposal check comes first.
        Action call = member switch
        {
            "Keys" => () => _ = scratch.Keys.Length,
            "KeysCopy" => () => _ = scratch.KeysCopy.Length,
            "Indices" => () => _ = scratch.Indices.Length,
            "IndicesCopy" => () => _ = scratch.IndicesCopy.Length,
            "Counters" => () => _ = scratch.Counters.Length,
            "EnsureCapacity" => () => scratch.EnsureCapacity(-1),
            "BeginFrame" => scratch.BeginFrame,
            "AssignTextureSlot" => () => _ = scratch.AssignTextureSlot(default),
            "Batches" => () => _ = scratch.Batches.Length,
            "ClearBatches" => scratch.ClearBatches,
            "AddBatch" => () => scratch.AddBatch(default),
            _ => () => _ = scratch.AssignMaterialSlot(default),
        };

        Assert.Throws<ObjectDisposedException>(call);
        Assert.Equal((0, 0), (scratch.Capacity, scratch.BatchCapacity));
    }
}
