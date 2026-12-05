using System;
using BrutalEngine.Runtime.Crash;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Crash;

public sealed class FrameTimingRingTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(119)]
    [InlineData(120)] // exactly full: the write position is back at slot 0
    [InlineData(121)] // the first wrap replaces the oldest
    [InlineData(240)]
    [InlineData(241)]
    [InlineData(1_000)]
    public void Wraps_InOrder(int added)
    {
        var ring = new FrameTimingRing();
        for (int i = 1; i <= added; i++)
        {
            ring.Add(TimeSpan.FromTicks(i));
        }

        // A destination longer than needed: only the first Count elements are written.
        var destination = new TimeSpan[FrameTimingRing.Capacity + 5];
        destination.AsSpan().Fill(TimeSpan.MinValue);
        int copied = ring.CopyTo(destination);

        int expected = Math.Min(added, 120);
        Assert.Equal(expected, copied);
        Assert.Equal(expected, ring.Count);
        for (int i = 0; i < expected; i++)
        {
            // Oldest first: the newest 120 of 1..added, ending with the last added.
            Assert.Equal(TimeSpan.FromTicks(added - expected + 1 + i), destination[i]);
        }

        for (int i = expected; i < destination.Length; i++)
        {
            Assert.Equal(TimeSpan.MinValue, destination[i]);
        }
    }

    [Fact]
    public void CopyTo_ExactLength_CopiesAll()
    {
        var ring = new FrameTimingRing();
        ring.Add(TimeSpan.FromMilliseconds(16));
        ring.Add(TimeSpan.FromMilliseconds(17));

        var destination = new TimeSpan[2];
        Assert.Equal(2, ring.CopyTo(destination));
        Assert.Equal([TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(17)], destination);
    }

    [Fact]
    public void CopyTo_DestinationShorterThanCount_Throws()
    {
        var ring = new FrameTimingRing();
        ring.Add(TimeSpan.FromMilliseconds(16));
        ring.Add(TimeSpan.FromMilliseconds(17));
        var destination = new TimeSpan[1];

        ArgumentException exception = Assert.Throws<ArgumentException>(() => ring.CopyTo(destination));

        Assert.Equal("destination", exception.ParamName);
        Assert.Contains("shorter than Count", exception.Message, StringComparison.Ordinal);
        Assert.Equal(default, destination[0]);
        Assert.Equal(2, ring.Count);
    }

    [Fact]
    public void CopyTo_EmptyRing_EmptyDestination_ReturnsZero()
    {
        var ring = new FrameTimingRing();

        Assert.Equal(0, ring.CopyTo([]));
    }

    [Fact]
    public void Add_DoesNotAllocate()
    {
        var ring = new FrameTimingRing();
        ring.Add(TimeSpan.FromMilliseconds(1)); // warm-up outside the window

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            ring.Add(TimeSpan.FromTicks(i)); // more than eight times round the ring, so the wrap runs inside the window
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(FrameTimingRing.Capacity, ring.Count);
    }
}
