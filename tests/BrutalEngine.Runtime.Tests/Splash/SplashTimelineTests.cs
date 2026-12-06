using System;
using BrutalEngine.Runtime.Splash;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>Tests of <see cref="SplashTimeline"/>: the credit rules, headless frame counts, skipping and validation
/// (docs/design/runtime.md section 5). M0's timeline tests, rewritten for the per-logo, present-credited timeline.</summary>
public sealed class SplashTimelineTests
{
    // A fake monotonic clock in milliseconds, starting well away from zero.
    private const long TicksPerSecond = 1000;
    private const long Start = 50_000;

    private static TimeSpan TwoSeconds => TimeSpan.FromSeconds(2);

    // Each row: present timestamps (offsets from Start), whether the frame before each present presented this logo,
    // and the credit expected after the last present.
    [Theory]
    [InlineData(new long[] { 0 }, new[] { false }, 0)] // the first present credits 0
    [InlineData(new long[] { 0 }, new[] { true }, 0)] // ... whatever the flag says
    [InlineData(new long[] { 700, 716 }, new[] { true, true }, 16)] // after a flagged first present, consecutive presents credit their difference
    [InlineData(new long[] { 0, 16, 33 }, new[] { false, true, true }, 33)] // consecutive presents credit their difference
    [InlineData(new long[] { 0, 16, 33, 33 }, new[] { false, true, true, true }, 33)] // the same timestamp again credits 0
    [InlineData(new long[] { 0, 16, 400, 416 }, new[] { false, true, false, true }, 32)] // a gap (Skipped, lost) credits 0
    [InlineData(new long[] { 0, 16, 3_016, 3_033 }, new[] { false, true, false, true }, 33)] // a 3 s minimised wait credits nothing
    [InlineData(new long[] { 0, 500, 516, 900, 1_000, 1_017 }, new[] { false, false, true, false, false, true }, 33)] // two gaps
    public void Credit_Rules(long[] offsets, bool[] previousPresented, long expectedCredit)
    {
        var timeline = SplashTimeline.Windowed(TwoSeconds, TicksPerSecond, isBrutalLogo: true);

        for (int i = 0; i < offsets.Length; i++)
        {
            timeline.Presented(Start + offsets[i], previousPresented[i]);
        }

        Assert.Equal(expectedCredit, timeline.Credited);
        Assert.False(timeline.IsComplete);
    }

    [Fact]
    public void Presented_CreditReachesDuration_Completes()
    {
        var timeline = SplashTimeline.Windowed(TwoSeconds, TicksPerSecond, isBrutalLogo: true);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 1_999, previousFramePresentedThisLogo: true);
        Assert.False(timeline.IsComplete);

        timeline.Presented(Start + 2_000, previousFramePresentedThisLogo: true); // exactly the duration completes

        Assert.True(timeline.IsComplete);
        Assert.Equal(2_000, timeline.Credited);
    }

    [Fact]
    public void Presented_GapLongerThanDuration_NeverCompletes()
    {
        // Ten seconds between the first and last present, but only 32 ms of it between consecutive presents.
        var timeline = SplashTimeline.Windowed(TwoSeconds, TicksPerSecond, isBrutalLogo: true);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 16, previousFramePresentedThisLogo: true);
        timeline.Presented(Start + 10_000, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 10_016, previousFramePresentedThisLogo: true);

        Assert.False(timeline.IsComplete);
        Assert.Equal(32, timeline.Credited);
    }

    [Fact]
    public void Presented_ManyFastFrames_DoNotCompleteWindowedLogo()
    {
        // Frame counts don't end a windowed logo: 10,000 presents in under 2 s are all logo frames.
        var timeline = SplashTimeline.Windowed(TwoSeconds, TicksPerSecond, isBrutalLogo: true);
        for (int i = 0; i < 10_000; i++)
        {
            timeline.Presented(Start + (i * 1_999L / 9_999), previousFramePresentedThisLogo: i > 0);
        }

        Assert.False(timeline.IsComplete);
        Assert.Equal(1_999, timeline.Credited);
    }

    [Fact]
    public void Presented_TimestampsAcrossTheWholeLongRange_CreditTheExactDifference()
    {
        // The difference is 2^64 - 1 ticks: a signed subtraction would overflow to -1 and credit nothing.
        var timeline = SplashTimeline.Windowed(TimeSpan.FromDays(3), TicksPerSecond, isBrutalLogo: true);
        timeline.Presented(long.MinValue, previousFramePresentedThisLogo: false);
        timeline.Presented(long.MaxValue, previousFramePresentedThisLogo: true);

        Assert.True(timeline.IsComplete);
        Assert.Equal(3L * 24 * 3600 * TicksPerSecond, timeline.Credited); // capped at the duration
    }

    [Fact]
    public void Presented_LargeCreditThenHugeDifference_CompletesWithoutOverflow()
    {
        // Credit just under a duration near long.MaxValue, then a difference near 2^64: adding first would wrap.
        long max = long.MaxValue / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond;
        var timeline = SplashTimeline.Windowed(TimeSpan.FromTicks(max), TimeSpan.TicksPerSecond, isBrutalLogo: true);
        timeline.Presented(long.MinValue, previousFramePresentedThisLogo: false);
        timeline.Presented(long.MinValue + max - 1, previousFramePresentedThisLogo: true);
        Assert.False(timeline.IsComplete);

        timeline.Presented(long.MaxValue, previousFramePresentedThisLogo: true);

        Assert.True(timeline.IsComplete);
        Assert.Equal(max, timeline.Credited);
    }

    [Theory]
    [InlineData(2_000, 120)] // the default: HeadlessFrames
    [InlineData(2_010, 121)] // 120.6 frames, rounded up
    [InlineData(5_000, 300)]
    public void Headless_FrameCounts(int durationMilliseconds, int expectedFrames)
    {
        var timeline = SplashTimeline.Headless(TimeSpan.FromMilliseconds(durationMilliseconds), isBrutalLogo: true);

        // Time and gaps are irrelevant headless: an hour per frame, never chained, still counts one frame each.
        for (int frame = 0; frame < expectedFrames - 1; frame++)
        {
            timeline.Presented(Start + (frame * 3_600_000L), previousFramePresentedThisLogo: false);
        }

        Assert.False(timeline.IsComplete);
        Assert.Equal(expectedFrames - 1, timeline.Credited);
        timeline.Presented(long.MaxValue, previousFramePresentedThisLogo: false);
        Assert.True(timeline.IsComplete);
        Assert.Equal(expectedFrames, timeline.Credited);
    }

    [Theory]
    [InlineData(1, 1)] // one 100 ns tick is 0.000006 frames, rounded up to 1
    [InlineData(5_000_000, 30)] // 0.5 s
    public void Headless_GameLogo_FrameCounts(long durationTicks, int expectedFrames)
    {
        var timeline = SplashTimeline.Headless(TimeSpan.FromTicks(durationTicks), isBrutalLogo: false);

        for (int frame = 0; frame < expectedFrames - 1; frame++)
        {
            timeline.Presented(Start, previousFramePresentedThisLogo: true);
        }

        Assert.False(timeline.IsComplete);
        timeline.Presented(Start, previousFramePresentedThisLogo: true);
        Assert.True(timeline.IsComplete);
    }

    [Fact]
    public void Headless_FrameCount_IsMinimumAtSixtyFramesPerSecond()
    {
        Assert.Equal(120, SplashTimeline.HeadlessFrames);
        Assert.Equal(SplashTimeline.HeadlessFrames, (int)Math.Ceiling(SplashTimeline.MinimumSeconds * SplashTimeline.HeadlessFramesPerSecond));
    }

    [Fact]
    public void Windowed_DurationNotWholeTicks_RoundsUp()
    {
        // 2 s + 100 ns at 1000 Hz is 2000.0001 ticks: rounded up to 2001, so 2000 ticks of credit aren't enough.
        var timeline = SplashTimeline.Windowed(TwoSeconds + TimeSpan.FromTicks(1), TicksPerSecond, isBrutalLogo: true);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 2_000, previousFramePresentedThisLogo: true);
        Assert.False(timeline.IsComplete);

        timeline.Presented(Start + 2_001, previousFramePresentedThisLogo: true);
        Assert.True(timeline.IsComplete);
    }

    [Fact]
    public void Windowed_TinyGameLogo_NeedsOneTickBetweenTwoPresents()
    {
        // One 100 ns tick at 1000 Hz rounds up to 1 tick, never down to 0: a single present doesn't complete it.
        var timeline = SplashTimeline.Windowed(TimeSpan.FromTicks(1), TicksPerSecond, isBrutalLogo: false);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        Assert.False(timeline.IsComplete);

        timeline.Presented(Start + 1, previousFramePresentedThisLogo: true);
        Assert.True(timeline.IsComplete);
    }

    [Fact]
    public void Skip_BeforeFloor_Ignored()
    {
        var timeline = SplashTimeline.Windowed(TimeSpan.FromSeconds(5), TicksPerSecond, isBrutalLogo: true);
        timeline.Skip(); // before the first present
        Assert.False(timeline.IsComplete);

        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 1_999, previousFramePresentedThisLogo: true);
        timeline.Skip();

        Assert.False(timeline.IsComplete);
        Assert.Equal(1_999, timeline.Credited);
    }

    [Fact]
    public void Skip_BeforeFloorOfCredit_IgnoredAfterMoreWallTime()
    {
        // Three seconds of wall time since the first present, but a gap leaves only 1.5 s of credit: the floor counts
        // credit, not wall time.
        var timeline = SplashTimeline.Windowed(TimeSpan.FromSeconds(5), TicksPerSecond, isBrutalLogo: true);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 1_000, previousFramePresentedThisLogo: true);
        timeline.Presented(Start + 2_500, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 3_000, previousFramePresentedThisLogo: true);
        timeline.Skip();

        Assert.False(timeline.IsComplete);
        Assert.Equal(1_500, timeline.Credited);
    }

    [Fact]
    public void Skip_AfterFloor_Completes()
    {
        var timeline = SplashTimeline.Windowed(TimeSpan.FromSeconds(5), TicksPerSecond, isBrutalLogo: true);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 2_000, previousFramePresentedThisLogo: true); // exactly the floor
        Assert.False(timeline.IsComplete);

        timeline.Skip();

        Assert.True(timeline.IsComplete);
        Assert.Equal(2_000, timeline.Credited); // skipping doesn't add credit
    }

    [Fact]
    public void Skip_Headless_FloorIsHeadlessFrames()
    {
        var timeline = SplashTimeline.Headless(TimeSpan.FromSeconds(5), isBrutalLogo: true);
        for (int frame = 0; frame < SplashTimeline.HeadlessFrames - 1; frame++)
        {
            timeline.Presented(Start, previousFramePresentedThisLogo: true);
        }

        timeline.Skip();
        Assert.False(timeline.IsComplete);

        timeline.Presented(Start, previousFramePresentedThisLogo: true);
        timeline.Skip();
        Assert.True(timeline.IsComplete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GameLogo_SkipAnyTime(bool headless)
    {
        SplashTimeline beforeFirst = Create(headless, TwoSeconds, isBrutalLogo: false);
        beforeFirst.Skip();
        Assert.True(beforeFirst.IsComplete);

        SplashTimeline afterOne = Create(headless, TwoSeconds, isBrutalLogo: false);
        afterOne.Presented(Start, previousFramePresentedThisLogo: false);
        afterOne.Skip();
        Assert.True(afterOne.IsComplete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Complete_Stays(bool headless)
    {
        SplashTimeline timeline = Create(headless, TwoSeconds, isBrutalLogo: true);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        for (int frame = 1; frame <= SplashTimeline.HeadlessFrames; frame++)
        {
            timeline.Presented(Start + (frame * 17L), previousFramePresentedThisLogo: true);
        }

        Assert.True(timeline.IsComplete);
        long credited = timeline.Credited;

        // More presents, gaps, an equal timestamp and skips change nothing.
        timeline.Presented(Start + 10_000, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 10_000, previousFramePresentedThisLogo: true);
        timeline.Presented(Start + 90_000, previousFramePresentedThisLogo: true);
        timeline.Skip();

        Assert.True(timeline.IsComplete);
        Assert.Equal(credited, timeline.Credited);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Complete_BySkipBelowDuration_Stays(bool headless, bool isBrutalLogo)
    {
        // Completed by Skip() while the credit is below the duration: a game logo after one present, a 5 s BRUTAL logo
        // just after its floor. Later presents, chained or after a gap, must neither reopen it nor add credit.
        SplashTimeline timeline = Create(headless, TimeSpan.FromSeconds(isBrutalLogo ? 5 : 2), isBrutalLogo);
        int presents = isBrutalLogo ? (headless ? SplashTimeline.HeadlessFrames : 2) : 1;
        for (int frame = 0; frame < presents; frame++)
        {
            timeline.Presented(Start + (frame * 2_000L), previousFramePresentedThisLogo: frame > 0);
        }

        timeline.Skip();
        Assert.True(timeline.IsComplete);
        long credited = timeline.Credited;
        Assert.Equal(isBrutalLogo ? (headless ? SplashTimeline.HeadlessFrames : 2_000) : (headless ? 1 : 0), credited);

        timeline.Presented(Start + 300_000, previousFramePresentedThisLogo: true);
        timeline.Presented(Start + 300_017, previousFramePresentedThisLogo: true);
        timeline.Presented(Start + 400_000, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 400_017, previousFramePresentedThisLogo: true);

        Assert.True(timeline.IsComplete);
        Assert.Equal(credited, timeline.Credited);
    }

    [Fact]
    public void Complete_StillChecksTimestampOrder()
    {
        var timeline = SplashTimeline.Windowed(TwoSeconds, TicksPerSecond, isBrutalLogo: false);
        timeline.Skip();
        timeline.Presented(Start, previousFramePresentedThisLogo: false);

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => timeline.Presented(Start - 1, previousFramePresentedThisLogo: true));

        Assert.Equal("presentTimestamp", exception.ParamName);
        Assert.True(timeline.IsComplete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Presented_TimestampGoesBackwards_ThrowsAndChangesNothing(bool headless)
    {
        SplashTimeline timeline = Create(headless, TimeSpan.FromSeconds(5), isBrutalLogo: true);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 100, previousFramePresentedThisLogo: true);
        long credited = timeline.Credited;

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => timeline.Presented(Start + 99, previousFramePresentedThisLogo: true));

        Assert.Equal("presentTimestamp", exception.ParamName);
        Assert.Equal(credited, timeline.Credited);

        // The last good timestamp is kept: the same backwards call fails again, and the next present credits from it.
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => timeline.Presented(Start + 99, previousFramePresentedThisLogo: true));
        timeline.Presented(Start + 150, previousFramePresentedThisLogo: true);
        Assert.Equal(headless ? credited + 1 : 150, timeline.Credited);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public void Windowed_NonPositiveFrequency_Throws(long ticksPerSecond)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => SplashTimeline.Windowed(TwoSeconds, ticksPerSecond, isBrutalLogo: true));

        Assert.Equal("ticksPerSecond", exception.ParamName);
    }

    [Fact]
    public void Windowed_BadFrequencyAndDuration_FrequencyReportedFirst()
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => SplashTimeline.Windowed(TimeSpan.Zero, 0, isBrutalLogo: false));

        Assert.Equal("ticksPerSecond", exception.ParamName);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Create_BrutalLogoUnderTwoSeconds_Throws(bool headless, bool justUnder)
    {
        TimeSpan duration = justUnder ? TwoSeconds - TimeSpan.FromTicks(1) : TimeSpan.MinValue;

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => Create(headless, duration, isBrutalLogo: true));

        Assert.Equal("duration", exception.ParamName);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, -1)]
    [InlineData(true, 0)]
    [InlineData(true, -1)]
    public void Create_GameLogoNotPositive_Throws(bool headless, long durationTicks)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => Create(headless, TimeSpan.FromTicks(durationTicks), isBrutalLogo: false));

        Assert.Equal("duration", exception.ParamName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_SmallestValidDurations_Accepted(bool headless)
    {
        Assert.False(Create(headless, TwoSeconds, isBrutalLogo: true).IsComplete);
        Assert.False(Create(headless, TimeSpan.FromTicks(1), isBrutalLogo: false).IsComplete);
    }

    [Fact]
    public void Windowed_GameLogoUnderTwoSeconds_HasNoFloor()
    {
        // A game logo's duration may be below 2 s, and it completes on its own credit.
        var timeline = SplashTimeline.Windowed(TimeSpan.FromMilliseconds(500), TicksPerSecond, isBrutalLogo: false);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);
        timeline.Presented(Start + 500, previousFramePresentedThisLogo: true);

        Assert.True(timeline.IsComplete);
    }

    [Fact]
    public void Windowed_DurationTooLongForClock_Throws()
    {
        // TimeSpan.MaxValue at 1 GHz is about 9.2e20 ticks, beyond long.MaxValue.
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => SplashTimeline.Windowed(TimeSpan.MaxValue, 1_000_000_000, isBrutalLogo: true));

        Assert.Equal("duration", exception.ParamName);
    }

    [Fact]
    public void Windowed_LongestDurationAtTimeSpanResolution_Accepted()
    {
        // At TimeSpan's own frequency the longest duration is exactly long.MaxValue ticks: it fits.
        var timeline = SplashTimeline.Windowed(TimeSpan.MaxValue, TimeSpan.TicksPerSecond, isBrutalLogo: true);
        timeline.Presented(0, previousFramePresentedThisLogo: false);
        timeline.Presented(long.MaxValue - 1, previousFramePresentedThisLogo: true);
        Assert.False(timeline.IsComplete);

        timeline.Presented(long.MaxValue, previousFramePresentedThisLogo: true);
        Assert.True(timeline.IsComplete);
    }

    [Fact]
    public void Headless_LongestDuration_Accepted()
    {
        var timeline = SplashTimeline.Headless(TimeSpan.MaxValue, isBrutalLogo: true);
        timeline.Presented(Start, previousFramePresentedThisLogo: false);

        Assert.False(timeline.IsComplete);
        Assert.Equal(1, timeline.Credited);
    }

    [Fact]
    public void Presented_Skip_DoNotAllocate()
    {
        Exercise(SplashTimeline.Windowed(TwoSeconds, TicksPerSecond, isBrutalLogo: true), SplashTimeline.Headless(TwoSeconds, isBrutalLogo: false));
        var windowed = SplashTimeline.Windowed(TwoSeconds, TicksPerSecond, isBrutalLogo: true);
        var headless = SplashTimeline.Headless(TwoSeconds, isBrutalLogo: false);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Exercise(windowed, headless);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.True(windowed.IsComplete);
        Assert.True(headless.IsComplete);

        // First presents, chained and gap presents, a refused and an accepted skip, completion, then calls on a
        // complete timeline.
        static void Exercise(SplashTimeline windowed, SplashTimeline headless)
        {
            for (int i = 0; i < 300; i++)
            {
                windowed.Presented(Start + (i * 17L), previousFramePresentedThisLogo: i % 50 != 0);
                windowed.Skip();
                headless.Presented(Start + i, previousFramePresentedThisLogo: false);
            }

            headless.Skip();
        }
    }

    private static SplashTimeline Create(bool headless, TimeSpan duration, bool isBrutalLogo) =>
        headless ? SplashTimeline.Headless(duration, isBrutalLogo) : SplashTimeline.Windowed(duration, TicksPerSecond, isBrutalLogo);
}
