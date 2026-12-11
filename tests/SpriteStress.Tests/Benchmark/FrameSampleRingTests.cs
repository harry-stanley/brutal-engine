using System;
using SpriteStress.Benchmark;
using Xunit;

namespace SpriteStress.Tests.Benchmark;

/// <summary>The sample ring: what it keeps and in which order, GPU times set later, misuse, and no allocation.</summary>
public sealed class FrameSampleRingTests
{
    [Fact]
    public void Record_DoesNotAllocate()
    {
        FrameSampleRing ring = new(1_000);
        FrameSampleRing warm = new(2);
        Record(warm, 3);
        warm.SetGpu(0, 1.0);
        double checksum = warm[1].CpuMilliseconds;

        // 1,000 frames recorded, each GPU time set and each sample read back, as the benchmark does.
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            ring.Record(new FrameSample(i, i, i * 0.5, double.NaN));
            ring.SetGpu(i, i * 0.25);
            checksum += ring[i].CpuMilliseconds + ring[i].GpuMilliseconds;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1_000, ring.Count);
        Assert.True(checksum > 0);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 4)]
    [InlineData(3, 2)]
    [InlineData(3, 3)]
    [InlineData(3, 4)]
    [InlineData(3, 7)]
    [InlineData(4, 9)]
    [InlineData(40, 95)]
    public void Record_KeepsNewestOldestFirst(int capacity, int recorded)
    {
        FrameSampleRing ring = new(capacity);

        Record(ring, recorded);

        int kept = Math.Min(capacity, recorded);
        Assert.Equal((capacity, kept), (ring.Capacity, ring.Count));
        for (int i = 0; i < kept; i++)
        {
            Assert.Equal(Sample(recorded - kept + i), ring[i]);
        }
    }

    [Fact]
    public void SetGpu_AfterWrap_ChangesOnlyThatSamplesGpuTime()
    {
        FrameSampleRing ring = new(3);
        Record(ring, 5);

        ring.SetGpu(1, 2.5);

        Assert.Equal(Sample(2), ring[0]);
        Assert.Equal(Sample(3) with { GpuMilliseconds = 2.5 }, ring[1]);
        Assert.Equal(Sample(4), ring[2]);
    }

    [Theory]
    [InlineData(0, -1)]
    [InlineData(0, 0)]
    [InlineData(2, -1)]
    [InlineData(2, 2)]
    [InlineData(5, 3)]
    public void Index_OutsideCount_Throws(int recorded, int index)
    {
        FrameSampleRing ring = new(3);
        Record(ring, recorded);

        Assert.Throws<ArgumentOutOfRangeException>(nameof(index), () => ring[index]);
        Assert.Throws<ArgumentOutOfRangeException>(nameof(index), () => ring.SetGpu(index, 1.0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_CapacityBelowOne_Throws(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(nameof(capacity), () => new FrameSampleRing(capacity));
    }

    [Theory]
    [InlineData(4.0, double.NaN, 4.0)]
    [InlineData(4.0, 0.5, 4.5)]
    [InlineData(0.0, 2.25, 2.25)]
    public void CpuMilliseconds_SimulationPlusRenderWhenThereIsOne(double simulation, double render, double expected)
    {
        FrameSample sample = new(7, simulation, render, 9.0);

        Assert.Equal(expected, sample.CpuMilliseconds);
    }

    // Distinct values per sample and per field.
    private static FrameSample Sample(int i) => new(i, i + 0.5, i + 0.25, double.NaN);

    private static void Record(FrameSampleRing ring, int count)
    {
        for (int i = 0; i < count; i++)
        {
            ring.Record(Sample(i));
        }
    }
}
