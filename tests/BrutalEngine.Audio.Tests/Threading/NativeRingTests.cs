using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Threading;

public sealed class NativeRingTests : IDisposable
{
    private const int Iterations = 1_000;

    private readonly TrackingAllocator _allocator = new(new HeapAllocator(), nameof(NativeRingTests));

    public void Dispose() => _allocator.ThrowIfLeaks();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(65_535)]
    [InlineData(65_537)]
    [InlineData(131_072)]
    [InlineData(1 << 30)]
    [InlineData(-2)]
    [InlineData(int.MinValue)]
    public void Capacity_NotPowerOfTwoOrOutOfRange_Throws(int capacity)
    {
        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => new NativeRing<long>(capacity, _allocator));

        Assert.Equal("capacity", e.ParamName);
        Assert.Contains("power of two from 2 to 65,536", e.Message, StringComparison.Ordinal);
        Assert.Equal(0, _allocator.TotalAllocationCount);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(65_536)]
    public void Capacity_Edges_Accepted(int capacity)
    {
        using NativeRing<CommandPayload> ring = new(capacity, _allocator);

        Assert.Equal(capacity, ring.Capacity);
        Assert.Equal(0, ring.Count);
        Assert.Equal(capacity, ring.FreeSlots);
        NativeAllocationInfo block = Assert.Single(_allocator.GetLiveAllocations());
        Assert.Equal((nuint)(capacity * 64), block.ByteCount);
        Assert.Equal((nuint)64, block.Alignment);
    }

    [Fact]
    public void Capacity_LastSlot_HoldsAnEntry()
    {
        const int Capacity = 65_536;
        using NativeRing<CommandPayload> ring = new(Capacity, _allocator);

        for (int i = 0; i < Capacity; i++)
        {
            Assert.True(ring.TryWrite(CommandPayload.For(i)));
        }

        Assert.False(ring.TryWrite(CommandPayload.For(Capacity)));
        ring.Publish();
        for (int i = 0; i < Capacity; i++)
        {
            Assert.True(ring.TryRead(out CommandPayload entry));
            Assert.True(entry.Matches(i), $"entry {i} read back as {entry.Sequence}");
        }
    }

    [Fact]
    public void Constructor_NullAllocator_Throws()
    {
        ArgumentNullException e = Assert.Throws<ArgumentNullException>(() => new NativeRing<long>(4, null!));

        Assert.Equal("allocator", e.ParamName);
    }

    [Fact]
    public void Constructor_BadCapacityAndNullAllocator_CapacityWins()
    {
        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => new NativeRing<long>(3, null!));

        Assert.Equal("capacity", e.ParamName);
    }

    [Fact]
    public void TryRead_BeforePublish_False_AfterPublish_InOrder()
    {
        using NativeRing<long> ring = new(8, _allocator);
        Assert.True(ring.TryWrite(10));
        Assert.True(ring.TryWrite(11));
        Assert.True(ring.TryWrite(12));

        Assert.False(ring.TryRead(out long early));
        Assert.Equal(0, early);
        Assert.Equal(0, ring.Count);

        ring.Publish();
        Assert.Equal(3, ring.Count);
        Assert.Equal([10, 11, 12], Ring.Drain(ring));
        Assert.False(ring.TryRead(out _));
        Assert.Equal(0, ring.Count);
    }

    [Fact]
    public void Publish_EntriesStagedAfterIt_InvisibleUntilNextPublish()
    {
        using NativeRing<long> ring = new(8, _allocator);
        Assert.True(ring.TryWrite(1));
        ring.Publish();
        Assert.True(ring.TryWrite(2));
        Assert.True(ring.TryWrite(3));

        Assert.Equal(1, ring.Count);
        Assert.Equal([1], Ring.Drain(ring));

        ring.Publish();
        Assert.Equal([2, 3], Ring.Drain(ring));
    }

    [Fact]
    public void TryWrite_CopiesEveryWord()
    {
        using NativeRing<CommandPayload> ring = new(4, _allocator);
        var written = CommandPayload.For(0x0123_4567_89AB_CDEF);

        Assert.True(ring.TryWrite(written));
        ring.Publish();

        Assert.True(ring.TryRead(out CommandPayload read));
        Assert.True(read.Matches(0x0123_4567_89AB_CDEF));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Full_TryWriteFalse_RingUnchanged(bool published)
    {
        using NativeRing<long> ring = new(4, _allocator);
        for (long i = 0; i < 4; i++)
        {
            Assert.True(ring.TryWrite(i));
        }

        if (published)
        {
            ring.Publish();
        }

        int count = ring.Count;
        Assert.False(ring.TryWrite(99));
        Assert.False(ring.TryWrite(100));

        Assert.Equal(count, ring.Count);
        Assert.Equal(0, ring.FreeSlots);
        ring.Publish();
        Assert.Equal([0, 1, 2, 3], Ring.Drain(ring));
    }

    [Fact]
    public void Full_ReadOne_ExactlyOneWriteFits()
    {
        using NativeRing<long> ring = new(4, _allocator);
        for (long i = 0; i < 4; i++)
        {
            Assert.True(ring.TryWrite(i));
        }

        ring.Publish();
        Assert.True(ring.TryRead(out long first));
        Assert.Equal(0, first);

        Assert.Equal(1, ring.FreeSlots);
        Assert.True(ring.TryWrite(4));
        Assert.False(ring.TryWrite(5));
        ring.Publish();
        Assert.Equal([1, 2, 3, 4], Ring.Drain(ring));
    }

    [Fact]
    public void PartlyFull_ExactFit_EveryWriteSucceeds()
    {
        using NativeRing<long> ring = new(8, _allocator);
        for (long i = 0; i < 5; i++)
        {
            Assert.True(ring.TryWrite(i));
        }

        ring.Publish();
        Assert.True(ring.TryRead(out _));
        Assert.True(ring.TryRead(out _));
        Assert.Equal(5, ring.FreeSlots);

        for (long i = 5; i < 10; i++)
        {
            Assert.True(ring.TryWrite(i), $"write {i} of the exact fit");
        }

        Assert.Equal(0, ring.FreeSlots);
        Assert.False(ring.TryWrite(10));
        ring.Publish();
        Assert.Equal([2, 3, 4, 5, 6, 7, 8, 9], Ring.Drain(ring));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void Wraparound_KeepsOrder(int capacity)
    {
        using NativeRing<CommandPayload> ring = new(capacity, _allocator);
        long total = 10L * capacity;
        long written = 0;
        long read = 0;
        int step = 0;

        // Each round writes and reads a different number of entries, so the indices cross the end of the block at
        // every offset.
        while (read < total)
        {
            int writes = 1 + (step % capacity);
            for (int i = 0; i < writes && written < total && ring.TryWrite(CommandPayload.For(written)); i++)
            {
                written++;
            }

            ring.Publish();
            int reads = 1 + ((step * 3) % capacity);
            for (int i = 0; i < reads && ring.TryRead(out CommandPayload entry); i++)
            {
                Assert.True(entry.Matches(read), $"entry {read} read back as {entry.Sequence}");
                read++;
            }

            step++;
            Assert.True(step < 100 * capacity, "the ring stopped making progress");
        }

        Assert.Equal(total, written);
        Assert.False(ring.TryRead(out _));
    }

    [Fact]
    public void RecordDrop_CountedForConsumer()
    {
        using NativeRing<long> ring = new(4, _allocator);
        Assert.True(ring.TryWrite(7));
        ring.Publish();
        Assert.Equal(0, ring.DroppedCount);

        ring.RecordDrop();
        Assert.Equal(1, ring.DroppedCount);
        for (int i = 0; i < 999; i++)
        {
            ring.RecordDrop();
        }

        Assert.Equal(1_000, ring.DroppedCount);
        Assert.Equal(1, ring.Count);
        Assert.Equal(3, ring.FreeSlots);
        Assert.Equal([7], Ring.Drain(ring));
    }

    /// <summary>
    /// The command ring's pattern: each producer round copies pending entries until the ring is full and keeps the
    /// rest for the next round; the consumer reads a few per round. Every entry arrives once, in order.
    /// </summary>
    [Fact]
    public void StagedRetry_LosesNothing()
    {
        const int Total = 50;
        using NativeRing<long> ring = new(4, _allocator);
        List<long> received = [];
        long next = 0;
        int fullRounds = 0;

        for (int round = 0; received.Count < Total; round++)
        {
            Assert.True(round < 1_000, "the ring stopped making progress");
            while (next < Total && ring.TryWrite(next))
            {
                next++;
            }

            fullRounds += next < Total ? 1 : 0;
            ring.Publish();
            for (int i = 0; i < 3 && ring.TryRead(out long entry); i++)
            {
                received.Add(entry);
            }
        }

        Assert.Equal(Ring.Sequence(Total), received);
        Assert.True(fullRounds > 10, $"the ring was full in only {fullRounds} rounds");
        Assert.Equal(0, ring.DroppedCount);
    }

    [Fact]
    public void Operations_DoNotAllocate()
    {
        using NativeRing<CommandPayload> ring = new(4, _allocator);

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        long checksum = Exercise(ring, 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(ring, Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [Fact]
    public void Dispose_FreesEverything_Idempotent()
    {
        NativeRing<CommandPayload> ring = new(16, _allocator);
        Assert.True(ring.TryWrite(CommandPayload.For(1)));
        ring.Publish();
        Assert.Equal(1, _allocator.LiveAllocationCount);

        ring.Dispose();
        _allocator.ThrowIfLeaks();
        ring.Dispose();

        Assert.Equal(0, _allocator.LiveAllocationCount);
        Assert.Equal(1, _allocator.TotalAllocationCount);
    }

    [Theory]
    [InlineData(nameof(NativeRing<long>.TryWrite))]
    [InlineData(nameof(NativeRing<long>.Publish))]
    [InlineData(nameof(NativeRing<long>.TryRead))]
    [InlineData(nameof(NativeRing<long>.RecordDrop))]
    public void Operations_AfterDispose_Throw(string member)
    {
        NativeRing<long> ring = new(4, _allocator);
        Assert.True(ring.TryWrite(1));
        ring.Publish();
        ring.Dispose();

        Action call = member switch
        {
            nameof(NativeRing<long>.TryWrite) => () => ring.TryWrite(2),
            nameof(NativeRing<long>.Publish) => ring.Publish,
            nameof(NativeRing<long>.TryRead) => () => ring.TryRead(out _),
            _ => ring.RecordDrop,
        };

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(call);
        Assert.Contains(nameof(NativeRing<long>), e.ObjectName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Drives every operation through its success and refusal paths, folding each result into a checksum so none is
    /// dropped: a full write refused, a drop recorded, an empty read refused.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(NativeRing<CommandPayload> ring, int iterations)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            while (ring.TryWrite(CommandPayload.For(i)))
            {
                checksum++;
            }

            ring.RecordDrop();
            ring.Publish();
            checksum += ring.Count + ring.FreeSlots + ring.Capacity + ring.DroppedCount;
            while (ring.TryRead(out CommandPayload entry))
            {
                checksum += entry.Sequence;
            }
        }

        return checksum;
    }
}
