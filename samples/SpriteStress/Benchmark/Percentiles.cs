using System;

namespace SpriteStress.Benchmark;

/// <summary>
/// Percentiles by the nearest-rank rule (README, "Benchmark"): of <c>n</c> values sorted in ascending order, the
/// <c>p</c>-th percentile is the value at the 1-based rank <c>ceil(p * n / 100)</c>. So the median (<c>p</c> = 50) of an
/// even count is the lower of the two middle values, and every percentile is one of the values.
/// </summary>
internal static class Percentiles
{
    /// <summary>Returns the nearest-rank percentile of sorted values. Allocates nothing.</summary>
    /// <param name="sorted">The values, sorted in ascending order (not checked); at least one.</param>
    /// <param name="percent">The percentile, from 1 to 100.</param>
    /// <returns>The value at rank <c>ceil(percent * n / 100)</c>, computed in integers.</returns>
    /// <exception cref="ArgumentException"><paramref name="sorted"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="percent"/> is outside 1 to 100.</exception>
    public static double NearestRank(ReadOnlySpan<double> sorted, int percent)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(percent, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        if (sorted.IsEmpty)
        {
            throw new ArgumentException("A percentile needs at least one value.", nameof(sorted));
        }

        long rank = ((long)percent * sorted.Length + 99) / 100;
        return sorted[(int)rank - 1];
    }
}
