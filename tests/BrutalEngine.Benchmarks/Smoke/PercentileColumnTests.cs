using System.Linq;
using BenchmarkDotNet.Mathematics;
using Xunit;

namespace BrutalEngine.Benchmarks.Smoke;

public sealed class PercentileColumnTests
{
    [Fact]
    public void P99_ColumnName_IsP99()
    {
        Assert.Equal("P99", PercentileColumn.P99.ColumnName);
        Assert.Equal("PercentileColumn.P99", PercentileColumn.P99.Id);
    }

    [Fact]
    public void P99_ValueOf_InterpolatesThe99thPercentile()
    {
        // 1, 2, ..., 100 in reverse order. The linear estimator (Hyndman-Fan type 7) puts the 99th percentile at
        // position (100 - 1) * 0.99 = 98.01 of the sorted values (from 0), so between 99 and 100: 99 + 0.01 * 1 = 99.01.
        Statistics statistics = new(Enumerable.Range(1, 100).Reverse().Select(v => (double)v));

        Assert.Equal(99.01, PercentileColumn.P99.ValueOf(statistics), precision: 9);
    }

    [Fact]
    public void P99_ValueOf_SlowFrameAboveTheRest_ExceedsP95()
    {
        // One slow frame in a hundred: the 95th percentile doesn't see it and the 99th does, which is why the column
        // exists (BenchmarkDotNet's built-in percentile columns stop at 95).
        Statistics statistics = new([.. Enumerable.Repeat(4.0, 98), 6.0, 50.0]);

        Assert.Equal(4.0, statistics.Percentiles.P95);
        Assert.Equal(6.44, PercentileColumn.P99.ValueOf(statistics), precision: 9);
    }
}
