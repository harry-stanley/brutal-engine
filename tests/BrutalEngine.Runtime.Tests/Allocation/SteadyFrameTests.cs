using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Allocation;

/// <summary>
/// The steady-state allocation measurement of docs/design/runtime.md section 4, "Zero allocation": steady frames allocate
/// nothing, every non-steady cause leaves out its frame and only that frame, and the total and count reach the result and
/// the exit line.
/// </summary>
/// <remarks>
/// Most rows run <see cref="Frames"/> frames in which the probe allocates <see cref="Small"/> bytes at every frame's end and
/// <see cref="Big"/> bytes in each frame the row expects left out, so a total of exactly <see cref="Small"/> per counted
/// frame shows which frames were left out, not only how many.
/// </remarks>
// Runs alone: the rows measure what the engine allocates on its own frame thread, and other hosts running on other
// threads of the same process (a test-runner artefact, not a game) can put bytes into a measured frame.
[Collection(nameof(OverlayModule.OverlaySteadyRunsAlone))]
public sealed class SteadyFrameTests
{
    private const int Frames = 6;
    private const long CauseFrame = 3;

    private static long Small { get; } = Garbage.BytesOf(Garbage.SmallLength);

    private static long Big { get; } = Garbage.BytesOf(Garbage.BigLength);

    public enum Cause
    {
        FirstFrame,
        DisplayAdded,
        DisplayRemoved,
        DisplayContentScaleChanged,
        DisplayCurrentModeChanged,
        SystemAddedToFixedUpdate,
        SystemAddedToUpdate,
        SystemAddedToPostUpdate,
        MarkedBySystem,
        SwapchainRecreated,
        SwapchainRecreationSkipped,
        SurfaceLost,
        SwapchainCreatedOnRestore,
        DeviceRecovered,
    }

    public enum Counterpart
    {
        None,
        WindowDisplayChanged,
        WindowDisplayScaleChanged,
        OtherWindowMinimised,
    }

    public enum Ending
    {
        Normal,
        Fatal,
        GpuTimeout,
        StartupFailed,
    }

    public static TheoryData<Cause, bool> Causes()
    {
        TheoryData<Cause, bool> data = [];
        foreach (Cause cause in Enum.GetValues<Cause>())
        {
            bool graphicsOnly = cause is Cause.SwapchainRecreated or Cause.SwapchainRecreationSkipped or Cause.SurfaceLost
                or Cause.SwapchainCreatedOnRestore or Cause.DeviceRecovered;

            // FixedUpdate runs only when the clock advances, which the no-surface loop's wait does.
            bool noSurfaceOnly = cause is Cause.SystemAddedToFixedUpdate or Cause.SystemAddedToUpdate or Cause.SystemAddedToPostUpdate;
            if (!graphicsOnly)
            {
                data.Add(cause, false);
            }

            if (!noSurfaceOnly)
            {
                data.Add(cause, true);
            }
        }

        return data;
    }

    [Theory]
    [InlineData(false)] // NoSurface
    [InlineData(true)] // the fake graphics backend
    public void ThousandFrames_DoNotAllocate(bool graphics)
    {
        // A warm-up run first: the first call of each path JITs and loads types, which this test doesn't measure.
        _ = RunSteady(graphics, 20);

        (HostRunResult result, SteadyProbe probe, MotionSystem[] systems) = RunSteady(graphics, 1_001);

        // Frame 0 is the first of its phase; the other 1,000 are steady and allocate nothing.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(1_001, result.FramesRun);
        Assert.Equal(1_000, result.SteadyStateFrames);
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
        Assert.Equal(1_001, probe.Ends);
        Assert.Equal(graphics ? 1_001 : 0, probe.Records);
        Assert.All(systems, system => Assert.Equal(1_001, system.Runs));
    }

    [Theory]
    [MemberData(nameof(Causes))]
    public void NonSteadyCause_Excluded(Cause cause, bool graphics)
    {
        WarmUp(graphics);
        using SteadyHarness harness = new(graphics);
        long[] excluded = cause switch
        {
            Cause.FirstFrame => [0],

            // The cancelled recreation of the frame before the restore is a recreation too.
            Cause.SwapchainCreatedOnRestore => [0, CauseFrame - 1, CauseFrame],

            // A failed recreation makes the next acquire create the swapchain again; a recovered device's swapchain is
            // recreated on its new surface at the next acquire.
            Cause.SwapchainRecreationSkipped or Cause.DeviceRecovered => [0, CauseFrame, CauseFrame + 1],

            // Adding a system is load-time work, so the frame that adds it is marked by the code that adds it.
            Cause.SystemAddedToFixedUpdate or Cause.SystemAddedToUpdate or Cause.SystemAddedToPostUpdate => [0, CauseFrame - 1, CauseFrame],
            _ => [0, CauseFrame],
        };

        // Made before the run: a hook that made them would allocate in a measured frame.
        PlatformEvent[] displayEvents = DisplayEvents(cause);
        FakePlatformWindow? window = null;
        long current = -1;
        bool markInSystem = false;
        MotionSystem added = new(() => current);
        int paused = 0;
        SteadyProbe probe = new()
        {
            OnBegin = (in FrameContext frame) =>
            {
                current = frame.FrameNumber;
                markInSystem = cause == Cause.MarkedBySystem && frame.FrameNumber == CauseFrame;
                if (cause == Cause.SwapchainCreatedOnRestore && IsPaused(in frame) && ++paused == 2)
                {
                    window!.ChangeState(WindowState.Visible);
                }
            },
            OnRecord = (in FrameContext frame) =>
            {
                if (cause == Cause.SwapchainCreatedOnRestore && frame.FrameNumber == CauseFrame - 1)
                {
                    window!.ChangeState(WindowState.Visible | WindowState.Minimized);
                }
            },
            OnEnd = (in FrameContext frame) =>
            {
                AllocateFor(in frame, excluded);
                if (!IsPaused(in frame) && frame.FrameNumber == CauseFrame - 1)
                {
                    Arrange(cause, harness, frame.Engine, added, displayEvents);
                }

                if (cause == Cause.SwapchainCreatedOnRestore && !IsPaused(in frame) && frame.FrameNumber == CauseFrame - 2)
                {
                    harness.Backend.Script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, 3);
                }
            },
        };
        SteadyGame game = new(probe)
        {
            OnInitialize = context =>
            {
                window = graphics ? harness.Platform!.Windows[0] : null;
                if (window is not null)
                {
                    WarmStateChanges(window);
                }

                context.World.Schedules[ScheduleLabel.Update].Add(
                    new MotionSystem { OnRun = () => MarkIf(markInSystem, context) }, new SystemOptions { Name = "marker" });
                return Result.Success;
            },
        };

        HostRunResult result = harness.Run(game, Frames);

        // Only the listed frames were left out, each with its Big allocation; every counted frame allocated Small.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(Frames, result.FramesRun);
        Assert.Equal(Frames - excluded.Length, result.SteadyStateFrames);
        Assert.Equal(Small * (Frames - excluded.Length), result.SteadyStateAllocatedBytes);
        AssertArranged(cause, probe, added);
    }

    [Theory]
    [InlineData(Counterpart.None, false)]
    [InlineData(Counterpart.None, true)]
    [InlineData(Counterpart.WindowDisplayChanged, false)] // a window's display event: no display list rebuild
    [InlineData(Counterpart.WindowDisplayScaleChanged, false)]
    [InlineData(Counterpart.OtherWindowMinimised, false)] // only the main window pauses; there is none without a surface
    [InlineData(Counterpart.OtherWindowMinimised, true)]
    public void AllocatingModule_Counted(Counterpart counterpart, bool graphics)
    {
        WarmUp(graphics);
        using SteadyHarness harness = new(graphics);
        long[] big = [CauseFrame];

        // Made before the frames: a hook that made them would allocate in a measured frame.
        PlatformEvent windowEvent = counterpart switch
        {
            Counterpart.WindowDisplayChanged => PlatformEvent.CreateDisplay(new PlatformEventHeader(PlatformEventKind.WindowDisplayChanged, new WindowId(7), 1), new DisplayId(1)),
            Counterpart.WindowDisplayScaleChanged => PlatformEvent.CreateScale(new PlatformEventHeader(PlatformEventKind.WindowDisplayScaleChanged, new WindowId(7), 1), 2),
            _ => default,
        };
        FakePlatformWindow? other = null;
        SteadyProbe probe = new()
        {
            OnEnd = (in FrameContext frame) =>
            {
                AllocateFor(in frame, big);
                if (frame.FrameNumber != CauseFrame - 1)
                {
                    return;
                }

                if (other is not null)
                {
                    other.ChangeState(WindowState.Visible | WindowState.Minimized);
                }
                else if (counterpart != Counterpart.None)
                {
                    harness.Platform!.Enqueue(in windowEvent);
                }
            },
        };
        SteadyGame game = new(probe)
        {
            OnInitialize = context =>
            {
                if (counterpart != Counterpart.OtherWindowMinimised)
                {
                    return Result.Success;
                }

                Result<IWindow> created = context.Platform.CreateWindow(new WindowOptions { Title = "Tools", Surface = WindowSurface.None });
                other = harness.Platform!.Windows[^1];
                WarmStateChanges(other);
                return created.ToResult();
            },
        };

        HostRunResult result = harness.Run(game, Frames);

        // The frame's allocation counts: only the first frame is left out.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(Frames, result.FramesRun);
        Assert.Equal(Frames - 1, result.SteadyStateFrames);
        Assert.Equal((Small * (Frames - 1)) + Big, result.SteadyStateAllocatedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarkedFrame_NotCounted(bool graphics)
    {
        WarmUp(graphics);
        using SteadyHarness harness = new(graphics);

        // The marked frame allocates Big and is left out; the frame after it allocates Big too and counts, so the mark
        // was cleared after one frame.
        long[] big = [CauseFrame, CauseFrame + 1];
        SteadyProbe probe = new()
        {
            OnEnd = (in FrameContext frame) =>
            {
                AllocateFor(in frame, big);
                if (frame.FrameNumber == CauseFrame)
                {
                    frame.Engine.MarkFrameNonSteady();
                }
            },
        };

        HostRunResult result = harness.Run(new SteadyGame(probe), Frames);

        Assert.Equal(Frames - 2, result.SteadyStateFrames);
        Assert.Equal((Small * (Frames - 2)) + Big, result.SteadyStateAllocatedBytes);
    }

    [Fact]
    public void PumpAllocation_Counted()
    {
        // The measurement starts before the pump: a pump that allocates in a steady frame counts.
        WarmUp(false);
        using SteadyHarness harness = new(false);
        SteadyProbe probe = new()
        {
            OnEnd = (in FrameContext frame) =>
            {
                AllocateFor(in frame, []);
                if (frame.FrameNumber == CauseFrame - 1)
                {
                    harness.AllocateInNextPump = true;
                }
            },
        };

        HostRunResult result = harness.Run(new SteadyGame(probe), Frames);

        Assert.False(harness.AllocateInNextPump);
        Assert.Equal(Frames - 1, result.SteadyStateFrames);
        Assert.Equal((Small * (Frames - 1)) + Big, result.SteadyStateAllocatedBytes);
    }

    [Theory]
    [InlineData(false)] // the waits allocate and aren't measured
    [InlineData(true)] // a mark made while minimised doesn't carry over to the next frame
    public void MinimisedWait_NotMeasured(bool markWhilePaused)
    {
        WarmUp(true);
        using SteadyHarness harness = new(true);
        int paused = 0;
        long[] big = markWhilePaused ? [CauseFrame] : [];
        FakePlatformWindow? window = null;
        SteadyProbe probe = new()
        {
            OnBegin = (in FrameContext frame) =>
            {
                if (!IsPaused(in frame))
                {
                    return;
                }

                // A paused iteration: allocates, may mark, and the second one restores the window.
                Garbage.Allocate(Garbage.BigLength);
                if (markWhilePaused)
                {
                    frame.Engine.MarkFrameNonSteady();
                }

                if (++paused == 2)
                {
                    window!.ChangeState(WindowState.Visible);
                }
            },
            OnEnd = (in FrameContext frame) =>
            {
                if (IsPaused(in frame))
                {
                    return;
                }

                AllocateFor(in frame, big);
                if (frame.FrameNumber == CauseFrame - 1)
                {
                    window!.ChangeState(WindowState.Visible | WindowState.Minimized);
                }
            },
        };
        SteadyGame game = new(probe)
        {
            OnInitialize = _ =>
            {
                window = harness.Platform!.Windows[0];
                WarmStateChanges(window);
                return Result.Success;
            },
        };

        HostRunResult result = harness.Run(game, Frames);

        // The two paused iterations ran and were neither frames nor measured; the resumed frame counted.
        Assert.Equal(2, paused);
        Assert.Equal(Frames, result.FramesRun);
        Assert.Equal(Frames - 1, result.SteadyStateFrames);
        Assert.Equal((Small * (Frames - 1)) + (markWhilePaused ? Big : 0), result.SteadyStateAllocatedBytes);
    }

    [Theory]
    [InlineData(Ending.Normal)]
    [InlineData(Ending.Fatal)] // a failed swapchain recreation: the fatal path
    [InlineData(Ending.GpuTimeout)] // the abandon path
    [InlineData(Ending.StartupFailed)] // no frame loop: no line
    public void ExitLine_Logged(Ending ending)
    {
        bool graphics = ending is Ending.Fatal or Ending.GpuTimeout;
        WarmUp(graphics);
        using SteadyHarness harness = new(graphics);
        SteadyProbe probe = new()
        {
            OnEnd = (in FrameContext frame) =>
            {
                AllocateFor(in frame, []);
                if (frame.FrameNumber == CauseFrame)
                {
                    Garbage.Allocate(Garbage.BigLength);
                }

                if (frame.FrameNumber != CauseFrame)
                {
                    return;
                }

                FakeBackendScript script = harness.Backend.Script;
                if (ending == Ending.Fatal)
                {
                    script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, 3);
                    script.FailNext(FakeBackendOperation.CreateSwapchain, new EngineError(ErrorKind.Native, "No swapchain.", 5));
                }
                else if (ending == Ending.GpuTimeout)
                {
                    script.FailNext(FakeBackendOperation.WaitForFrame, new EngineError(ErrorKind.Timeout, "The fence wait ran out of time.", -4));
                }
            },
        };

        EngineError refused = new(ErrorKind.Unavailable, "The game can't start.", 1);
        SteadyGame game = new(probe) { OnInitialize = _ => ending == Ending.StartupFailed ? refused : Result.Success };

        HostRunResult result = harness.Run(game, Frames);
        List<string> lines = harness.LogLines();
        if (ending == Ending.StartupFailed)
        {
            Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
            Assert.Equal((0, 0), (result.SteadyStateFrames, result.SteadyStateAllocatedBytes));
            Assert.DoesNotContain(lines, line => line.Contains("steady-state frames", StringComparison.Ordinal));
            return;
        }

        // Frames 1-3 are steady (frame 3 with its Big allocation); a failing frame 4 is left out and ends the run.
        long frames = ending == Ending.Normal ? Frames - 1 : CauseFrame;
        Assert.Equal(ending == Ending.Normal ? HostExitCode.Success : HostExitCode.RuntimeFailure, result.ExitCode);
        Assert.Equal(frames, result.SteadyStateFrames);
        Assert.Equal((Small * frames) + Big, result.SteadyStateAllocatedBytes);

        // Once, at Information, in the documented words with the result's numbers; after the fatal report and before the
        // teardown, whose abandon line comes after it.
        string expected = $"Information Runtime {result.SteadyStateAllocatedBytes} managed bytes allocated over {result.SteadyStateFrames} steady-state frames.";
        Assert.Single(lines, line => line.Contains("steady-state frames", StringComparison.Ordinal));
        int exitLine = lines.IndexOf(expected);
        Assert.True(exitLine >= 0, string.Join("\n", lines));
        if (ending != Ending.Normal)
        {
            Assert.True(exitLine > lines.FindIndex(line => line.StartsWith("Critical Runtime", StringComparison.Ordinal)));
        }

        if (ending == Ending.GpuTimeout)
        {
            Assert.True(exitLine < lines.FindIndex(line => line.StartsWith("Error Runtime The GPU stopped responding", StringComparison.Ordinal)));
        }
    }

    // A run of the given frames with five motion systems over 64 entities in Update and the probe; nothing allocates.
    private static (HostRunResult Result, SteadyProbe Probe, MotionSystem[] Systems) RunSteady(bool graphics, int frames)
    {
        using SteadyHarness harness = new(graphics);
        SteadyProbe probe = new();
        var systems = new MotionSystem[5];
        SteadyGame game = new(probe)
        {
            OnInitialize = context =>
            {
                for (int i = 0; i < 64; i++)
                {
                    _ = context.World.Spawn(new Motion(i, 1));
                }

                Schedule update = context.World.Schedules[ScheduleLabel.Update];
                for (int i = 0; i < systems.Length; i++)
                {
                    systems[i] = new MotionSystem();
                    update.Add(systems[i], new SystemOptions { Name = "Move" + i, After = i == 0 ? [] : ["Move" + (i - 1)] });
                }

                return Result.Success;
            },
        };

        return (harness.Run(game, frames), probe, systems);
    }

    // Warms the paths a scenario runs (the first call of each JITs and loads types) with short runs: a steady one, and one
    // whose first frame pumps a queued event, as the rows' arranged frames do.
    private static void WarmUp(bool graphics)
    {
        _ = RunSteady(graphics, 4);
        using SteadyHarness harness = new(graphics);
        var queued = PlatformEvent.CreateScale(new PlatformEventHeader(PlatformEventKind.WindowDisplayScaleChanged, new WindowId(7), 1), 2);
        SteadyGame game = new(new SteadyProbe())
        {
            OnInitialize = _ =>
            {
                harness.Platform!.Enqueue(in queued);
                return Result.Success;
            },
        };

        _ = harness.Run(game, 4);
    }

    // Whether the hook runs in an iteration paused by the minimised main window: it has the default timing, which a frame
    // after the first never has here (the harness's clock moves on every pump or wait).
    private static bool IsPaused(in FrameContext frame) => frame.Timing == default && frame.FrameNumber > 0;

    // Allocates Small at a frame's end, and Big in a frame listed; nothing in a paused iteration.
    private static void AllocateFor(in FrameContext frame, long[] bigFrames)
    {
        if (IsPaused(in frame))
        {
            return;
        }

        Garbage.Allocate(Garbage.SmallLength);
        if (Array.IndexOf(bigFrames, frame.FrameNumber) >= 0)
        {
            Garbage.Allocate(Garbage.BigLength);
        }
    }

    // Minimises and restores a window before the frames, so a test's first state change in a measured frame isn't the
    // process's first (whose one-time work allocates). The events reach frame 0, which isn't measured.
    private static void WarmStateChanges(FakePlatformWindow window)
    {
        window.ChangeState(WindowState.Visible | WindowState.Minimized);
        window.ChangeState(WindowState.Visible);
    }

    private static void MarkIf(bool mark, EngineContext context)
    {
        if (mark)
        {
            context.MarkFrameNonSteady();
        }
    }

    // Sets the cause up at the end of the frame before CauseFrame.
    private static void Arrange(Cause cause, SteadyHarness harness, EngineContext context, MotionSystem added, PlatformEvent[] displayEvents)
    {
        FakeBackendScript script = harness.Backend.Script;
        switch (cause)
        {
            case Cause.DisplayAdded or Cause.DisplayRemoved or Cause.DisplayContentScaleChanged or Cause.DisplayCurrentModeChanged:
                foreach (ref readonly PlatformEvent queued in displayEvents.AsSpan())
                {
                    harness.Platform!.Enqueue(in queued);
                }

                break;
            case Cause.SystemAddedToFixedUpdate or Cause.SystemAddedToUpdate or Cause.SystemAddedToPostUpdate:
                ScheduleLabel label = cause == Cause.SystemAddedToFixedUpdate ? ScheduleLabel.FixedUpdate
                    : cause == Cause.SystemAddedToUpdate ? ScheduleLabel.Update : ScheduleLabel.PostUpdate;
                context.World.Schedules[label].Add(added, new SystemOptions { Name = "added" });
                context.MarkFrameNonSteady();
                break;
            case Cause.SwapchainRecreated:
                script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.OutOfDate, 2);
                break;
            case Cause.SwapchainRecreationSkipped:
                script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.OutOfDate, 2);
                script.FailNext(FakeBackendOperation.CreateSwapchain, new EngineError(ErrorKind.Native, "No swapchain this time.", 5));
                break;
            case Cause.SurfaceLost:
                script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, 3);
                break;
            case Cause.DeviceRecovered:
                script.FailNext(FakeBackendOperation.Execute, new EngineError(ErrorKind.Unavailable, "The device is gone.", -4));
                break;
            default:
                // FirstFrame and MarkedBySystem need nothing here; SwapchainCreatedOnRestore is set up a frame earlier.
                break;
        }
    }

    // The batch a display cause queues: a window's display event ahead of the display event, so the rule has to look past
    // an event it skips to find the display event behind it. Empty for the other causes.
    private static PlatformEvent[] DisplayEvents(Cause cause)
    {
        var leading = PlatformEvent.CreateDisplay(new PlatformEventHeader(PlatformEventKind.WindowDisplayChanged, new WindowId(7), 1), new DisplayId(1));
        return cause switch
        {
            Cause.DisplayAdded => [leading, PlatformEvent.CreateDisplay(new PlatformEventHeader(PlatformEventKind.DisplayAdded, default, 1), new DisplayId(1))],
            Cause.DisplayRemoved => [leading, PlatformEvent.CreateDisplay(new PlatformEventHeader(PlatformEventKind.DisplayRemoved, default, 1), new DisplayId(1))],
            Cause.DisplayCurrentModeChanged => [leading, PlatformEvent.CreateDisplay(new PlatformEventHeader(PlatformEventKind.DisplayCurrentModeChanged, default, 1), new DisplayId(1))],
            Cause.DisplayContentScaleChanged => [leading, PlatformEvent.CreateDisplayScale(
                new PlatformEventHeader(PlatformEventKind.DisplayContentScaleChanged, default, 1), new DisplayId(1), 2)],
            _ => [],
        };
    }

    // Checks the cause really happened in the frame the row expects.
    private static void AssertArranged(Cause cause, SteadyProbe probe, MotionSystem added)
    {
        switch (cause)
        {
            case Cause.SystemAddedToFixedUpdate or Cause.SystemAddedToUpdate or Cause.SystemAddedToPostUpdate:
                Assert.Equal(CauseFrame, added.FirstRunFrame);
                break;
            case Cause.SwapchainRecreated:
                Assert.Equal(AcquireStatus.Recreated, probe.Statuses[CauseFrame]);
                break;
            case Cause.SwapchainRecreationSkipped:
                Assert.Equal([AcquireStatus.Skipped, AcquireStatus.Recreated], probe.Statuses[(int)CauseFrame..(int)(CauseFrame + 2)]);
                break;
            case Cause.SurfaceLost:
                Assert.Equal([AcquireStatus.SurfaceLost, AcquireStatus.Acquired], probe.Statuses[(int)CauseFrame..(int)(CauseFrame + 2)]);
                break;
            case Cause.SwapchainCreatedOnRestore:
                Assert.Equal([AcquireStatus.SurfaceLost, AcquireStatus.Acquired], probe.Statuses[(int)(CauseFrame - 1)..(int)(CauseFrame + 1)]);
                break;
            case Cause.DeviceRecovered:
                Assert.Equal(AcquireStatus.Recreated, probe.Statuses[CauseFrame + 1]);
                break;
            default:
                break;
        }
    }
}
