using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>
/// The splash phase of the frame loop (docs/design/runtime.md sections 4 and 5) through the headless host and the fake
/// graphics backend: what splash frames run, their timing on presented frames, skipping, turning it off, set-up failures
/// and the exit line.
/// </summary>
public sealed class SplashPhaseTests
{
    private const int First = SplashRig.DefaultFirstRunning;

    // The BRUTAL logo's draw in the 1280x720 window: unscaled and centred.
    private static readonly float[] _brutalDraw = [284f, 276f, 712f, 168f, 1280f, 720f];

    [Fact]
    public void SplashFirst_NoGameWork()
    {
        using SplashRig rig = new();

        HostRunResult result = rig.Run(50);

        // Every frame is a splash frame with only BeginFrame and EndFrame: no schedule system, no Extract, Prepare or
        // Record, no initialisation; each draws the BRUTAL logo. Success also means the leak check found the splash's
        // objects disposed at teardown, after a run that ended during the splash.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(50, result.FramesRun);
        Assert.All(rig.Begun, frame => Assert.Equal(HostPhase.Splash, frame.Phase));
        Assert.Equal(Enumerable.Range(0, 50).SelectMany(i => new[] { $"{i} begin", $"{i} end" }), rig.Journal);
        Assert.Equal(50, rig.Drawn().Count());
        Assert.All(rig.Drawn(), push => Assert.Equal(_brutalDraw, push));
    }

    [Fact]
    public void Initialize_AfterSplash_Once()
    {
        using SplashRig rig = new();

        HostRunResult result = rig.Run(First + 2);

        // Initialise once, between the last splash frame's end and the first Running frame's begin, then the schedules
        // build; from then on every frame runs the game's work and draws no splash.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(First, rig.FirstRunning);
        Assert.Single(rig.Journal, entry => entry == "initialize");
        int initialize = rig.Journal.IndexOf("initialize");
        Assert.Equal($"{First - 1} end", rig.Journal[initialize - 1]);
        Assert.Equal(
            ["initialize", "build update", $"{First} begin", "update", $"{First} extract", $"{First} prepare", $"{First} record", $"{First} end"],
            rig.Journal.Skip(initialize).Take(8));
        Assert.Equal("shutdown", rig.Journal[^1]);
        Assert.All(rig.Drawn().Skip(First), Assert.Empty);
        Assert.Equal(First + 2, rig.Drawn().Count());
    }

    [Fact]
    public void Clock_RebasedBeforeRunning()
    {
        using SplashRig rig = new();
        rig.OnInitialize = _ =>
        {
            rig.Host.Time.Advance(TimeSpan.FromSeconds(5)); // a slow initialisation
            return Result.Success;
        };

        _ = rig.Run(First + 2);

        // The frame clock is rebased after Initialize: its time isn't simulated (unrebased, the first Running frame
        // would clamp 5 s to MaxFrameDelta), and the next frame measures its own 10 ms.
        Assert.Equal(new FrameTiming(0, 0f, TimeSpan.Zero, false), rig.Begun[First].Timing);
        Assert.Equal(TimeSpan.FromMilliseconds(10), rig.Begun[First + 1].Timing.Delta);
    }

    // Frame 50 of the BRUTAL logo is scripted. A frame that doesn't present credits nothing, and the present after it
    // credits 0, so the logo needs two more frames; Recreated presents and costs nothing.
    [Theory]
    [InlineData("acquired", First)]
    [InlineData("recreated", First)]
    [InlineData("skipped", First + 2)]
    [InlineData("minimised", First + 2)]
    [InlineData("surface lost", First + 2)]
    [InlineData("acquire device lost", First + 2)]
    [InlineData("submit failed", First + 2)]
    public void OnlyPresentedFramesCredit(string outcome, int firstRunning)
    {
        using SplashRig rig = new();
        rig.OnBegin = frame =>
        {
            if (frame.FrameNumber == 50)
            {
                Script(rig.Script, outcome);
            }
        };

        HostRunResult result = rig.Run(First + 4);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(firstRunning, rig.FirstRunning);
    }

    [Fact]
    public void MinimisedWait_CreditsNothing()
    {
        // Minimised after frame 50 for one wait of 1 s: frame 51's present credits 0, not the wait, so the logo needs one
        // more frame.
        using SplashRig rig = new();
        rig.OnEnd = frame => SetMinimised(rig, frame.FrameNumber == 50);
        rig.OnBegin = frame => SetMinimised(rig, false);

        _ = rig.Run(First + 2);

        Assert.Equal(First + 1, rig.FirstRunning);
        Assert.Equal(2, rig.Begun.Count(frame => frame.FrameNumber == 51)); // the minimised iteration, then frame 51
    }

    [Fact]
    public void Offscreen_Counts120()
    {
        // An hour a frame: timed windowed, each logo would end at its second present. Offscreen counts presented frames:
        // 120 for the BRUTAL logo at the default, then 30 for a 0.5 s game logo.
        using SplashRig rig = new(
            options => options with { Splash = new SplashOptions { GameLogos = [SplashRig.Logo(40, 20)], GameLogoDuration = TimeSpan.FromSeconds(0.5) } },
            headless: HeadlessMode.Offscreen,
            frameTime: TimeSpan.FromHours(1));

        HostRunResult result = rig.Run(160);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(150, rig.FirstRunning);
        float[][] drawn = [.. rig.Drawn()];
        Assert.Equal(_brutalDraw, drawn[119]);
        Assert.Equal([620f, 350f, 40f, 20f, 1280f, 720f], drawn[120]);
        Assert.Equal([620f, 350f, 40f, 20f, 1280f, 720f], drawn[149]);
    }

    // A 3 s BRUTAL logo: 300 frames of credit, so frame 301 is the first Running frame unless input ends it. An event
    // queued in frame N reaches frame N + 1's pump, when N frames of 10 ms are credited.
    [Theory]
    [InlineData(PlatformEventKind.KeyDown, 0)]
    [InlineData(PlatformEventKind.KeyDown, 199)]
    [InlineData(PlatformEventKind.MouseButtonDown, 199)]
    public void Input_BeforeFloor_Ignored(PlatformEventKind kind, int frame)
    {
        using SplashRig rig = LongLogo(kind, frame);

        _ = rig.Run(305);

        Assert.Equal(301, rig.FirstRunning);
    }

    [Theory]
    [InlineData(PlatformEventKind.KeyDown, 200, 201)]
    [InlineData(PlatformEventKind.MouseButtonDown, 200, 201)]
    [InlineData(PlatformEventKind.KeyDown, 250, 251)]
    [InlineData(PlatformEventKind.KeyUp, 200, 301)]
    [InlineData(PlatformEventKind.MouseButtonUp, 200, 301)]
    public void Input_AfterFloor_Skips(PlatformEventKind kind, int frame, int firstRunning)
    {
        using SplashRig rig = LongLogo(kind, frame);

        _ = rig.Run(305);

        // Only a key press or a mouse button press ends the logo, at once: the frame its pump hands out runs the game.
        Assert.Equal(firstRunning, rig.FirstRunning);
    }

    [Fact]
    public void SkipPress_ReachesFirstRunningFrame()
    {
        // The press queued in frame 200 ends the only logo at frame 201's pump, and that pump's batch is the one the
        // game's first Running frame sees: the press isn't consumed by the splash.
        using SplashRig rig = new();
        List<string> presses = [];
        rig.OnBegin = begun =>
        {
            if (begun.FrameNumber == 200)
            {
                rig.Enqueue(PlatformEventKind.KeyDown);
            }

            foreach (PlatformEvent platformEvent in begun.Engine.Platform.Events.Events)
            {
                if (platformEvent.Kind == PlatformEventKind.KeyDown)
                {
                    presses.Add($"{begun.FrameNumber} {begun.Phase}");
                }
            }
        };

        _ = rig.Run(First + 2);

        Assert.Equal(First, rig.FirstRunning);
        Assert.Equal([$"{First} Running"], presses);
    }

    // Offscreen, a 3 s BRUTAL logo lasts 180 presented frames, so frame 180 is the first Running frame unless input ends
    // it. Each present credits one frame: an event queued in frame N reaches frame N + 1's pump with N + 1 credited, and
    // the floor is 120 frames.
    [Theory]
    [InlineData(PlatformEventKind.KeyDown, 0)]
    [InlineData(PlatformEventKind.KeyDown, 118)]
    [InlineData(PlatformEventKind.MouseButtonDown, 118)]
    public void Offscreen_InputBeforeFloor_Ignored(PlatformEventKind kind, int frame)
    {
        using SplashRig rig = LongLogo(kind, frame, HeadlessMode.Offscreen);

        _ = rig.Run(185);

        Assert.Equal(180, rig.FirstRunning);
    }

    [Theory]
    [InlineData(PlatformEventKind.KeyDown, 119, 120)]
    [InlineData(PlatformEventKind.MouseButtonDown, 119, 120)]
    [InlineData(PlatformEventKind.KeyDown, 150, 151)]
    [InlineData(PlatformEventKind.KeyUp, 119, 180)]
    public void Offscreen_InputAfterFloor_Skips(PlatformEventKind kind, int frame, int firstRunning)
    {
        using SplashRig rig = LongLogo(kind, frame, HeadlessMode.Offscreen);

        _ = rig.Run(185);

        Assert.Equal(firstRunning, rig.FirstRunning);
    }

    // A 0.5 s game logo follows the BRUTAL logo from frame 201: 50 frames of credit, so frame 252 is the first Running
    // frame unless input ends it.
    [Theory]
    [InlineData(-1, 252)]
    [InlineData(201, 202)]
    [InlineData(205, 206)]
    public void GameLogo_InputSkips(int frame, int firstRunning)
    {
        using SplashRig rig = new(options => options with
        {
            Splash = new SplashOptions { GameLogos = [SplashRig.Logo(40, 20)], GameLogoDuration = TimeSpan.FromSeconds(0.5) },
        });
        rig.OnBegin = begun =>
        {
            if (begun.FrameNumber == frame)
            {
                rig.Enqueue(PlatformEventKind.KeyDown);
            }
        };

        _ = rig.Run(260);

        Assert.Equal(firstRunning, rig.FirstRunning);
        float[][] drawn = [.. rig.Drawn()];
        Assert.Equal(_brutalDraw, drawn[First - 1]);
        Assert.All(drawn[First..firstRunning], push => Assert.Equal([620f, 350f, 40f, 20f, 1280f, 720f], push));
        Assert.Empty(drawn[firstRunning]);
    }

    [Fact]
    public void Disabled_WarnsLicence()
    {
        using SplashRig rig = new(options => options with { Splash = new SplashOptions { Enabled = false } });

        HostRunResult result = rig.Run(3);

        // One warning naming the licence; the game initialises before the first frame, which runs it; no splash draws.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        (LogLevel Level, string Category, string Message) warning = Assert.Single(rig.Sink.Entries, entry => entry.Message.Contains("LICENSE 2.2", StringComparison.Ordinal));
        Assert.Equal((LogLevel.Warning, "Runtime"), (warning.Level, warning.Category));
        Assert.Contains("BRUTAL LICENSE 2.2", warning.Message, StringComparison.Ordinal);
        Assert.Equal(["initialize", "build update", "0 begin"], rig.Journal.Take(3));
        Assert.Equal(0, rig.FirstRunning);
        Assert.Equal(3, rig.Drawn().Count());
        Assert.All(rig.Drawn(), Assert.Empty);
        Assert.DoesNotContain(rig.Sink.Entries, entry => entry.Message.StartsWith("splash:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoSurface_NoSplash(bool enabled)
    {
        using SplashRig rig = new(options => options with { Splash = new SplashOptions { Enabled = enabled } }, graphics: false);

        HostRunResult result = rig.Run(3);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(0, rig.FirstRunning);
        Assert.Equal("initialize", rig.Journal[0]);
        Assert.DoesNotContain(rig.Sink.Entries, entry => entry.Message.Contains("LICENSE", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Sink.Entries, entry => entry.Message.StartsWith("splash:", StringComparison.Ordinal));
    }

    [Fact]
    public void SetupFailure_Exit3()
    {
        using SplashRig rig = new();
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, new EngineError(ErrorKind.OutOfMemory, "No memory for the logo."));

        HostRunResult result = rig.Run(10);

        // Fatal at the Splash step, before any frame or initialisation; the leak check finds nothing left behind.
        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(HostStep.Splash, result.Failure!.Value.Step);
        Assert.Equal("No memory for the logo.", result.Failure.Value.Error.Message);
        Assert.Equal(0, result.FramesRun);
        Assert.Empty(rig.Journal);
        Assert.Contains("Critical Start-up failed at the Splash step: OutOfMemory: No memory for the logo.", rig.Log());
        Assert.DoesNotContain(rig.Sink.Entries, entry => entry.Message.Contains("leak check found", StringComparison.Ordinal));
    }

    [Fact]
    public void NewFormatFailure_Exit3()
    {
        // In frame 10 the swapchain comes back in another format, whose pipeline can't be created: fatal at the Splash
        // step, after that frame, before any initialisation.
        TextureFormat format = TextureFormat.Bgra8UnormSrgb;
        using SplashRig rig = new();
        rig.Script.SwapchainInfo = request => FakeBackendScript.DefaultSwapchainInfo(request) with { Format = format };
        rig.OnBegin = frame =>
        {
            if (frame.FrameNumber == 10)
            {
                format = TextureFormat.Rgba8UnormSrgb;
                rig.Script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.OutOfDate, 0);
                rig.Script.FailNext(FakeBackendOperation.CreateGraphicsPipeline, new EngineError(ErrorKind.OutOfMemory, "No memory for the pipeline."));
            }
        };

        HostRunResult result = rig.Run(20);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(HostStep.Splash, result.Failure!.Value.Step);
        Assert.Equal("No memory for the pipeline.", result.Failure.Value.Error.Message);
        Assert.Equal(11, result.FramesRun);
        Assert.DoesNotContain("initialize", rig.Journal);
        Assert.DoesNotContain(rig.Sink.Entries, entry => entry.Message.Contains("leak check found", StringComparison.Ordinal));
    }

    [Fact]
    public void InitializeFailure_AfterSplash_Exit3()
    {
        EngineError error = new(ErrorKind.NotFound, "No save directory.");
        using SplashRig rig = new();
        rig.OnInitialize = _ => Result.Failure(error);

        HostRunResult result = rig.Run(First + 4);

        // Fatal at the GameInitialize step once the splash has ended, before the phase is Running: a start-up failure. No
        // frame runs the game, the game that failed to initialise isn't shut down, and the splash's objects are disposed.
        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.GameInitialize, error), result.Failure);
        Assert.Equal(First, result.FramesRun);
        Assert.Equal(-1, rig.FirstRunning);
        Assert.Equal($"{First - 1} end", rig.Journal[^2]);
        Assert.Equal("initialize", rig.Journal[^1]);
        Assert.DoesNotContain("shutdown", rig.Journal);
        Assert.DoesNotContain(rig.Sink.Entries, entry => entry.Message.Contains("leak check found", StringComparison.Ordinal));
    }

    [Fact]
    public void RecreationFailure_DuringSplash_Exit3()
    {
        // In frame 50 the surface is lost and the host's swapchain recreation fails: a failure at the Running step, which
        // exits as a start-up failure because the game hasn't started.
        EngineError error = new(ErrorKind.Native, "No swapchain.", -3);
        using SplashRig rig = new();
        rig.OnBegin = frame =>
        {
            if (frame.FrameNumber == 50)
            {
                rig.Script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, 3);
                rig.Script.FailNext(FakeBackendOperation.CreateSwapchain, error);
            }
        };

        HostRunResult result = rig.Run(First + 4);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.Running, error), result.Failure);
        Assert.Equal(51, result.FramesRun);
        Assert.DoesNotContain("initialize", rig.Journal);
        Assert.DoesNotContain(rig.Sink.Entries, entry => entry.Message.Contains("leak check found", StringComparison.Ordinal));
    }

    [Fact]
    public void ExitLine_HasStatistics()
    {
        using SplashRig rig = new();

        _ = rig.Run(First + 4);

        // Splash frames 0 to 200 presented at 10 ms to 2.01 s; the first scene frame at 2.02 s; four scene frames.
        Assert.Contains($"Information splash: {First} frames over 2.01 s, scene: 4 frames", rig.Log());
    }

    [Fact]
    public void SplashFrames_AllocateNothing()
    {
        // Every frame after the phase's first is steady (no probe: its journal allocates). A warm-up run first: the first
        // call of each path JITs and loads types, which this test doesn't measure. Splash frames 3 to 99 allocate nothing:
        // a 100-frame run allocates exactly what a 3-frame run does. Frame 2 holds a one-time allocation of each new
        // graphics device, not of the splash: its pending-upload pool's free list grows when the logo's staging block
        // first comes back, as the frame slot that uploaded it is reused.
        using SplashRig rig = new(probe: false);
        _ = rig.Run(20);

        HostRunResult first = rig.Run(3);
        HostRunResult result = rig.Run(100);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal((2, 99), (first.SteadyStateFrames, result.SteadyStateFrames));
        Assert.Equal(first.SteadyStateAllocatedBytes, result.SteadyStateAllocatedBytes);
    }

    private static SplashRig LongLogo(PlatformEventKind kind, int frame, HeadlessMode headless = HeadlessMode.None)
    {
        SplashRig rig = new(options => options with { Splash = new SplashOptions { BrutalLogoDuration = TimeSpan.FromSeconds(3) } }, headless: headless);
        rig.OnBegin = begun =>
        {
            if (begun.FrameNumber == frame)
            {
                rig.Enqueue(kind);
            }
        };
        return rig;
    }

    private static void SetMinimised(SplashRig rig, bool minimised)
    {
        if (minimised)
        {
            rig.Host.Platform.Windows[0].ChangeState(WindowState.Visible | WindowState.Minimized);
        }
        else if ((rig.Host.Platform.Windows[0].State & WindowState.Minimized) != 0)
        {
            rig.Host.Platform.Windows[0].ChangeState(WindowState.Visible);
        }
    }

    private static void Script(FakeBackendScript script, string outcome)
    {
        // Out of date: recreated and acquired, unless the recreation fails (skipped) or is cancelled (minimised).
        if (outcome is "recreated" or "skipped" or "minimised")
        {
            script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.OutOfDate, 0);
        }

        if (outcome is "skipped" or "minimised")
        {
            script.FailNext(FakeBackendOperation.CreateSwapchain, new EngineError(outcome == "skipped" ? ErrorKind.Native : ErrorKind.Cancelled, "No swapchain."));
        }
        else if (outcome is "surface lost" or "acquire device lost")
        {
            script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, outcome == "surface lost" ? SwapchainStatus.SurfaceLost : SwapchainStatus.DeviceLost, -4);
        }
        else if (outcome == "submit failed")
        {
            script.FailNext(FakeBackendOperation.Execute, new EngineError(ErrorKind.Unavailable, "Lost.", -4));
        }
    }
}
