using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Tests.Allocation;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;
using Xunit;

namespace BrutalEngine.Runtime.Tests.OverlayModule;

/// <summary>
/// The host's debug overlay module (docs/design/runtime.md section 9, docs/design/debug-overlay.md section 6): when it is
/// installed, its order among the modules, its start and stop, and what it passes the overlay each frame.
/// </summary>
public sealed class OverlayModuleTests
{
    [Theory]
    [InlineData("on")]
    [InlineData("NoSurface")]
    [InlineData("switch off")]
    [InlineData("option off")]
    public void Installed_OnlyInDevelopmentBuildsWithGraphics(string run)
    {
        using OverlayRig rig = new() { RealOverlay = true, DevelopmentBuild = run != "switch off" };
        OverlayGame game = new();

        HostRunResult result = rig.Run(game, rig.Options(o => o with
        {
            FrameLimit = 3,
            Headless = run == "NoSurface" ? HeadlessMode.NoSurface : HeadlessMode.None,
            DebugOverlay = run != "option off",
        }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        bool installed = run == "on";
        Assert.Equal(installed ? [new ModuleStatus("DebugOverlay", ModuleState.Started, null)] : [], game.Statuses);

        // The device measures pass times only for the overlay; NoSurface has no device.
        GraphicsFeatures? optional = run == "NoSurface" ? null : rig.Device.Request.OptionalFeatures;
        Assert.Equal(run == "NoSurface" ? null : installed ? GraphicsFeatures.TimestampQueries : GraphicsFeatures.None, optional);
    }

    [Fact]
    public void StartsFirst_RecordsLast()
    {
        using OverlayRig rig = new();
        OverlayGame game = new(new OverlayProbe(rig.Journal));

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 2 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(["DebugOverlay", "probe"], game.Statuses.Select(s => s.Name));
        string[] frame = ["overlay begin", "probe begin Running", "overlay layout", "probe prepare Running", "probe record Running", "overlay record", "probe end Running"];
        Assert.Equal([.. frame, .. frame, "overlay close, device live, window live"], rig.Journal);
    }

    [Fact]
    public void Start_CreatesOverlay_StopDisposesBeforeDevice()
    {
        using OverlayRig rig = new();
        OverlayGame game = new();

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 1 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        EngineContext context = game.Context!;
        OverlayOptions options = rig.Overlay.Options;
        Assert.Same(context.Graphics, options.Device);
        Assert.Same(context.Platform, options.Platform);
        Assert.Same(context.Window, options.Window);
        Assert.Same(context.Logger, options.Logger);
        Assert.Same(rig.LogTail, options.LogTail);
        Assert.Equal(1, rig.Overlay.Closes);
        Assert.Equal("overlay close, device live, window live", rig.Journal[^1]);
        Assert.Equal(FakeBackendOperation.Dispose, rig.Device.Calls[^1].Operation);
    }

    [Fact]
    public void Splash_MakesNoOverlayCall()
    {
        using OverlayRig rig = new();
        OverlayGame game = new(new OverlayProbe(rig.Journal));

        // 7 ms per frame: the 2 s logo takes about 290 frames, so 330 frames run splash frames, then game frames.
        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 330, Splash = new SplashOptions() }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        int firstRunning = rig.Journal.IndexOf("probe begin Running");
        Assert.True(rig.Journal.IndexOf("probe begin Splash") is >= 0 and < 1, string.Join("\n", rig.Journal.Take(5)));
        Assert.True(firstRunning > 0);
        Assert.Equal(firstRunning - 1, rig.Journal.IndexOf("overlay begin"));
        Assert.Equal(rig.Journal.Count(e => e == "probe begin Running"), rig.Journal.Count(e => e == "overlay begin"));
        Assert.Equal(rig.Journal.Count(e => e == "probe record Running"), rig.Journal.Count(e => e == "overlay record"));
    }

    [Fact]
    public void Minimised_BatchesReachOverlayWithoutLayout()
    {
        using OverlayRig rig = new();
        int paused = 0;
        OverlayProbe probe = new(rig.Journal)
        {
            // Frame 0 minimises the window; the third paused iteration restores it (and a tenth would end the run).
            OnBegin = frame =>
            {
                if (frame.Timing == default && frame.FrameNumber > 0 && ++paused >= 3)
                {
                    rig.Platform!.Windows[0].ChangeState(WindowState.Visible);
                    if (paused == 10)
                    {
                        frame.Engine.RequestExit();
                    }
                }
            },
            OnEnd = frame =>
            {
                if (frame.FrameNumber == 0 && frame.Timing != default)
                {
                    rig.Platform!.Windows[0].ChangeState(WindowState.Visible | WindowState.Minimized);
                }
            },
        };

        HostRunResult result = rig.Run(new OverlayGame(probe), rig.Options(o => o with { FrameLimit = 2 }));

        // Frame 0, three paused iterations (each pumped batch, with a zero delta and no layout or record), then frame 1.
        Assert.Equal((HostExitCode.Success, 3, 2L), (result.ExitCode, paused, result.FramesRun));
        string[] frame = ["overlay begin", "probe begin Running", "overlay layout", "probe prepare Running", "probe record Running", "overlay record", "probe end Running"];
        string[] pause = ["overlay begin", "probe begin Running", "probe end Running"];
        Assert.Equal([.. frame, .. pause, .. pause, .. pause, .. frame, "overlay close, device live, window live"], rig.Journal);
        Assert.Equal([TimeSpan.FromMilliseconds(7), TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMilliseconds(7)], rig.Overlay.Inputs.Select(i => i.Delta));
        Assert.Contains(PlatformEventKind.WindowMinimized, rig.Overlay.Inputs[1].Kinds);
    }

    public static TheoryData<int> FramesInFlight() => [1, 2, 3];

    [Theory]
    [MemberData(nameof(FramesInFlight))]
    public void Frames_PassEventsTimingsAndPasses(int framesInFlight)
    {
        using OverlayRig rig = new() { SetupOverlay = overlay => overlay.CaptureValue = new OverlayCapture(true, false, true) };
        rig.EnableTimestamps();
        DebugLabel[] labels = [];
        List<(PlatformEventKind[] Kinds, TimeSpan Delta, long Spiral, OverlayCapture Capture)> seen = [];
        OverlayProbe probe = new(rig.Journal)
        {
            OnBegin = frame =>
            {
                Assert.True(frame.Engine.Modules.TryGet(out DebugOverlayModule? module));
                seen.Add(([.. frame.Engine.Platform.Events.Events.ToArray().Select(e => e.Kind)], frame.Timing.Delta, frame.Engine.FrameClock.SpiralCount, module.Capture));
            },
            OnRecord = (_, commands, _) =>
            {
                commands.BeginComputePass(labels[0]).End();
                commands.BeginComputePass().End();
                commands.BeginComputePass(labels[1]).End();
            },
            OnEnd = frame =>
            {
                // The GPU finishes only the oldest frame in flight; frame 1 pumps a key, frame 3 runs past MaxFrameDelta.
                rig.Device.CompleteFrame((int)(frame.Engine.Graphics!.FrameNumber % framesInFlight));
                if (frame.FrameNumber == 1)
                {
                    rig.Platform!.Enqueue(PlatformEvent.CreateKey(new PlatformEventHeader(PlatformEventKind.KeyDown, frame.Engine.Window!.Id, 1), new KeyEventData(Scancode.A, new Keycode('a'), KeyModifiers.None, false)));
                }

                if (frame.FrameNumber == 3)
                {
                    rig.Platform!.Clock.Advance(TimeSpan.FromSeconds(1));
                }
            },
        };
        OverlayGame game = new(probe)
        {
            OnInitialize = context =>
            {
                labels = [context.Graphics!.CreateDebugLabel("Sprites"), context.Graphics.CreateDebugLabel("Lights")];
                return Result.Success;
            },
        };

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 6, Graphics = new GraphicsSettings { FramesInFlight = framesInFlight } }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        FakeOverlay overlay = rig.Overlay;
        Assert.Equal(seen.Select(s => (s.Kinds, s.Delta)), overlay.Inputs, (a, b) => a.Kinds.SequenceEqual(b.Kinds) && a.Delta == b.Delta);
        Assert.Equal([PlatformEventKind.KeyDown], overlay.Inputs[2].Kinds);
        Assert.Equal(TimeSpan.FromMilliseconds(7), overlay.Inputs[0].Delta);
        Assert.All(seen, s => Assert.Equal(new OverlayCapture(true, false, true), s.Capture));
        Assert.Equal([0, 0, 0, 0, 1, 1], overlay.Layouts.Select(l => l.SpiralCount));
        Assert.Equal(seen.Select(s => s.Spiral), overlay.Layouts.Select(l => l.SpiralCount));

        // Frame N lays out frame N - framesInFlight's passes, the only finished one still in its slot (frame 0 is never
        // read, its number meaning none).
        Assert.All(overlay.Layouts, l => Assert.True(l.GpuAvailable));
        Assert.Equal(Enumerable.Range(0, 6).Select(f => Math.Max(0L, f - framesInFlight)), overlay.Layouts.Select(l => l.GpuFrame));
        Assert.All(overlay.Layouts.Take(framesInFlight + 1), l => Assert.Empty(l.Passes));
        for (int frame = framesInFlight + 1; frame < 6; frame++)
        {
            double ms = OverlayRig.PassMilliseconds(frame - framesInFlight);
            Assert.Equal([new PassTiming(0, labels[0], ms), new PassTiming(2, labels[1], ms)], overlay.Layouts[frame].Passes);
        }
    }

    [Fact]
    public void LastGoodFrame_KeptWhenNoFrameIsReady()
    {
        using OverlayRig rig = new();
        rig.EnableTimestamps();
        DebugLabel label = default;
        OverlayProbe probe = new(rig.Journal)
        {
            OnRecord = (_, commands, _) => commands.BeginComputePass(label).End(),

            // Only frames 0 to 2 finish before the device waits for them.
            OnEnd = frame =>
            {
                if (frame.FrameNumber <= 2)
                {
                    rig.Device.CompleteFrame((int)(frame.FrameNumber % 2));
                }
            },
        };
        OverlayGame game = new(probe)
        {
            OnInitialize = context =>
            {
                label = context.Graphics!.CreateDebugLabel("Sprites");
                return Result.Success;
            },
        };

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 7 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(7, rig.Overlay.Layouts.Count);
        Assert.All(rig.Overlay.Layouts.Skip(3), l => Assert.Equal(2L, l.GpuFrame));
        Assert.All(rig.Overlay.Layouts.Skip(3), l => Assert.Equal([new PassTiming(0, label, OverlayRig.PassMilliseconds(2))], l.Passes));
    }

    [Fact]
    public void NoTimestampQueries_ReportsGpuTimingUnavailable()
    {
        using OverlayRig rig = new();
        OverlayGame game = new(new OverlayProbe(rig.Journal) { OnEnd = frame => rig.Device.CompleteFrame((int)(frame.FrameNumber % 2)) });

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 4 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(4, rig.Overlay.Layouts.Count);
        Assert.All(rig.Overlay.Layouts, l => Assert.Equal((false, 0L, 0), (l.GpuAvailable, l.GpuFrame, l.Passes.Length)));
        Assert.DoesNotContain(rig.Device.Calls, c => c.Operation == FakeBackendOperation.TryReadTimestamps);
    }

    [Fact]
    public void FixedUpdateRuns_EqualSteps()
    {
        using OverlayRig rig = new();
        List<int> steps = [];
        OverlayGame game = new(new OverlayProbe(rig.Journal) { OnBegin = frame => steps.Add(frame.Timing.Steps) })
        {
            OnInitialize = context =>
            {
                rig.Platform!.PumpAdvance = TimeSpan.FromMilliseconds(40); // 2.4 steps at 60 per second: 2 or 3 a frame
                context.World.Schedules[ScheduleLabel.FixedUpdate].Add(new MotionSystem(), new SystemOptions { Name = "Physics" });
                context.World.Schedules[ScheduleLabel.Update].Add(new MotionSystem(), new SystemOptions { Name = "Move" });
                context.World.Schedules[ScheduleLabel.Update].Add(new MotionSystem(), new SystemOptions { Name = "Aim", After = ["Move"] });
                return Result.Success;
            },
        };

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 6 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        List<LayoutCall> layouts = rig.Overlay.Layouts;
        Assert.Equal(steps, layouts.Select(l => l.FixedSteps));
        Assert.Equal(steps, layouts.Select(l => l.Schedules[0].Runs));
        Assert.Contains(2, steps);
        Assert.Contains(3, steps);
        LayoutCall last = layouts[^1];
        Assert.Equal(["FixedUpdate", "Update", "PostUpdate"], last.Schedules.Select(s => s.Name));
        Assert.Equal([1, 1], last.Schedules.Skip(1).Select(s => s.Runs));
        Assert.Equal(["Physics"], last.Schedules[0].Systems);
        Assert.Equal(["Move", "Aim"], last.Schedules[1].Systems);
        Assert.Equal([Schedule.TransformSyncPointName, TransformSystem.SystemName], last.Schedules[2].Systems);
    }

    [Fact]
    public void SystemAdded_GrowsBuffersOnNonSteadyFrame()
    {
        // Warm the path once, then measure: the second run's counted frames must allocate nothing.
        _ = RunWithLateSystem();
        (HostRunResult result, string[] fixedNames) = RunWithLateSystem();

        // Frame 0 (the first of its phase), 5 (the probe added a system), 6 (the overlay grew FixedUpdate's buffer: the
        // schedule didn't run, so the host didn't mark it) and 7 (FixedUpdate rebuilt) aren't steady.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(10 - 4, result.SteadyStateFrames);
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
        Assert.Equal(["Late"], fixedNames);
    }

    [Theory]
    [InlineData(AcquireStatus.Acquired)]
    [InlineData(AcquireStatus.Recreated)]
    [InlineData(AcquireStatus.Minimised)]
    [InlineData(AcquireStatus.Skipped)]
    [InlineData(AcquireStatus.SurfaceLost)]
    [InlineData(AcquireStatus.DeviceLost)]
    public void Record_OnlyForAcquiredOrRecreated(AcquireStatus status)
    {
        using OverlayRig rig = new();
        List<RenderTarget> targets = [];
        OverlayProbe probe = new(rig.Journal)
        {
            OnRecord = (_, _, target) => targets.Add(target),
            OnEnd = frame =>
            {
                if (frame.FrameNumber == 0)
                {
                    ScriptAcquire(rig.Backend.Script, status);
                }
            },
        };

        HostRunResult result = rig.Run(new OverlayGame(probe), rig.Options(o => o with { FrameLimit = 2 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(status, targets[1].Status);
        IEnumerable<RenderTarget> drawn = targets.Where(t => t.Status is AcquireStatus.Acquired or AcquireStatus.Recreated);
        Assert.Equal(drawn.Select(t => new OverlayTarget(t.Image.View, t.Image.Width, t.Image.Height, t.Image.Format)), rig.Overlay.Targets);
        Assert.Equal(status is AcquireStatus.Acquired or AcquireStatus.Recreated ? 2 : 1, rig.Overlay.Targets.Count);
    }

    [Fact]
    public void CreatedResources_MarksFrameNonSteady()
    {
        HostRunResult plain = RunRecording(null);
        HostRunResult created = RunRecording(index => index == 3 ? new OverlayRecordStats { TexturesCreated = 1 } : new OverlayRecordStats());

        Assert.Equal((HostExitCode.Success, 7L), (plain.ExitCode, plain.SteadyStateFrames));
        Assert.Equal((HostExitCode.Success, 6L), (created.ExitCode, created.SteadyStateFrames));
    }

    [Fact]
    public void RecordFailure_LogsOncePerKind()
    {
        EngineError[] errors = [new(ErrorKind.Unavailable, "first"), new(ErrorKind.Unavailable, "second"), new(ErrorKind.OutOfMemory, "third")];
        using OverlayRig rig = new() { SetupOverlay = overlay => overlay.RecordResult = index => index is >= 1 and <= 3 ? errors[index - 1] : new OverlayRecordStats() };

        HostRunResult result = rig.Run(new OverlayGame(), rig.Options(o => o with { FrameLimit = 6 }));

        Assert.Equal((HostExitCode.Success, 6L), (result.ExitCode, result.FramesRun));
        Assert.Equal(6, rig.Overlay.Targets.Count);
        List<string> warnings = rig.LogLines("Warning", "DebugOverlay");
        Assert.Equal(2, warnings.Count);
        Assert.Contains("Unavailable: first", warnings[0], StringComparison.Ordinal);
        Assert.Contains("OutOfMemory: third", warnings[1], StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(FramesInFlight))]
    public void SteadyFrames_DoNotAllocate(int framesInFlight)
    {
        _ = RunRealOverlay(40, framesInFlight);
        HostRunResult result = RunRealOverlay(1000, framesInFlight);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
        Assert.InRange(result.SteadyStateFrames, 990, 999);
    }

    // Hidden until frame 6, so no frame the overlay marks coincides with the device's first frames, in which every slot's
    // labelled-pass list grows past its first 8 entries.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void SteadyFrames_OverlayShownLater_DoNotAllocate(int framesInFlight)
    {
        _ = RunRealOverlay(40, framesInFlight, showAfter: 5);
        HostRunResult result = RunRealOverlay(1000, framesInFlight, showAfter: 5);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
        Assert.InRange(result.SteadyStateFrames, 990, 999);
    }

    [Fact]
    public void StartFailure_DegradesAndExitsZero()
    {
        using OverlayRig rig = new() { RealOverlay = true };
        EngineError error = new(ErrorKind.OutOfMemory, "No room for the shader.");
        rig.Backend.Script.FailNext(FakeBackendOperation.CreateShaderModule, error);
        OverlayGame game = new();

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 3 }));

        Assert.Equal((HostExitCode.Success, 3L), (result.ExitCode, result.FramesRun));
        ModuleStatus status = Assert.Single(game.Statuses);
        Assert.Equal(("DebugOverlay", ModuleState.Degraded), (status.Name, status.State));
        Assert.Equal(error.Message, status.Error?.Message);
        Assert.Equal(HostStep.Modules, Assert.Single(result.Degradations).Step);
        // The one warning besides the splash's (turned off here) is the registry's.
        string warning = Assert.Single(rig.LogLines("Warning", "Runtime"), line => !line.StartsWith("The splash is turned off", StringComparison.Ordinal));
        Assert.Contains("'DebugOverlay'", warning, StringComparison.Ordinal);
        Assert.Empty(rig.LogLines("Warning", "DebugOverlay"));
    }

    [Fact]
    public void MoreThan64Passes_PassesFirst64AndLogsOnce()
    {
        using OverlayRig rig = new();
        rig.EnableTimestamps();
        DebugLabel[] labels = [];
        OverlayProbe probe = new(rig.Journal)
        {
            OnRecord = (_, commands, _) =>
            {
                foreach (DebugLabel label in labels)
                {
                    commands.BeginComputePass(label).End();
                }
            },
            OnEnd = frame => rig.Device.CompleteFrame((int)(frame.FrameNumber % 2)),
        };
        OverlayGame game = new(probe)
        {
            OnInitialize = context =>
            {
                labels = [.. Enumerable.Range(0, 65).Select(i => context.Graphics!.CreateDebugLabel("Pass" + i))];
                return Result.Success;
            },
        };

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 5 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        LayoutCall last = rig.Overlay.Layouts[^1];
        Assert.Equal(3, last.GpuFrame);
        Assert.Equal(labels.Take(64), last.Passes.Select(p => p.Label));
        Assert.Equal(Enumerable.Range(0, 64), last.Passes.Select(p => p.PassIndex));
        string line = Assert.Single(rig.LogLines("Information", "DebugOverlay"));
        Assert.Contains("first 64", line, StringComparison.Ordinal);
    }

    // Frames 0 to 9 with no fixed step at frame 6: the probe adds a FixedUpdate system at frame 5's end (marking it, as
    // load-time work) and stops the clock for frame 6; quiet fakes and no recorded backend calls allocate nothing.
    private static (HostRunResult Result, string[] FixedNames) RunWithLateSystem()
    {
        using OverlayRig rig = new() { SetupOverlay = overlay => overlay.Quiet = true };
        rig.Backend.Script.RecordCalls = false;
        OverlayProbe probe = new(rig.Journal)
        {
            Quiet = true,
            OnEnd = frame =>
            {
                if (frame.FrameNumber == 5)
                {
                    frame.Engine.World.Schedules[ScheduleLabel.FixedUpdate].Add(new MotionSystem(), new SystemOptions { Name = "Late" });
                    frame.Engine.MarkFrameNonSteady();
                    rig.Platform!.PumpAdvance = TimeSpan.Zero;
                }
                else if (frame.FrameNumber == 6)
                {
                    rig.Platform!.PumpAdvance = TimeSpan.FromMilliseconds(20);
                }
            },
        };

        HostRunResult result = rig.Run(new OverlayGame(probe), rig.Options(o => o with { FrameLimit = 10 }));
        return (result, rig.Overlay.LastFixedNames);
    }

    // Eight frames whose overlay records give the results.
    private static HostRunResult RunRecording(Func<int, Result<OverlayRecordStats>>? results)
    {
        using OverlayRig rig = new() { SetupOverlay = overlay => overlay.RecordResult = results };
        return rig.Run(new OverlayGame(), rig.Options(o => o with { FrameLimit = 8 }));
    }

    // The real overlay, shown by its toggle key in frame 1, or pressed at the end of frame showAfter, over a device that
    // times ten labelled passes a frame (more than its first tick buffer holds) and finishes each frame as it is
    // submitted; no recorded backend calls.
    private static HostRunResult RunRealOverlay(int frames, int framesInFlight, long showAfter = -1)
    {
        using OverlayRig rig = new() { RealOverlay = true };
        rig.EnableTimestamps();
        rig.Backend.Script.RecordCalls = false;
        DebugLabel[] labels = [];
        OverlayProbe probe = new(rig.Journal)
        {
            Quiet = true,
            OnRecord = (_, commands, _) =>
            {
                foreach (DebugLabel label in labels)
                {
                    commands.BeginComputePass(label).End();
                }
            },
            OnEnd = frame =>
            {
                rig.Device.CompleteFrame((int)(frame.FrameNumber % framesInFlight));
                if (frame.FrameNumber == showAfter)
                {
                    PressToggle(rig.Platform!, frame.Engine.Window!.Id);
                }
            },
        };
        OverlayGame game = new(probe)
        {
            OnInitialize = context =>
            {
                labels = [.. Enumerable.Range(0, 10).Select(i => context.Graphics!.CreateDebugLabel("Pass" + i))];
                if (showAfter < 0)
                {
                    PressToggle(rig.Platform!, context.Window!.Id);
                }

                return Result.Success;
            },
        };

        return rig.Run(game, rig.Options(o => o with { FrameLimit = frames, Graphics = new GraphicsSettings { FramesInFlight = framesInFlight } }));
    }

    // Queues a press of the overlay's toggle key for the window.
    private static void PressToggle(FakePlatform platform, WindowId window) =>
        platform.Enqueue(PlatformEvent.CreateKey(new PlatformEventHeader(PlatformEventKind.KeyDown, window, 1), new KeyEventData(Scancode.Grave, new Keycode('`'), KeyModifiers.None, false)));

    // Makes the next acquire give the status (as RenderPathTests scripts it), or report a lost device.
    private static void ScriptAcquire(FakeBackendScript script, AcquireStatus status)
    {
        switch (status)
        {
            case AcquireStatus.Acquired:
                return;
            case AcquireStatus.SurfaceLost:
                script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, 3);
                return;
            case AcquireStatus.DeviceLost:
                script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.DeviceLost, -4);
                return;
            default:
                script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.OutOfDate, 2);
                if (status != AcquireStatus.Recreated)
                {
                    script.FailNext(FakeBackendOperation.CreateSwapchain, new EngineError(status == AcquireStatus.Minimised ? ErrorKind.Cancelled : ErrorKind.Native, "Recreation failed.", 1));
                }

                return;
        }
    }
}
