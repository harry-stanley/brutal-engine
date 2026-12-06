using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Tests.Lifecycle;
using BrutalEngine.Runtime.Tests.Rendering;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Minimised;

/// <summary>
/// The minimised main window of docs/design/runtime.md section 4 ("One frame", "Minimised windows"): every pump is
/// followed by the frame modules' BeginFrame and EndFrame only, then a 1 s wait; on restore the clock is rebased, so the
/// pause is neither simulated nor counted as a spiral, and paused iterations aren't frames. A swapchain recreation that a
/// minimised window cancels waits for the restore.
/// </summary>
public sealed class MinimisedTests
{
    private static TimeSpan Pump => TimeSpan.FromMilliseconds(10);

    public enum Minimise
    {
        State,
        ZeroWidth,
        ZeroHeight,
    }

    [Theory]
    [InlineData(Minimise.State)]
    [InlineData(Minimise.ZeroWidth)]
    [InlineData(Minimise.ZeroHeight)]
    public void EveryPump_BeginAndEndFrameOnly(Minimise how)
    {
        using GraphicsHarness harness = new();
        List<long> timestamps = [];
        LoopProbe probe = new(harness, "p")
        {
            // The third paused BeginFrame restores the window.
            OnBegin = frame =>
            {
                timestamps.Add(frame.Engine.Platform.Clock.GetTimestamp());
                if (timestamps.Count == 3)
                {
                    Restore(harness.Platform!.Windows[0], how);
                }
            },
        };
        GraphicsGame game = new(harness, probe) { OnInitialize = context => MinimiseWithSystem(harness, context, how) };

        (HostRunResult result, _) = harness.Execute(game, harness.Options(o => o with { FrameLimit = 2 }));

        // Three paused iterations of BeginFrame and EndFrame alone (no schedule, no device frame, no extract, prepare or
        // record), then the two frames.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        string[] paused = ["begin p", "end p"];
        string[] frame = ["begin p", "update", "backend BeginFrame", "extract p", "prepare p", "backend AcquireImage", "record p", "backend Execute", "backend Present", "end p"];
        int first = harness.Journal.IndexOf("begin p");
        Assert.Equal([.. paused, .. paused, .. paused, .. frame, .. frame], harness.Journal[first..harness.Journal.IndexOf("shutdown")]);

        // Each paused BeginFrame got the batch its pump returned: the change that minimised the window, then nothing, and
        // the restoring change reached the first frame. Each paused iteration waited 1 s, except the last, whose wait
        // returned at once for the restoring events.
        PlatformEventKind change = how == Minimise.State ? PlatformEventKind.WindowMinimized : PlatformEventKind.WindowPixelSizeChanged;
        PlatformEventKind restore = how == Minimise.State ? PlatformEventKind.WindowRestored : PlatformEventKind.WindowPixelSizeChanged;
        Assert.Equal([[change], [], [], [restore], []], probe.Batches);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.Zero], timestamps.Zip(timestamps.Skip(1), (a, b) => TimeSpan.FromTicks(b - a)).Take(3));
    }

    [Fact]
    public void Restore_RebasesWithoutSpiral()
    {
        using GraphicsHarness harness = new() { Setup = platform => platform.PumpAdvance = Pump };
        int paused = 0;
        LoopProbe probe = new(harness, "p")
        {
            OnBegin = frame =>
            {
                if (frame.Timing == default && ++paused == 5)
                {
                    harness.Platform!.Windows[0].ChangeState(WindowState.Visible);
                }
            },
            OnEnd = frame =>
            {
                if (frame.FrameNumber == 0 && frame.Timing != default)
                {
                    harness.Platform!.Windows[0].ChangeState(WindowState.Visible | WindowState.Minimized);
                }
            },
        };

        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness, probe), harness.Options(o => o with { FrameLimit = 2 }));

        // Over 4 s passed while minimised; the first frame after the restore measured only its own pump, unclamped, and the
        // spiral counter didn't move.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(5, paused);
        FrameTiming restored = probe.Frames.Last(entry => entry.Hook == "begin").Frame.Timing;
        Assert.Equal((Pump, false), (restored.Delta, restored.Clamped));
        FixedStepClock clock = harness.Context!.FrameClock;
        Assert.Equal((0L, 2L), (clock.SpiralCount, clock.FrameCount));
    }

    [Fact]
    public void Restore_DuringWait_RebasesAfterWait()
    {
        using GraphicsHarness harness = new() { Setup = platform => platform.PumpAdvance = Pump };
        long pausedEnd = 0;
        long restoredBegin = 0;
        LoopProbe probe = new(harness, "p")
        {
            OnBegin = frame =>
            {
                if (frame.FrameNumber == 1 && frame.Timing != default)
                {
                    restoredBegin = frame.Engine.Platform.Clock.GetTimestamp();
                }
            },
            OnEnd = frame =>
            {
                FakePlatform platform = harness.Platform!;
                if (frame.Timing != default)
                {
                    if (frame.FrameNumber == 0)
                    {
                        platform.Windows[0].ChangeState(WindowState.Visible | WindowState.Minimized);
                    }

                    return;
                }

                // The restore arrives during the host's wait, as SDL wakes for it partway through: the window is restored
                // now and its events are pumped away, so the wait finds nothing queued and runs its full second.
                platform.Windows[0].ChangeState(WindowState.Visible);
                _ = platform.PumpEvents();
                pausedEnd = platform.Clock.GetTimestamp();
            },
        };

        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness, probe), harness.Options(o => o with { FrameLimit = 2 }));

        // The wait that ended the pause took its second (the host's pump after it adds one more), and none of that time
        // reached the first restored frame: it measured only its own pump, unclamped, and the spiral counter didn't move.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(TimeSpan.FromSeconds(1) + Pump, TimeSpan.FromTicks(restoredBegin - pausedEnd));
        FrameTiming restored = probe.Frames.Last(entry => entry.Hook == "begin").Frame.Timing;
        Assert.Equal((Pump, false), (restored.Delta, restored.Clamped));
        FixedStepClock clock = harness.Context!.FrameClock;
        Assert.Equal((0L, 2L), (clock.SpiralCount, clock.FrameCount));
    }

    [Fact]
    public void Waits_NotCountedAsFrames()
    {
        // A clock that moves, so a frame's timing is never the default one that marks a paused iteration.
        using GraphicsHarness harness = new() { Setup = platform => platform.PumpAdvance = Pump };
        int paused = 0;
        LoopProbe probe = new(harness, "p")
        {
            OnBegin = frame =>
            {
                if (frame.Timing == default && ++paused == 4)
                {
                    harness.Platform!.Windows[0].ChangeState(WindowState.Visible);
                }
            },
            OnEnd = frame =>
            {
                if (frame.FrameNumber == 1 && paused == 0)
                {
                    harness.Platform!.Windows[0].ChangeState(WindowState.Visible | WindowState.Minimized);
                }
            },
        };

        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness, probe), harness.Options(o => o with { FrameLimit = 3 }));

        // Three frames ran, as the limit says, besides the four paused iterations; those carried the number of the next
        // frame, the default timing and the Running phase.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(3, result.FramesRun);
        Assert.Equal(4, paused);
        Assert.Equal([0L, 1, 2, 2, 2, 2, 2], probe.Frames.Where(entry => entry.Hook == "begin").Select(entry => entry.Frame.FrameNumber));
        Assert.Equal(Enumerable.Repeat(HostPhase.Running, 8), probe.Frames.Where(entry => entry.Frame.Timing == default).Select(entry => entry.Frame.Phase));
        Assert.Equal(3, harness.Backend.LastDevice!.Calls.Count(call => call.Operation == FakeBackendOperation.BeginFrame));
        Assert.Equal(3L, harness.Context!.FrameClock.FrameCount);
    }

    [Fact]
    public void ExitRequested_WhileMinimised_EndsWithoutWaiting()
    {
        using GraphicsHarness harness = new();
        long? waited = null;
        long start = 0;
        LoopProbe probe = new(harness, "p") { OnStop = context => waited = context.Platform.Clock.GetTimestamp() - start };
        GraphicsGame game = new(harness, probe)
        {
            OnInitialize = context =>
            {
                start = context.Platform.Clock.GetTimestamp();
                harness.Platform!.Windows[0].ChangeState(WindowState.Visible | WindowState.Minimized);
                harness.Platform.Enqueue(PlatformEvent.Create(new PlatformEventHeader(PlatformEventKind.QuitRequested, default, 0)));
                return Result.Success;
            },
        };

        (HostRunResult result, _) = harness.Execute(game, harness.Options(o => o with { FrameLimit = 2 }));

        // The quit's batch still reached BeginFrame and EndFrame, then the run ended with no wait and no frame.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(0, result.FramesRun);
        Assert.Equal(["begin p", "end p"], harness.Journal.Where(entry => entry is "begin p" or "end p"));
        Assert.Equal(0, waited);
    }

    [Theory]
    [InlineData(false, Minimise.State)]
    [InlineData(false, Minimise.ZeroWidth)]
    [InlineData(true, Minimise.State)] // no surface: there is no main window, only the game's
    [InlineData(true, Minimise.ZeroHeight)]
    public void OtherWindowMinimised_DoesNotPause(bool noSurface, Minimise how)
    {
        using GraphicsHarness harness = new();
        int begun = 0;

        // A pause would never end (nothing restores the window): the tenth BeginFrame ends the run instead.
        LoopProbe probe = new(harness, "p")
        {
            OnBegin = frame =>
            {
                if (++begun == 10)
                {
                    frame.Engine.RequestExit();
                }
            },
        };
        GraphicsGame game = new(harness, probe)
        {
            OnInitialize = context =>
            {
                Result<IWindow> other = context.Platform.CreateWindow(new WindowOptions { Title = "Tools", Surface = WindowSurface.None });
                MinimiseWindow(harness.Platform!.Windows[^1], how);
                return other.ToResult();
            },
        };

        (HostRunResult result, _) = harness.Execute(game, harness.Options(o => o with { FrameLimit = 2, Headless = noSurface ? HeadlessMode.NoSurface : HeadlessMode.None }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(2, result.FramesRun);
        Assert.Equal(2, begun);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SurfaceLost_WhileMinimised_RecreatesOnRestore(bool restoreFails)
    {
        using GraphicsHarness harness = new() { Setup = platform => platform.PumpAdvance = Pump };
        EngineError error = new(ErrorKind.NotFound, "The surface is gone for good.", 3);
        int paused = 0;
        PresentMode? presentMode = null;
        LoopProbe probe = new(harness, "p")
        {
            // Frame 0's acquire reports a lost surface, and the window is minimised before the submit, so the recreation
            // after it is cancelled by the device; the second paused BeginFrame restores the window.
            OnRecord = frame =>
            {
                if (frame.FrameNumber == 0)
                {
                    harness.Platform!.Windows[0].ChangeState(WindowState.Visible | WindowState.Minimized);
                }
            },
            OnEnd = frame =>
            {
                if (frame.FrameNumber == 1 && frame.Timing != default)
                {
                    presentMode = frame.Engine.Graphics!.GetSwapchainInfo(frame.Engine.Swapchain).PresentMode;
                }
            },
            OnBegin = frame =>
            {
                if (frame.Timing == default && ++paused == 2)
                {
                    harness.Platform!.Windows[0].ChangeState(WindowState.Visible);
                    if (restoreFails)
                    {
                        harness.Backend.Script.FailNext(FakeBackendOperation.CreateSwapchain, error);
                    }
                }
            },
        };
        SwapchainHandle initial = default;
        GraphicsGame game = new(harness, probe)
        {
            OnInitialize = context =>
            {
                initial = context.Swapchain;
                harness.Backend.Script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, 3);
                return Result.Success;
            },
        };

        (HostRunResult result, _) = harness.Execute(game, harness.Options(o => o with { FrameLimit = 2, Graphics = new GraphicsSettings { Validation = true, PresentMode = PresentMode.Mailbox } }));

        // The cancelled recreation didn't end the run: it paused.
        Assert.Equal(2, paused);
        if (restoreFails)
        {
            // A recreation on restore that fails is fatal, before any frame begins.
            Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
            Assert.Equal(new HostFailure(HostStep.Running, error), result.Failure);
            Assert.Equal(1, result.FramesRun);
            Assert.True(harness.Context!.Swapchain.IsNull);
            return;
        }

        // The swapchain was created again once the window was restored, after the last paused iteration and before the
        // next frame began, with the same options.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(2, result.FramesRun);
        Assert.Equal([(0L, AcquireStatus.SurfaceLost), (1L, AcquireStatus.Acquired)], probe.Targets.Select(t => (t.Frame, t.Target.Status)));
        Assert.NotEqual(initial, harness.Context!.Swapchain);
        Assert.False(harness.Context.Swapchain.IsNull);
        Assert.Equal(PresentMode.Mailbox, presentMode);
        int frame1 = harness.Journal.LastIndexOf("begin p", harness.Journal.LastIndexOf("record p"));
        int lastPaused = harness.Journal.LastIndexOf("end p", frame1);
        Assert.Equal("backend CreateSwapchain", harness.Journal[frame1 - 1]);
        Assert.InRange(harness.Journal.IndexOf("backend CreateSwapchain", lastPaused), lastPaused + 1, frame1 - 1);
    }

    // Minimises the main window and adds an Update system that journals its runs.
    private static Result MinimiseWithSystem(GraphicsHarness harness, EngineContext context, Minimise how)
    {
        context.World.Schedules[ScheduleLabel.Update].Add(new JournalSystem(harness.Journal, "update", journalRuns: true), new SystemOptions { Name = "update" });
        MinimiseWindow(harness.Platform!.Windows[0], how);
        return Result.Success;
    }

    private static void MinimiseWindow(FakePlatformWindow window, Minimise how)
    {
        WindowSize pixels = window.PixelSize;
        switch (how)
        {
            case Minimise.State:
                window.ChangeState(WindowState.Visible | WindowState.Minimized);
                break;
            case Minimise.ZeroWidth:
                window.ChangePixelSize(pixels with { Width = 0 });
                break;
            default:
                window.ChangePixelSize(pixels with { Height = 0 });
                break;
        }
    }

    private static void Restore(FakePlatformWindow window, Minimise how)
    {
        if (how == Minimise.State)
        {
            window.ChangeState(WindowState.Visible);
            return;
        }

        window.ChangePixelSize(window.Options.ContentSize);
    }
}
