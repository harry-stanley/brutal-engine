using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Lifecycle;

/// <summary>
/// The frame loop without a surface, over <see cref="FakePlatform"/>: its clock moves only by <see cref="FakePlatform.PumpAdvance"/>
/// per pump and by each wait's timeout, so every frame's fixed steps and wait follow from the arithmetic in the comments
/// (10,000,000 ticks per second, 60 fixed steps per second, so one step is 166,666.67 ticks and FixedDelta 166,667).
/// </summary>
public sealed class NoSurfaceLoopTests
{
    [Fact]
    public void FixedUpdate_RunsClockSteps()
    {
        HostPhase phase = default;
        (List<string> frames, HostRunResult result, EngineContext context) = Run(
            TimeSpan.FromMilliseconds(50),
            frameLimit: 3,
            onUpdate: context => phase = context.Phase);

        // Frame 1: 500,000 ticks give exactly 3 steps, so it waits a whole step. Frames 2 and 3: 666,667 ticks give 4 steps
        // each, with 20 and then 40 ticks' worth carried over.
        string[] frame1 = ["pump", "F", "F", "F", "U", "P", "wait 166667"];
        string[] frame = ["pump", "F", "F", "F", "F", "U", "P", "wait 166667"];
        Assert.Equal([.. frame1, .. frame, .. frame], frames);
        Assert.Equal((3, 11), (context.FrameClock.FrameCount, context.FrameClock.StepCount));
        Assert.Equal(3, result.FramesRun);
        Assert.Equal(HostPhase.Running, phase);
    }

    [Fact]
    public void Quit_EndsAfterFrame()
    {
        int updates = 0;
        (List<string> frames, HostRunResult result, _) = Run(
            TimeSpan.Zero,
            frameLimit: 10, // a bound, so a loop that ignores the exit fails instead of hanging
            onUpdate: context =>
            {
                // Queued during frame 2, so frame 3 pumps it, and frame 3 still completes.
                if (++updates == 2)
                {
                    ((RecordingPlatform)context.Platform).Inner.Enqueue(PlatformEvent.Create(new PlatformEventHeader(PlatformEventKind.QuitRequested, default, 0)));
                }
            });

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(3, result.FramesRun);
        Assert.Equal((3, 3), (frames.Count(e => e == "U"), frames.Count(e => e == "P")));
        Assert.Equal("P", frames[^2]);
    }

    [Fact]
    public void RequestExit_EndsAfterFrame()
    {
        int updates = 0;
        (List<string> frames, HostRunResult result, _) = Run(
            TimeSpan.Zero,
            frameLimit: 10, // a bound, so a loop that ignores the exit fails instead of hanging
            onUpdate: context =>
            {
                if (++updates == 2)
                {
                    context.RequestExit();
                }
            });

        Assert.Equal(2, result.FramesRun);
        Assert.Equal((2, 2, 2), (frames.Count(e => e == "pump"), frames.Count(e => e == "U"), frames.Count(e => e == "P")));
        Assert.Equal("P", frames[^2]);
    }

    [Fact]
    public void FrameLimit_CountsFrames()
    {
        (List<string> frames, HostRunResult result, EngineContext context) = Run(TimeSpan.FromMilliseconds(10), frameLimit: 5);

        Assert.Equal(5, result.FramesRun);
        Assert.Equal(5, context.FrameClock.FrameCount);
        Assert.Equal((5, 5, 5), (frames.Count(e => e == "pump"), frames.Count(e => e == "U"), frames.Count(e => e.StartsWith("wait", StringComparison.Ordinal))));
    }

    [Fact]
    public void Pacing_UsesWaitForEvents()
    {
        ManualTimeProvider? clock = null;
        long start = 0;
        (List<string> frames, _, _) = Run(
            TimeSpan.FromMilliseconds(25),
            frameLimit: 3,
            setup: platform => clock = platform.Inner.Clock,
            onInitialize: _ => start = clock!.GetTimestamp());

        // Each frame waits for what is left of the step under way: 1.5 steps leave half a step (83,334 ticks, rounded up);
        // then 2.500004 steps leave 0.499996 of one (83,333); then 2.500002 leave 0.499998 (83,334).
        Assert.Equal(["wait 83334", "wait 83333", "wait 83334"], frames.Where(e => e.StartsWith("wait", StringComparison.Ordinal)));
        Assert.Equal(1 + 2 + 2, frames.Count(e => e == "F"));

        // The clock moved only by the pumps and the waits: nothing else passed time.
        Assert.Equal((3 * 250_000) + 83_334 + 83_333 + 83_334, clock!.GetTimestamp() - start);
    }

    // Runs a game whose systems journal F (FixedUpdate), U (Update) and P (PostUpdate), with the platform's clock moving
    // by pumpAdvance per pump. Returns the journal from the first frame's pump to the last frame's wait.
    private static (List<string> Frames, HostRunResult Result, EngineContext Context) Run(
        TimeSpan pumpAdvance,
        int? frameLimit,
        Action<EngineContext>? onUpdate = null,
        Action<RecordingPlatform>? setup = null,
        Action<EngineContext>? onInitialize = null)
    {
        using HostHarness harness = new()
        {
            Setup = platform =>
            {
                platform.Inner.PumpAdvance = pumpAdvance;
                setup?.Invoke(platform);
            },
        };
        ProbeGame game = new(harness)
        {
            OnInitialize = context =>
            {
                Add(context, ScheduleLabel.FixedUpdate, "F", null);
                Add(context, ScheduleLabel.Update, "U", onUpdate);
                Add(context, ScheduleLabel.PostUpdate, "P", null);
                onInitialize?.Invoke(context);
            },
        };

        HostRunResult result = harness.Run(game, options => options with { FrameLimit = frameLimit });

        int first = harness.Journal.IndexOf("pump");
        int last = harness.Journal.FindIndex(entry => entry.StartsWith("shutdown", StringComparison.Ordinal));
        return (harness.Journal[first..last], result, harness.Context!);

        void Add(EngineContext context, ScheduleLabel label, string name, Action<EngineContext>? onRun) =>
            context.World.Schedules[label].Add(
                new JournalSystem(harness.Journal, name, journalRuns: true) { OnRun = _ => onRun?.Invoke(context) },
                new SystemOptions { Name = name });
    }
}
