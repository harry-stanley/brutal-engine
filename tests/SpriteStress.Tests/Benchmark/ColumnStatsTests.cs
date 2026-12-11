using SpriteStress.Benchmark;
using Xunit;

namespace SpriteStress.Tests.Benchmark;

/// <summary>A report column's statistics: which samples count, and which percentiles it asks for.</summary>
public sealed class ColumnStatsTests
{
    [Fact]
    public void Of_TwoHundredValues_MedianIsRank100AndP99IsRank198()
    {
        // 200 distinct values recorded out of order (7 is coprime with 200, so rank r holds r * 1.5 exactly once), plus
        // samples without a value, which don't count.
        FrameSampleRing samples = new(230);
        for (int i = 0; i < 200; i++)
        {
            int rank = ((i * 7) % 200) + 1;
            samples.Record(new FrameSample(i, rank * 1.5, double.NaN, double.NaN));
            if (i % 7 == 0)
            {
                samples.Record(new FrameSample(i, double.NaN, double.NaN, double.NaN));
            }
        }

        ColumnStats? stats = ColumnStats.Of(samples, static sample => sample.SimulationMilliseconds);

        // Nearest rank over 200 values: the median is rank ceil(100) = 100, p99 is rank ceil(198) = 198, not the maximum.
        Assert.Equal(new ColumnStats(100 * 1.5, 198 * 1.5), stats);
    }

    [Fact]
    public void Of_NoValue_IsUnavailable()
    {
        FrameSampleRing samples = new(3);
        samples.Record(new FrameSample(0, 1.0, double.NaN, double.NaN));
        samples.Record(new FrameSample(1, 2.0, double.NaN, double.NaN));

        Assert.Null(ColumnStats.Of(samples, static sample => sample.GpuMilliseconds));
        Assert.Equal(new ColumnStats(1.0, 2.0), ColumnStats.Of(samples, static sample => sample.SimulationMilliseconds));
    }
}
