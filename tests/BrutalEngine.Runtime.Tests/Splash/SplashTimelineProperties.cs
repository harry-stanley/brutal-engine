using System;
using BrutalEngine.Runtime.Splash;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>
/// Property tests of <see cref="SplashTimeline"/> against an exact 128-bit model of docs/design/runtime.md section 5's
/// credit rules, over random frequencies, durations and present sequences with gaps and skips.
/// </summary>
public sealed class SplashTimelineProperties
{
    private const int Iterations = 2_000;

    private enum Step
    {
        ChainedPresent,
        PresentAfterGap,
        Skip,
    }

    [Fact]
    public void NeverCompletesBeforeDuration()
    {
        int completedByCredit = 0;
        int completedBySkip = 0;
        int refusedSkips = 0;
        FixedSeed.Run(Scenario.Generator, scenario =>
        {
            var timeline = SplashTimeline.Windowed(TimeSpan.FromMilliseconds(scenario.DurationMilliseconds), scenario.Frequency, scenario.IsBrutalLogo);
            Int128 duration = Ceiling((Int128)scenario.DurationMilliseconds * scenario.Frequency, 1000);
            Int128 floor = scenario.IsBrutalLogo ? 2 * (Int128)scenario.Frequency : 0;
            Int128 credit = 0;
            bool complete = false;
            bool presented = false;
            long timestamp = scenario.Start;
            long firstPresent = 0;
            foreach ((Step step, long delta) in scenario.Steps)
            {
                if (step == Step.Skip)
                {
                    bool before = complete;
                    complete |= credit >= floor;
                    completedBySkip += complete && !before ? 1 : 0;
                    refusedSkips += complete ? 0 : 1;
                    timeline.Skip();
                }
                else
                {
                    timestamp += delta;
                    bool chained = step == Step.ChainedPresent;
                    if (presented && chained && !complete)
                    {
                        credit += delta;
                    }

                    firstPresent = presented ? firstPresent : timestamp;
                    presented = true;
                    bool before = complete;
                    complete |= credit >= duration;
                    completedByCredit += complete && !before ? 1 : 0;
                    timeline.Presented(timestamp, chained);
                }

                Assert.Equal(complete, timeline.IsComplete);
                Assert.Equal(Int128.Min(credit, duration), (Int128)timeline.Credited);
                if (timeline.IsComplete && scenario.IsBrutalLogo)
                {
                    // The licence claim: a BRUTAL logo has at least 2.0 s between its own presents before it ends.
                    Assert.True(credit >= floor);
                    Assert.True((Int128)timestamp - firstPresent >= floor);
                }
            }
        });

        // Every outcome is reached, so the assertions above aren't vacuous.
        Assert.True(completedByCredit > Iterations / 10, $"{completedByCredit} completed by credit");
        Assert.True(completedBySkip > Iterations / 20, $"{completedBySkip} completed by a skip");
        Assert.True(refusedSkips > Iterations / 20, $"{refusedSkips} skips refused");
    }

    private static Int128 Ceiling(Int128 value, Int128 divisor) => (value + divisor - 1) / divisor;

    private sealed record Scenario(long Frequency, bool IsBrutalLogo, int DurationMilliseconds, long Start, (Step Step, long Delta)[] Steps)
    {
        public static readonly Gen<Scenario> Generator =
            from frequency in Gen.OneOf(Gen.Const(1_000L), Gen.Const(10_000_000L), Gen.Const(1_000_000_000L), Gen.Const(3L))
            from isBrutal in Gen.Bool
            from durationMs in isBrutal ? Gen.Int[2_000, 3_000] : Gen.Int[1, 3_000]
            from start in Gen.Long[-1_000_000_000_000_000, 1_000_000_000_000_000]
            from steps in StepGenerator(frequency).Array[1, 300]
            select new Scenario(frequency, isBrutal, durationMs, start, steps);

        public override string ToString() =>
            $"Scenario {{ Frequency = {Frequency}, IsBrutalLogo = {IsBrutalLogo}, Duration = {DurationMilliseconds} ms, Start = {Start}, Steps = [{string.Join(", ", Array.ConvertAll(Steps, s => $"{s.Step}+{s.Delta}"))}] }}";

        private static Gen<(Step Step, long Delta)> StepGenerator(long frequency) =>
            from kind in Gen.Int[0, 19]
            from micros in Gen.OneOf(Gen.Long[0, 40_000], Gen.Long[0, 3_000_000], Gen.Const(0L))
            select (kind switch
            {
                < 15 => Step.ChainedPresent,
                < 18 => Step.PresentAfterGap,
                _ => Step.Skip,
            }, (long)((Int128)frequency * micros / 1_000_000));
    }

    /// <summary>
    /// Runs a property over a fixed sequence of CsCheck samples (one PCG stream per iteration from a constant seed), so
    /// every run checks exactly the same cases and a failure names the case and how to replay it.
    /// </summary>
    private static class FixedSeed
    {
        private const ulong Seed = 0x0374_5EED_5B1A_0001;

        public static void Run<T>(Gen<T> gen, Action<T> check)
        {
            for (uint stream = 0; stream < Iterations; stream++)
            {
                T sample = gen.Generate(new PCG(stream, Seed), null, out _);
                try
                {
                    check(sample);
                }
                catch (Exception exception)
                {
                    throw new XunitException($"Sample {stream} (PCG stream {stream}, seed 0x{Seed:X}) failed: {sample}", exception);
                }
            }
        }
    }
}
