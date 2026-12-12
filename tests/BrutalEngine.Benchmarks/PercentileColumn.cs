using System.Globalization;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Mathematics;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace BrutalEngine.Benchmarks;

/// <summary>
/// A summary column with one percentile of the measured iterations, which BenchmarkDotNet's built-in columns don't offer
/// above the 95th. ADR-0006's command-buffer budget holds at p99 (docs/design/world.md, section 6).
/// </summary>
/// <remarks>
/// Each measurement is one iteration's time per operation, so a percentile is over single frames only for a suite that
/// runs one invocation per iteration (the command-buffer suite).
/// </remarks>
internal sealed class PercentileColumn : IColumn
{
    private readonly int _percentile;

    private PercentileColumn(int percentile)
    {
        _percentile = percentile;
        ColumnName = "P" + percentile.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The 99th percentile.</summary>
    public static PercentileColumn P99 { get; } = new(99);

    /// <inheritdoc/>
    public string Id => nameof(PercentileColumn) + "." + ColumnName;

    /// <inheritdoc/>
    public string ColumnName { get; }

    /// <inheritdoc/>
    public bool AlwaysShow => true;

    /// <inheritdoc/>
    public ColumnCategory Category => ColumnCategory.Statistics;

    /// <inheritdoc/>
    public int PriorityInCategory => 0;

    /// <inheritdoc/>
    public bool IsNumeric => true;

    /// <inheritdoc/>
    public UnitType UnitType => UnitType.Time;

    /// <inheritdoc/>
    public string Legend => "Percentile " + _percentile.ToString(CultureInfo.InvariantCulture) + " of the measured iterations";

    /// <summary>The percentile of <paramref name="statistics"/>, in nanoseconds.</summary>
    /// <param name="statistics">An iteration sample.</param>
    /// <returns>The value; BenchmarkDotNet's estimator interpolates between the two nearest iterations.</returns>
    public double ValueOf(Statistics statistics) => statistics.Percentiles.Percentile(_percentile);

    /// <inheritdoc/>
    public string GetValue(Summary summary, BenchmarkCase benchmarkCase) => GetValue(summary, benchmarkCase, SummaryStyle.Default);

    /// <inheritdoc/>
    public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style)
    {
        Statistics? statistics = summary[benchmarkCase]?.ResultStatistics;
        if (statistics is null)
        {
            return "NA";
        }

        double nanoseconds = ValueOf(statistics);
        double inUnit = style.TimeUnit is null ? nanoseconds : nanoseconds / style.TimeUnit.BaseUnits;
        string unit = style.TimeUnit is null ? " ns" : (style.PrintUnitsInContent ? " " + style.TimeUnit.Abbreviation : string.Empty);
        return inUnit.ToString("N3", style.CultureInfo) + unit;
    }

    /// <inheritdoc/>
    public bool IsAvailable(Summary summary) => true;

    /// <inheritdoc/>
    public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase) => false;

    /// <inheritdoc/>
    public override string ToString() => ColumnName;
}
