using System;
using System.Globalization;
using BrutalEngine.Runtime.Splash;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>Tests of <see cref="SplashStatistics"/>, ported unchanged from M0's HelloWindow tests (docs/design/runtime.md
/// section 5), plus the culture, frequency and allocation rows.</summary>
public sealed class SplashStatisticsTests
{
    private const long TicksPerSecond = 1000;

    [Fact]
    public void Format_SplashThenScene_CountsBothAndTimesSplashToFirstSceneFrame()
    {
        var statistics = new SplashStatistics();
        statistics.Presented(splash: true, 10_000);
        statistics.Presented(splash: true, 11_000);
        statistics.Presented(splash: false, 12_250);
        statistics.Presented(splash: false, 20_000);

        Assert.Equal("splash: 2 frames over 2.25 s, scene: 2 frames", statistics.Format(TicksPerSecond));
    }

    [Fact]
    public void SplashSeconds_SceneNeverStarted_EndsAtLastSplashFrame()
    {
        var statistics = new SplashStatistics();
        statistics.Presented(splash: true, 10_000);
        statistics.Presented(splash: true, 11_500);

        Assert.Equal(1.5, statistics.SplashSeconds(TicksPerSecond));
        Assert.Equal(0, statistics.SceneFrames);
    }

    [Fact]
    public void SplashSeconds_LaterSplashFrames_DoNotMoveTheStart()
    {
        // Only the first splash frame starts the splash: the third frame's timestamp isn't the start.
        var statistics = new SplashStatistics();
        statistics.Presented(splash: true, 10_000);
        statistics.Presented(splash: true, 10_500);
        statistics.Presented(splash: true, 11_000);
        statistics.Presented(splash: false, 13_000);

        Assert.Equal(3.0, statistics.SplashSeconds(TicksPerSecond));
    }

    [Fact]
    public void Format_NothingPresented_IsAllZero()
    {
        Assert.Equal("splash: 0 frames over 0.00 s, scene: 0 frames", new SplashStatistics().Format(TicksPerSecond));
    }

    [Fact]
    public void Format_SceneOnly_HasNoSplashTime()
    {
        // Scene frames without a splash (a run with the splash turned off) don't make up a splash duration.
        var statistics = new SplashStatistics();
        statistics.Presented(splash: false, 10_000);
        statistics.Presented(splash: false, 12_000);

        Assert.Equal("splash: 0 frames over 0.00 s, scene: 2 frames", statistics.Format(TicksPerSecond));
    }

    [Fact]
    public void Presented_Counts_EachKindSeparately()
    {
        var statistics = new SplashStatistics();
        for (int i = 0; i < 120; i++)
        {
            statistics.Presented(splash: true, i);
        }

        statistics.Presented(splash: false, 200);

        Assert.Equal(120, statistics.SplashFrames);
        Assert.Equal(1, statistics.SceneFrames);
    }

    [Fact]
    public void Format_UsesInvariantCulture()
    {
        // A culture with a comma decimal separator mustn't change the log line. CurrentCulture is per thread (async-local), so other tests don't see it.
        CultureInfo original = CultureInfo.CurrentCulture;
        var comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        comma.NumberFormat.NumberDecimalSeparator = ",";
        var statistics = new SplashStatistics();
        statistics.Presented(splash: true, 0);
        statistics.Presented(splash: false, 2_034);
        try
        {
            CultureInfo.CurrentCulture = comma;
            Assert.Equal("splash: 1 frames over 2.03 s, scene: 1 frames", statistics.Format(TicksPerSecond));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public void SplashSeconds_NonPositiveFrequency_Throws(long ticksPerSecond)
    {
        var statistics = new SplashStatistics();

        Assert.Equal("ticksPerSecond", Assert.Throws<ArgumentOutOfRangeException>(() => statistics.SplashSeconds(ticksPerSecond)).ParamName);
        Assert.Equal("ticksPerSecond", Assert.Throws<ArgumentOutOfRangeException>(() => statistics.Format(ticksPerSecond)).ParamName);
    }

    [Fact]
    public void Presented_DoesNotAllocate()
    {
        Exercise(new SplashStatistics());
        var statistics = new SplashStatistics();

        long before = GC.GetAllocatedBytesForCurrentThread();
        Exercise(statistics);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(500, statistics.SplashFrames);
        Assert.Equal(500, statistics.SceneFrames);

        static void Exercise(SplashStatistics statistics)
        {
            for (int i = 0; i < 1_000; i++)
            {
                statistics.Presented(splash: i < 500, i);
            }
        }
    }
}
