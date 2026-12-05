using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary>
/// The children slab (docs/design/world.md, section 8, "Storage"): power-of-two ranges carved from one block, a free
/// list per class reused last in, first out, growth by doubling that keeps contents and fails all or nothing, the
/// walk stack, and disposal.
/// </summary>
public sealed class ChildrenSlabTests
{
    /// <summary>A count and the class that holds it: each power of two, the value just past it, and both ends.</summary>
    public static TheoryData<int, int> Classes => new()
    {
        { 1, 0 },
        { 2, 1 },
        { 3, 2 },
        { 4, 2 },
        { 5, 3 },
        { 16, 4 },
        { 17, 5 },
        { 1 << 30, 30 },
        { (1 << 30) + 1, 31 },
        { int.MaxValue, 31 },
    };

    [Theory]
    [MemberData(nameof(Classes))]
    public void ClassFor_ReturnsSmallestClassHoldingCount(int count, int expected) =>
        Assert.Equal(expected, ChildrenSlab.ClassFor(count));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void ClassFor_CountBelowOne_Throws(int count) =>
        Assert.Equal("count", Assert.Throws<ArgumentOutOfRangeException>(() => ChildrenSlab.ClassFor(count)).ParamName);

    [Fact]
    public void Constructor_InvalidArguments_Throw()
    {
        Assert.Equal("allocator", Assert.Throws<ArgumentNullException>(() => new ChildrenSlab(null!)).ParamName);
        Assert.Equal("maxCapacity", Assert.Throws<ArgumentOutOfRangeException>(() => new ChildrenSlab(new HeapAllocator(), 0)).ParamName);
        using ChildrenSlab smallest = new(new HeapAllocator(), 1);
        Assert.Equal(0, smallest.Rent(0));
        Assert.Equal(1, smallest.Capacity);
    }

    [Fact]
    public void Rent_CarvesConsecutiveRanges_GrowingByDoubling()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (ChildrenSlab slab = new(tracking))
        {
            Assert.Equal(0, slab.Capacity);
            Assert.Equal(0, slab.Rent(0));
            Assert.Equal(ChildrenSlab.InitialCapacity, slab.Capacity);
            Assert.Equal(1, slab.Rent(2));
            Assert.Equal(5, slab.Rent(1));
            Assert.Equal(7, slab.Used);

            // 7 + 16 = 23 slots: one doubling is enough. Then 23 + 64 = 87: doubled until it fits.
            Assert.Equal(7, slab.Rent(4));
            Assert.Equal(2 * ChildrenSlab.InitialCapacity, slab.Capacity);
            Assert.Equal(23, slab.Rent(6));
            Assert.Equal(128, slab.Capacity);
            Assert.Equal(87, slab.Used);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Return_ThenRent_ReusesTheLastReturnedRangeOfTheClassOnly()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (ChildrenSlab slab = new(tracking))
        {
            int first = slab.Rent(1);
            Assert.Equal(2, slab.Rent(1));
            int third = slab.Rent(1);
            slab.Return(first, 1);
            slab.Return(third, 1);

            // Another class never takes a class-1 range.
            int other = slab.Rent(0);
            Assert.Equal(6, other);
            Assert.Equal(third, slab.Rent(1));
            Assert.Equal(first, slab.Rent(1));
            Assert.Equal(7, slab.Rent(1));
            Assert.Equal(9, slab.Used);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Grow_KeepsFreeLists()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (ChildrenSlab slab = new(tracking))
        {
            int first = slab.Rent(1);
            _ = slab.Rent(1);
            int third = slab.Rent(1);
            slab.Return(first, 1);
            slab.Return(third, 1);

            // 6 + 16 = 22 slots: the block grows from 16 to 32 with both class-1 ranges still free.
            Assert.Equal(6, slab.Rent(4));
            Assert.Equal(2 * ChildrenSlab.InitialCapacity, slab.Capacity);
            Assert.Equal(third, slab.Rent(1));
            Assert.Equal(first, slab.Rent(1));
            Assert.Equal(22, slab.Rent(1));
            Assert.Equal(24, slab.Used);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Grow_KeepsEveryRangesContents()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (ChildrenSlab slab = new(tracking))
        {
            int[] starts = new int[5];
            for (int i = 0; i < starts.Length; i++)
            {
                starts[i] = slab.Rent(2);
                Span<Entity> range = slab.Range(starts[i], 4);
                for (int j = 0; j < 4; j++)
                {
                    range[j] = new Entity((uint)((10 * i) + j), 1);
                }
            }

            Assert.Equal(32, slab.Capacity);
            for (int i = 0; i < starts.Length; i++)
            {
                Span<Entity> range = slab.Range(starts[i], 4);
                for (int j = 0; j < 4; j++)
                {
                    Assert.Equal(new Entity((uint)((10 * i) + j), 1), range[j]);
                }
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Rent_PastMaxCapacity_ThrowsOutOfMemory_Unchanged()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (ChildrenSlab slab = new(tracking, maxCapacity: 20))
        {
            Assert.Equal(0, slab.Rent(4));
            slab.Range(0, 16)[15] = new Entity(15, 2);
            Assert.Contains("it holds at most 20", Assert.Throws<InsufficientMemoryException>(() => slab.Rent(3)).Message, StringComparison.Ordinal);
            Assert.Equal(16, slab.Used);
            Assert.Equal(16, slab.Capacity);

            // Exactly the maximum fits: the bound is inclusive, and growth stops at it rather than doubling past it.
            Assert.Equal(16, slab.Rent(2));
            Assert.Equal(20, slab.Capacity);
            Assert.Equal(new Entity(15, 2), slab.Range(0, 16)[15]);
            Assert.Throws<InsufficientMemoryException>(() => slab.Rent(0));
            Assert.Equal(20, slab.Used);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Rent_AllocatorFails_LeavesSlabUnchanged()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (ChildrenSlab slab = new(failing))
        {
            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => slab.Rent(0));
            Assert.Equal(0, slab.Capacity);
            Assert.Equal(0, slab.Used);

            Assert.Equal(0, slab.Rent(3));
            slab.Range(0, 8)[7] = new Entity(7, 3);
            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => slab.Rent(4));
            Assert.Equal(16, slab.Capacity);
            Assert.Equal(8, slab.Used);
            Assert.Equal(new Entity(7, 3), slab.Range(0, 8)[7]);
            Assert.Equal(8, slab.Rent(3));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(ChildrenSlab.ClassCount)]
    [InlineData(int.MinValue)]
    public void RentAndReturn_InvalidClass_Throw_Unchanged(int sizeClass)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (ChildrenSlab slab = new(tracking))
        {
            int start = slab.Rent(0);
            Assert.Equal("sizeClass", Assert.Throws<ArgumentOutOfRangeException>(() => slab.Rent(sizeClass)).ParamName);
            Assert.Equal("sizeClass", Assert.Throws<ArgumentOutOfRangeException>(() => slab.Return(start, sizeClass)).ParamName);
            Assert.Equal(1, slab.Used);

            // The last class is valid: past the default maximum, it fails for lack of room, not as an invalid class.
            Assert.Throws<InsufficientMemoryException>(() => slab.Rent(ChildrenSlab.ClassCount - 1));
            Assert.Equal(1, slab.Rent(0));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(6, 0)]
    [InlineData(4, 1)]
    public void Return_RangeOutsideCarvedSlots_Throws_Unchanged(int start, int sizeClass)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (ChildrenSlab slab = new(tracking))
        {
            Assert.Equal(0, slab.Rent(2));
            Assert.Equal(4, slab.Rent(0));
            Assert.Equal("start", Assert.Throws<ArgumentOutOfRangeException>(() => slab.Return(start, sizeClass)).ParamName);

            // Nothing was linked into a free list: the next rent of the class carves new slots.
            Assert.Equal(5, slab.Rent(sizeClass));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(-1, 1, "start")]
    [InlineData(0, -1, "length")]
    [InlineData(-1, -1, "length")]
    [InlineData(4, 2, "start")]
    [InlineData(6, 0, "start")]
    public void Range_OutsideCarvedSlots_Throws(int start, int length, string paramName)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (ChildrenSlab slab = new(tracking))
        {
            _ = slab.Rent(2);
            _ = slab.Rent(0);
            Assert.Equal(paramName, Assert.Throws<ArgumentOutOfRangeException>(() => slab.Range(start, length)).ParamName);
            Assert.Equal(0, slab.Range(5, 0).Length);
            Assert.Equal(5, slab.Range(0, 5).Length);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void EnsureWalk_GrowsByDoubling_KeepsContents_FailsUnchanged()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (ChildrenSlab slab = new(failing))
        {
            Assert.Equal("ints", Assert.Throws<ArgumentOutOfRangeException>(() => slab.EnsureWalk(0)).ParamName);
            Span<int> walk = slab.EnsureWalk(1);
            Assert.Equal(ChildrenSlab.InitialWalkCapacity, slab.WalkCapacity);
            Assert.Equal(ChildrenSlab.InitialWalkCapacity, walk.Length);
            walk[^1] = 42;

            // Within capacity: the same stack, no growth.
            Assert.True(Unsafe.AreSame(ref walk[0], ref slab.EnsureWalk(ChildrenSlab.InitialWalkCapacity)[0]));

            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => slab.EnsureWalk(ChildrenSlab.InitialWalkCapacity + 1));
            Assert.Equal(ChildrenSlab.InitialWalkCapacity, slab.WalkCapacity);

            walk = slab.EnsureWalk((4 * ChildrenSlab.InitialWalkCapacity) - 1);
            Assert.Equal(4 * ChildrenSlab.InitialWalkCapacity, slab.WalkCapacity);
            Assert.Equal(4 * ChildrenSlab.InitialWalkCapacity, walk.Length);
            Assert.Equal(42, walk[ChildrenSlab.InitialWalkCapacity - 1]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Reuse_NoGrowth_FreedAtDispose()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        ChildrenSlab slab = new(tracking);
        int[] starts = new int[24];
        Churn(slab, starts);
        int capacity = slab.Capacity;
        int used = slab.Used;
        _ = slab.EnsureWalk(30);
        long allocations = tracking.TotalAllocationCount;

        // A stable set of lists: every cycle rents and returns the same classes, so nothing new is carved.
        for (int cycle = 0; cycle < 100; cycle++)
        {
            Churn(slab, starts);
            _ = slab.EnsureWalk(30);
        }

        Assert.Equal(capacity, slab.Capacity);
        Assert.Equal(used, slab.Used);
        Assert.Equal(allocations, tracking.TotalAllocationCount);

        slab.Dispose();
        tracking.ThrowIfLeaks();
        slab.Dispose();
        Assert.Equal(0, slab.Capacity);
        Assert.Equal(0, slab.Used);
        Assert.Equal(0, slab.WalkCapacity);
        Assert.Throws<ObjectDisposedException>(() => slab.Rent(0));
        Assert.Throws<ObjectDisposedException>(() => slab.Return(0, 0));
        Assert.Throws<ObjectDisposedException>(() => slab.Range(0, 0));
        Assert.Throws<ObjectDisposedException>(() => slab.EnsureWalk(1));

        // Disposal is checked before the arguments.
        Assert.Throws<ObjectDisposedException>(() => slab.Rent(-1));
        Assert.Throws<ObjectDisposedException>(() => slab.Return(-1, ChildrenSlab.ClassCount));
        Assert.Throws<ObjectDisposedException>(() => slab.Range(-1, -1));
        Assert.Throws<ObjectDisposedException>(() => slab.EnsureWalk(0));
    }

    [Fact]
    public void Ops_DoNotAllocate()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (ChildrenSlab slab = new(tracking))
        {
            int[] starts = new int[24];
            Churn(slab, starts);
            _ = slab.EnsureWalk(30);

            long before = GC.GetAllocatedBytesForCurrentThread();
            long checksum = 0;
            for (int cycle = 0; cycle < 1000; cycle++)
            {
                checksum += Churn(slab, starts);
                checksum += slab.EnsureWalk(30).Length;
                checksum += ChildrenSlab.ClassFor(cycle + 1);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.NotEqual(0, checksum);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void CarveAndGrowth_DoNotAllocate()
    {
        // Warm the same sequence on another slab first, so the window doesn't count first-use jitting. The heap
        // allocator allocates no managed memory, unlike the tracking allocator's bookkeeping.
        HeapAllocator heap = new();
        using (ChildrenSlab warm = new(heap))
        {
            _ = CarveAndGrow(warm);
        }

        using ChildrenSlab slab = new(heap);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = CarveAndGrow(slab);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
        Assert.Equal(128, slab.Capacity);
        Assert.Equal(4 * ChildrenSlab.InitialWalkCapacity, slab.WalkCapacity);
    }

    // Carves without growth and with growths of one and of several doublings, and grows the walk stack twice.
    private static long CarveAndGrow(ChildrenSlab slab)
    {
        long checksum = slab.Rent(0);
        checksum += slab.Rent(1);
        checksum += slab.Rent(4);
        checksum += slab.Rent(6);
        checksum += slab.Capacity;
        checksum += slab.EnsureWalk(1).Length;
        checksum += slab.EnsureWalk((3 * ChildrenSlab.InitialWalkCapacity) + 1).Length;
        return checksum;
    }

    // Rents a range of each class 0-5 four times, writes and reads them back through Range, then returns them all.
    private static long Churn(ChildrenSlab slab, int[] starts)
    {
        long checksum = 0;
        for (int i = 0; i < starts.Length; i++)
        {
            int sizeClass = i % 6;
            starts[i] = slab.Rent(sizeClass);
            Span<Entity> range = slab.Range(starts[i], 1 << sizeClass);
            range[^1] = new Entity((uint)i, 1);
            checksum += range[^1].Index + starts[i];
        }

        for (int i = 0; i < starts.Length; i++)
        {
            slab.Return(starts[i], i % 6);
        }

        return checksum;
    }
}
