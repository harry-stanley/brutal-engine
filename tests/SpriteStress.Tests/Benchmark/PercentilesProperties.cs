using System;
using CsCheck;
using SpriteStress.Benchmark;
using Xunit;

namespace SpriteStress.Tests.Benchmark;

/// <summary>Invariants of the nearest-rank rule over random sorted values.</summary>
public sealed class PercentilesProperties
{
    [Fact]
    public void MedianWithinMinMax()
    {
        // Coarse values as well as fine ones, so duplicates and ties are common.
        Gen.Select(Gen.Double[-1e6, 1e6].Array[1, 300], Gen.Bool).Sample((values, coarse) =>
        {
            double[] sorted = Array.ConvertAll(values, value => coarse ? Math.Round(value / 1e5) : value);
            Array.Sort(sorted);

            double median = Percentiles.NearestRank(sorted, 50);
            double p99 = Percentiles.NearestRank(sorted, 99);

            Assert.InRange(median, sorted[0], sorted[^1]);
            Assert.InRange(p99, median, sorted[^1]);
            Assert.Contains(median, sorted);

            // At least half of the values are at or below the median, and more than half at or above it.
            int atOrBelow = Array.FindAll(sorted, value => value <= median).Length;
            int atOrAbove = Array.FindAll(sorted, value => value >= median).Length;
            Assert.True(atOrBelow * 2 >= sorted.Length, $"{atOrBelow} of {sorted.Length} at or below the median");
            Assert.True(atOrAbove * 2 > sorted.Length, $"{atOrAbove} of {sorted.Length} at or above the median");
        });
    }
}
