using System;
using SpriteStress.Benchmark;
using Xunit;

namespace SpriteStress.Tests.Benchmark;

/// <summary>The nearest-rank rule against hand-computed ranks, and its misuse.</summary>
public sealed class PercentilesTests
{
    // Values 1..count sorted; the percentile; the 1-based rank ceil(percent * count / 100), worked by hand.
    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 50, 1)]
    [InlineData(1, 100, 1)]
    [InlineData(2, 1, 1)]
    [InlineData(2, 50, 1)] // 1.0: the lower middle value of an even count
    [InlineData(2, 51, 2)] // 1.02
    [InlineData(2, 99, 2)] // 1.98
    [InlineData(3, 50, 2)] // 1.5
    [InlineData(10, 10, 1)]
    [InlineData(10, 11, 2)] // 1.1
    [InlineData(10, 50, 5)]
    [InlineData(10, 90, 9)]
    [InlineData(10, 91, 10)] // 9.1
    [InlineData(10, 99, 10)] // 9.9
    [InlineData(100, 1, 1)]
    [InlineData(100, 50, 50)]
    [InlineData(100, 99, 99)]
    [InlineData(100, 100, 100)]
    [InlineData(101, 50, 51)] // 50.5
    [InlineData(101, 99, 100)] // 99.99
    [InlineData(1_000, 50, 500)]
    [InlineData(1_000, 99, 990)]
    [InlineData(1_001, 99, 991)] // 990.99
    public void NearestRank_Table(int count, int percent, int rank)
    {
        // Distinct values, so the value names its rank: rank r holds r * 10 + 0.5.
        double[] sorted = new double[count];
        for (int i = 0; i < count; i++)
        {
            sorted[i] = ((i + 1) * 10.0) + 0.5;
        }

        Assert.Equal((rank * 10.0) + 0.5, Percentiles.NearestRank(sorted, percent));
    }

    [Fact]
    public void NearestRank_Empty_Throws()
    {
        Assert.Throws<ArgumentException>("sorted", () => Percentiles.NearestRank([], 50));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void NearestRank_PercentOutsideOneToHundred_Throws(int percent)
    {
        Assert.Throws<ArgumentOutOfRangeException>(nameof(percent), () => Percentiles.NearestRank([1.0, 2.0], percent));
    }
}
