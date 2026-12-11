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
            onUpdate: context => phase = context.Phase,
            onInitialize: context => Advance(context, TimeSpan.FromMilliseconds(100)));

        // Start-up time isn't simulated: the 100 ms Initialize took are left out, so frame 1 measures only its own pump.
        // Frame 1: 500,000 ticks give exactly 3 steps, so it waits a whole step. Frames 2 and 3: 666,667 ticks (the pump and
        // the wait) give 4 steps each, with 20 and then 40 ticks' worth carried over. FixedUpdate always gets FixedDelta;
        // Update and PostUpdate get the frame's delta.
        string[] frame1 = ["pump", "F 166667", "F 166667", "F 166667", "U 500000", "P 500000", "wait 166667"];
        string[] frame = ["pump", "F 166667", "F 166667", "F 166667", "F 166667", "U 666667", "P 666667", "wait 166667"];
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
                // Queued during frame 2 behind another event, so frame 3 pumps it second in its batch, and still completes.
                if (++updates == 2)
                {
                    FakePlatform platform = ((RecordingPlatform)context.Platform).Inner;
                    platform.Enqueue(PlatformEvent.CreateDisplay(new PlatformEventHeader(PlatformEventKind.DisplayAdded, default, 0), new DisplayId(2)));
                    platform.Enqueue(PlatformEvent.Create(new PlatformEventHeader(PlatformEventKind.QuitRequested, default, 0)));
                }
            });

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(3, result.FramesRun);
        Assert.Equal((3, 3), (Count(frames, "U"), Count(frames, "P")));
        Assert.StartsWith("P ", frames[^2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(null)] // no frame limit, the default
    public void RequestExit_EndsAfterFrame(int? frameLimit)
    {
        int updates = 0;
        (List<string> frames, HostRunResult result, _) = Run(
            TimeSpan.Zero,
            frameLimit,
            onUpdate: context =>
            {
                // A bound on the test's side, so a loop that ignores the exit fails (the throw crashes the run) instead of hanging.
                Assert.True(++updates <= 20, "The loop ran on past the requested exit.");
                if (updates == 2)
                {
                    context.RequestExit();
                }
            });

        Assert.Equal(2, result.FramesRun);
        Assert.Equal((2, 2, 2), (Count(frames, "pump"), Count(frames, "U"), Count(frames, "P")));
        Assert.StartsWith("P ", frames[^2], StringComparison.Ordinal);
    }

    [Fact]
    public void FrameLimit_CountsFrames()
    {
        (List<string> frames, HostRunResult result, EngineContext context) = Run(TimeSpan.FromMilliseconds(10), frameLimit: 5);

        Assert.Equal(5, result.FramesRun);
        Assert.Equal(5, context.FrameClock.FrameCount);
        Assert.Equal((5, 5, 5), (Count(frames, "pump"), Count(frames, "U"), Count(frames, "wait")));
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
        Assert.Equal(1 + 2 + 2, Count(frames, "F"));

        // The clock moved only by the pumps and the waits: nothing else passed time.
        Assert.Equal((3 * 250_000) + 83_334 + 83_333 + 83_334, clock!.GetTimestamp() - start);
    }

    [Theory]
    [InlineData(40_000, 126_667)]
    [InlineData(166_666, 1)]
    [InlineData(166_667, 0)] // exactly the step that remained
    [InlineData(400_000, 0)] // longer than the step that remained: a zero wait only checks for events
    public void Pacing_SubtractsTheFramesWork(long workTicks, long waitTicks)
    {
        // Frame 1's 500,000 ticks give exactly 3 steps, so a whole step (166,667 ticks) remained at its timestamp. Its
        // Update takes workTicks of the platform's clock, and the wait is shorter by exactly that, down to zero.
        (List<string> frames, _, _) = Run(
            TimeSpan.FromMilliseconds(50),
            frameLimit: 1,
            onUpdate: context => Advance(context, TimeSpan.FromTicks(workTicks)));

        Assert.Equal(["pump", "F 166667", "F 166667", "F 166667", "U 500000", "P 500000", $"wait {waitTicks}"], frames);
    }

    [Fact]
    public void Exception_FromASystem_Exit70AndOnlyLoggingStops()
    {
        InvalidOperationException thrown = new("The system broke.");
        int updates = 0;
        using HostHarness harness = new();
        ProbeGame game = new(harness, new JournalModule(harness, "a"))
        {
            OnInitialize = context => context.World.Schedules[ScheduleLabel.Update].Add(
                new JournalSystem(harness.Journal, "U", journalRuns: true)
                {
                    OnRun = _ =>
                    {
                        if (++updates == 2)
                        {
                            throw thrown;
                        }
                    },
                },
                new SystemOptions { Name = "U" }),
        };

        HostRunResult result = harness.Run(game, options => options with { FrameLimit = 10 });

        Assert.Equal(HostExitCode.Crashed, result.ExitCode);
        Assert.Same(thrown, result.CrashException);
        Assert.Equal(1, result.FramesRun);

        // Frame 2's Update threw; nothing that touches game state or the platform ran after it: no shutdown, no module
        // stop, no world or platform disposal. Only the log sinks were disposed.
        Assert.Equal(["pump", "U", "wait 166667", "pump", "U"], harness.Journal[harness.Journal.IndexOf("pump")..]);
        Assert.Equal(("alive", "disposed"), (harness.WorldState(), harness.LoggerState()));
        harness.Context!.World.Dispose();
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

        Assert.Contains("pump", harness.Journal);
        int first = harness.Journal.IndexOf("pump");
        int last = harness.Journal.FindIndex(entry => entry.StartsWith("shutdown", StringComparison.Ordinal));
        return (harness.Journal[first..last], result, harness.Context!);

        // Each run journals the system's name and the delta its schedule got, in ticks.
        void Add(EngineContext context, ScheduleLabel label, string name, Action<EngineContext>? onRun) =>
            context.World.Schedules[label].Add(
                new JournalSystem(harness.Journal, name)
                {
                    OnRun = system =>
                    {
                        harness.Journal.Add($"{name} {system.Delta.Ticks}");
                        onRun?.Invoke(context);
                    },
                },
                new SystemOptions { Name = name });
    }

    // Moves the platform's clock on, as if the caller took that long.
    private static void Advance(EngineContext context, TimeSpan time) => ((RecordingPlatform)context.Platform).Inner.Clock.Advance(time);

    // The journal entries for a system, the pump or the wait, by their first word.
    private static int Count(List<string> frames, string name) =>
        frames.Count(entry => entry == name || entry.StartsWith(name + " ", StringComparison.Ordinal));
}
