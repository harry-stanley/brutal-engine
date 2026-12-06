using System;
using BrutalEngine.Runtime.Splash;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>
/// The simulation of docs/design/runtime.md section 5 ("Timing and skipping") run against the real
/// <see cref="SplashTimeline"/>: every scenario keeps the BRUTAL logo on screen for at least 2.0 s between its first
/// present and the next content's first present, not counting minimised time, and matches the note's figures.
/// </summary>
/// <remarks>
/// <para>
/// The model, in integer nanoseconds: frames start on vsyncs one period apart. A frame's work takes 4 ms (more for a
/// slow first frame or a stalled frame), then its present is queued and the clock read: that is <c>t_k</c>. The next
/// frame starts at the first vsync (the frame's start plus a whole number of periods) at or after the present. Frame 30
/// can fail to present: a <c>Skipped</c> acquire or a lost device takes its period and then the gap before the next
/// frame starts; a <c>Minimised</c> acquire does the same with the gap spent in a minimised wait, which is subtracted
/// from the on-screen time. The timeline decides at the start of every frame.
/// </para>
/// <para>
/// The expected figures come from a separate reference implementation of this model (exact integer arithmetic, in
/// Python), not from this code. At 60 Hz the period isn't a whole number of nanoseconds, so a host's integer clock sees
/// it rounded down (16,666,666 ns) or up (16,666,667 ns); both are tested. Rounded down, 120 periods fall 80 ns short of
/// 2.0 s, so the logo needs one more frame: that gives the note's figures (2.033 s, 2.021 s, 2.367 s, 2.867 s,
/// 2.067 s). Rounded up, 120 periods reach 2.0 s and every figure but the slow first frame's is one frame lower. Either
/// way each is at least 2.0 s.
/// </para>
/// </remarks>
public sealed class SplashTimelineSimulationTests
{
    private const long NanosecondsPerSecond = 1_000_000_000;
    private const long Millisecond = 1_000_000;
    private const long Work = 4 * Millisecond;
    private const int GapFrame = 30;
    private const long RoundedDown = 16_666_666;
    private const long RoundedUp = 16_666_667;

    public enum Scenario
    {
        NoSetUp,
        SetUp200Milliseconds,
        SetUp600Milliseconds,
        FirstFrame500Milliseconds,
        Skipped300MillisecondGap,
        Lost800MillisecondRecovery,
        Minimised3Seconds,
        Stall1500MillisecondsWithClampedFrameClock,
    }

    [Theory]
    [InlineData(Scenario.NoSetUp, RoundedDown, 2_033_333_252L, 2_033)] // 122 periods
    [InlineData(Scenario.SetUp200Milliseconds, RoundedDown, 2_033_333_252L, 2_033)]
    [InlineData(Scenario.SetUp600Milliseconds, RoundedDown, 2_033_333_252L, 2_033)]
    [InlineData(Scenario.FirstFrame500Milliseconds, RoundedDown, 2_020_666_566L, 2_021)] // 151 periods + 4 ms - 0.5 s
    [InlineData(Scenario.Skipped300MillisecondGap, RoundedDown, 2_366_666_584L, 2_367)] // 124 periods + 0.3 s
    [InlineData(Scenario.Lost800MillisecondRecovery, RoundedDown, 2_866_666_584L, 2_867)] // 124 periods + 0.8 s
    [InlineData(Scenario.Minimised3Seconds, RoundedDown, 2_066_666_584L, 2_067)] // 124 periods visible
    [InlineData(Scenario.Stall1500MillisecondsWithClampedFrameClock, RoundedDown, 2_033_333_252L, 2_033)]
    [InlineData(Scenario.NoSetUp, RoundedUp, 2_016_666_707L, 2_017)] // 121 periods
    [InlineData(Scenario.SetUp200Milliseconds, RoundedUp, 2_016_666_707L, 2_017)]
    [InlineData(Scenario.SetUp600Milliseconds, RoundedUp, 2_016_666_707L, 2_017)]
    [InlineData(Scenario.FirstFrame500Milliseconds, RoundedUp, 2_020_666_717L, 2_021)]
    [InlineData(Scenario.Skipped300MillisecondGap, RoundedUp, 2_350_000_041L, 2_350)]
    [InlineData(Scenario.Lost800MillisecondRecovery, RoundedUp, 2_850_000_041L, 2_850)]
    [InlineData(Scenario.Minimised3Seconds, RoundedUp, 2_050_000_041L, 2_050)]
    [InlineData(Scenario.Stall1500MillisecondsWithClampedFrameClock, RoundedUp, 2_016_666_707L, 2_017)]
    public void Scenario_AtLeastTwoSeconds(Scenario scenario, long period, long expectedNanoseconds, long expectedMilliseconds)
    {
        Result result = Run(scenario, period);

        Assert.True(result.OnScreen >= 2 * NanosecondsPerSecond, $"on screen for {result.OnScreen} ns");
        Assert.Equal(expectedNanoseconds, result.OnScreen);
        Assert.Equal(expectedMilliseconds, (long)Math.Round(result.OnScreen / (double)Millisecond));

        // The stall row's frame clock really clamped that frame (MaxFrameDelta 1 s); the logo's credit didn't.
        Assert.Equal(scenario == Scenario.Stall1500MillisecondsWithClampedFrameClock ? 1 : 0, result.ClampedFrames);
    }

    private static Result Run(Scenario scenario, long period)
    {
        long start = scenario switch
        {
            Scenario.SetUp200Milliseconds => 200 * Millisecond,
            Scenario.SetUp600Milliseconds => 600 * Millisecond,
            _ => 0,
        };
        long gap = scenario switch
        {
            Scenario.Skipped300MillisecondGap => 300 * Millisecond,
            Scenario.Lost800MillisecondRecovery => 800 * Millisecond,
            Scenario.Minimised3Seconds => 3 * NanosecondsPerSecond,
            _ => -1,
        };

        var timeline = SplashTimeline.Windowed(TimeSpan.FromSeconds(SplashTimeline.MinimumSeconds), NanosecondsPerSecond, isBrutalLogo: true);

        // The host rebases its frame clock just before the first loop frame, so set-up never reaches it.
        var frameClock = new FixedStepClock(new FrameLoopOptions { MaxFrameDelta = TimeSpan.FromSeconds(1) }, NanosecondsPerSecond, start);
        long firstPresent = -1;
        long minimised = 0;
        bool previousPresentedLogo = false;
        for (int frame = 0; frame < 10_000; frame++)
        {
            _ = frameClock.Advance(start);
            bool showsLogo = !timeline.IsComplete;
            if (frame == GapFrame && gap >= 0 && showsLogo)
            {
                // No present: the next present of the logo credits 0.
                previousPresentedLogo = false;
                start += period + gap;
                if (scenario == Scenario.Minimised3Seconds)
                {
                    // The host rebases its frame clock after a minimised wait, so the wait isn't a clamped frame.
                    minimised += gap;
                    frameClock.Rebase(start);
                }

                continue;
            }

            long work = (frame, scenario) switch
            {
                (0, Scenario.FirstFrame500Milliseconds) => 500 * Millisecond,
                (GapFrame, Scenario.Stall1500MillisecondsWithClampedFrameClock) => 1_500 * Millisecond,
                _ => Work,
            };
            long present = start + work;
            if (!showsLogo)
            {
                return new Result(present - firstPresent - minimised, frameClock.SpiralCount);
            }

            if (firstPresent < 0)
            {
                firstPresent = present;
            }

            timeline.Presented(present, previousPresentedLogo);
            previousPresentedLogo = true;
            start += Math.Max(1, (work + period - 1) / period) * period;
        }

        throw new InvalidOperationException("The logo never completed.");
    }

    private readonly record struct Result(long OnScreen, long ClampedFrames);
}
