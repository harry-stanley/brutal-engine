using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Audio.Threading;
using Xunit;

namespace BrutalEngine.Audio.Tests.Threading;

public sealed class ManagedRingTests
{
    private const int Iterations = 1_000;
    private const int MaxCollections = 10;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(65_537)]
    [InlineData(131_072)]
    [InlineData(-2)]
    public void Capacity_NotPowerOfTwoOrOutOfRange_Throws(int capacity)
    {
        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => new ManagedRing<long>(capacity));

        Assert.Equal("capacity", e.ParamName);
        Assert.Contains("power of two from 2 to 65,536", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(65_536)]
    public void Capacity_Edges_Accepted(int capacity)
    {
        ManagedRing<long> ring = new(capacity);

        Assert.Equal(capacity, ring.Capacity);
        Assert.Equal(0, ring.Count);
        Assert.Equal(capacity, ring.FreeSlots);
        for (long i = 0; i < capacity; i++)
        {
            Assert.True(ring.TryWrite(i));
        }

        Assert.False(ring.TryWrite(capacity));
        ring.Publish();
        Assert.Equal(Ring.Sequence(capacity), Ring.Drain(ring));
    }

    [Fact]
    public void TryRead_BeforePublish_False_AfterPublish_InOrder()
    {
        ManagedRing<long> ring = new(8);
        Assert.True(ring.TryWrite(10));
        Assert.True(ring.TryWrite(11));

        Assert.False(ring.TryRead(out long early));
        Assert.Equal(0, early);
        Assert.Equal(0, ring.Count);

        ring.Publish();
        Assert.Equal(2, ring.Count);
        Assert.True(ring.TryWrite(12));
        Assert.Equal([10, 11], Ring.Drain(ring));
        ring.Publish();
        Assert.Equal([12], Ring.Drain(ring));
    }

    [Fact]
    public void Full_TryWriteFalse_RingUnchanged()
    {
        ManagedRing<long> ring = new(4);
        for (long i = 0; i < 4; i++)
        {
            Assert.True(ring.TryWrite(i));
        }

        ring.Publish();
        Assert.False(ring.TryWrite(99));

        Assert.Equal(4, ring.Count);
        Assert.Equal(0, ring.FreeSlots);
        Assert.Equal([0, 1, 2, 3], Ring.Drain(ring));
    }

    [Fact]
    public void Full_ReadOne_ExactlyOneWriteFits()
    {
        ManagedRing<long> ring = new(4);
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

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void Wraparound_KeepsOrder(int capacity)
    {
        ManagedRing<long> ring = new(capacity);
        long total = 10L * capacity;
        long written = 0;
        long read = 0;
        for (int step = 0; read < total; step++)
        {
            Assert.True(step < 100 * capacity, "the ring stopped making progress");
            for (int i = 0; i <= step % capacity && written < total && ring.TryWrite(written); i++)
            {
                written++;
            }

            ring.Publish();
            for (int i = 0; i <= (step * 3) % capacity && ring.TryRead(out long entry); i++)
            {
                Assert.Equal(read, entry);
                read++;
            }
        }

        Assert.False(ring.TryRead(out _));
    }

    [Fact]
    public void RecordDrop_CountedForConsumer()
    {
        ManagedRing<long> ring = new(2);
        Assert.Equal(0, ring.DroppedCount);

        for (int i = 0; i < 1_000; i++)
        {
            ring.RecordDrop();
        }

        Assert.Equal(1_000, ring.DroppedCount);
        Assert.Equal(2, ring.FreeSlots);
        Assert.Equal(0, ring.Count);
    }

    [Fact]
    public void TryRead_ClearsTheSlot_KeepsNoReference()
    {
        ManagedRing<ManagedPayload> ring = new(4);

        WeakReference detail = WriteAndRead(ring);

        for (int i = 0; i < MaxCollections && detail.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(detail.IsAlive);
    }

    [Fact]
    public void Operations_DoNotAllocate()
    {
        ManagedRing<ManagedPayload> ring = new(4);
        object detail = new();

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        long checksum = Exercise(ring, detail, 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(ring, detail, Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    /// <summary>Writes and reads one entry holding a fresh object, and returns a weak reference to that object.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WriteAndRead(ManagedRing<ManagedPayload> ring)
    {
        object detail = new();
        Assert.True(ring.TryWrite(new ManagedPayload(1, detail)));
        ring.Publish();
        Assert.True(ring.TryRead(out ManagedPayload entry));
        Assert.Same(detail, entry.Detail);
        return new WeakReference(detail);
    }

    /// <summary>
    /// Drives every operation through its success and refusal paths, folding each result into a checksum so none is
    /// dropped: a full write refused, a drop recorded, an empty read refused.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(ManagedRing<ManagedPayload> ring, object detail, int iterations)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            while (ring.TryWrite(new ManagedPayload(i, detail)))
            {
                checksum++;
            }

            ring.RecordDrop();
            ring.Publish();
            checksum += ring.Count + ring.FreeSlots + ring.Capacity + ring.DroppedCount;
            while (ring.TryRead(out ManagedPayload entry))
            {
                checksum += entry.Sequence + (entry.Detail == detail ? 1 : 0);
            }
        }

        return checksum;
    }
}
