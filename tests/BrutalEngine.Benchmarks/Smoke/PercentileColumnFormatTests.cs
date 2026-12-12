using System.Globalization;
using System.Linq;
using BenchmarkDotNet.Mathematics;
using BenchmarkDotNet.Reports;
using Perfolizer.Horology;
using Xunit;

namespace BrutalEngine.Benchmarks.Smoke;

public sealed class PercentileColumnFormatTests
{
    // Every frame 2.5 ms, so the 99th percentile is 2,500,000 ns whatever the estimator.
    private static readonly Statistics _frames = new(Enumerable.Repeat(2_500_000.0, 100));

    [Fact]
    public void Format_NoTimeUnit_PrintsNanosecondsWithSuffix()
    {
        SummaryStyle style = new(CultureInfo.InvariantCulture, printUnitsInHeader: false, sizeUnit: null, timeUnit: null);

        Assert.Equal("2,500,000.000 ns", PercentileColumn.Format(PercentileColumn.P99.ValueOf(_frames), style));
    }

    [Fact]
    public void Format_MillisecondUnitInContent_DividesAndPrintsUnit()
    {
        SummaryStyle style = new(CultureInfo.InvariantCulture, printUnitsInHeader: false, sizeUnit: null, timeUnit: TimeUnit.Millisecond);

        Assert.Equal("2.500 ms", PercentileColumn.Format(PercentileColumn.P99.ValueOf(_frames), style));
    }

    [Fact]
    public void Format_MillisecondUnitInHeaderOnly_DividesWithoutSuffix()
    {
        SummaryStyle style = new(CultureInfo.InvariantCulture, printUnitsInHeader: true, sizeUnit: null, timeUnit: TimeUnit.Millisecond, printUnitsInContent: false);

        Assert.Equal("2.500", PercentileColumn.Format(PercentileColumn.P99.ValueOf(_frames), style));
    }

    [Fact]
    public void Format_NoStatistics_PrintsNa()
    {
        SummaryStyle style = new(CultureInfo.InvariantCulture, printUnitsInHeader: false, sizeUnit: null, timeUnit: TimeUnit.Millisecond);

        Assert.Equal("NA", PercentileColumn.Format(null, style));
    }
}
