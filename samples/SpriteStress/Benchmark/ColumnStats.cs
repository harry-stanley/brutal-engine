using System;

namespace SpriteStress.Benchmark;

/// <summary>The median and 99th percentile of one report column, in milliseconds (<see cref="Percentiles"/>).</summary>
/// <param name="Median">The 50th percentile.</param>
/// <param name="P99">The 99th percentile.</param>
internal readonly record struct ColumnStats(double Median, double P99)
{
    /// <summary>Computes a column's statistics over the samples that have a value for it. Allocates (after the run).</summary>
    /// <param name="samples">The samples.</param>
    /// <param name="column">Reads the column's value from a sample: NaN when the sample has none.</param>
    /// <returns>The statistics, or <see langword="null"/> when no sample has a value: the column is unavailable.</returns>
    public static ColumnStats? Of(FrameSampleRing samples, Func<FrameSample, double> column)
    {
        double[] values = new double[samples.Count];
        int count = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            double value = column(samples[i]);
            if (!double.IsNaN(value))
            {
                values[count++] = value;
            }
        }

        if (count == 0)
        {
            return null;
        }

        Span<double> sorted = values.AsSpan(0, count);
        sorted.Sort();
        return new ColumnStats(Percentiles.NearestRank(sorted, 50), Percentiles.NearestRank(sorted, 99));
    }
}
