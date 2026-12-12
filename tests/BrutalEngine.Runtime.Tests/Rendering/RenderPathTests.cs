using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Rendering;

/// <summary>
/// The rendered frame of docs/design/runtime.md section 4, "One frame": the order of the device's frame calls and the
/// frame modules' phases, each swapchain status, the fatal failed recreation after a lost surface (unless the main window
/// is minimised: MinimisedTests), and the main window's close request.
/// </summary>
public sealed class RenderPathTests
{
    [Fact]
    public void FramePhases_InOrder()
    {
        using GraphicsHarness harness = new();

        // Registered b first: b depends on a, so a starts first and every hook runs a, then b.
        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness, new RenderProbe(harness, "b", "a"), new RenderProbe(harness, "a")), harness.Options());
        harness.SyncBackend();

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        string[] frame =
        [
            "begin a", "begin b", "backend BeginFrame", "extract a", "extract b", "prepare a", "prepare b", "backend AcquireImage",
            "record a Acquired", "record b Acquired", "backend Execute", "backend Present", "end a", "end b",
        ];
        int first = harness.Journal.IndexOf("begin a");
        Assert.Equal(frame, harness.Journal.Skip(first).Take(frame.Length));
    }

    [Fact]
    public void FramePhases_GetTheFrameAndItsCommandList()
    {
        using GraphicsHarness harness = new();
        DebugLabel label = default;
        RenderProbe probe = new(harness, "a")
        {
            // Records into the list: a default list, or one of a frame that isn't open, would throw out of the run.
            OnRecord = (commands, _) =>
            {
                commands.PushDebugGroup(label);
                commands.PopDebugGroup();
            },
        };
        GraphicsGame game = new(harness, probe)
        {
            OnInitialize = context =>
            {
                label = context.Graphics!.CreateDebugLabel("probe");
                return Result.Success;
            },
        };
        EngineOptions options = harness.Options(o => o with { FrameLimit = 2, Window = new WindowOptions { ContentSize = new WindowSize(640, 360) } });

        (HostRunResult result, _) = harness.Execute(game, options);

        // Every phase of frame N got frame N's context: its number, its timing and the run's context.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(10, probe.Frames.Count);
        foreach ((string hook, FrameContext frame) in probe.Frames)
        {
            FrameContext begun = probe.Frames.Single(entry => entry.Hook == "begin" && entry.Frame.FrameNumber == frame.FrameNumber).Frame;
            Assert.True(frame.Timing == begun.Timing, hook);
            Assert.Same(harness.Context, frame.Engine);
            Assert.Equal(HostPhase.Running, frame.Phase);
        }

        Assert.Equal([0L, 0, 0, 0, 0, 1, 1, 1, 1, 1], probe.Frames.Select(entry => entry.Frame.FrameNumber));

        // Record got each frame's acquired image: the window's size, and the images in turn.
        Assert.All(probe.Targets, entry => Assert.Equal((640, 360), (entry.Target.Image.Width, entry.Target.Image.Height)));
        Assert.NotEqual(probe.Targets[0].Target.Image.Texture, probe.Targets[1].Target.Image.Texture);
        Assert.False(probe.Targets[0].Target.Image.Texture.IsNull);
    }

    [Fact]
    public void SurfaceLost_RecreatesWithTheSameOptions()
    {
        using GraphicsHarness harness = new();
        List<string> leaked = [];
        PresentMode? presentMode = null;
        RenderProbe probe = new(harness, "a")
        {
            // At frame 1's end, the recreated swapchain is the device's one live object: its debug name and present mode.
            OnEnd = frame =>
            {
                if (frame.FrameNumber == 1)
                {
                    presentMode = frame.Engine.Graphics!.GetSwapchainInfo(frame.Engine.Swapchain).PresentMode;
                    leaked.AddRange(Assert.Throws<GpuResourceLeakException>(frame.Engine.Graphics.ThrowIfLeaks).LeakedObjects);
                }
            },
        };
        GraphicsGame game = new(harness, probe)
        {
            OnInitialize = _ =>
            {
                Script(harness.Backend.Script, AcquireStatus.SurfaceLost);
                return Result.Success;
            },
        };

        (HostRunResult result, _) = harness.Execute(game, harness.Options(o => o with { FrameLimit = 2, Graphics = new GraphicsSettings { PresentMode = PresentMode.Mailbox }, DebugOverlay = false }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(PresentMode.Mailbox, presentMode);
        Assert.Equal(["Swapchain 'Main window'"], leaked);
    }

    [Theory]
    [InlineData(AcquireStatus.Recreated, AcquireStatus.Acquired)]
    [InlineData(AcquireStatus.Minimised, AcquireStatus.Recreated)]
    [InlineData(AcquireStatus.Skipped, AcquireStatus.Recreated)]
    [InlineData(AcquireStatus.SurfaceLost, AcquireStatus.Acquired)]
    public void AcquireStatus_Handling(AcquireStatus status, AcquireStatus next)
    {
        using GraphicsHarness harness = new();
        RenderProbe probe = new(harness, "a");
        SwapchainHandle initial = default;
        GraphicsGame game = new(harness, probe)
        {
            OnInitialize = context =>
            {
                initial = context.Swapchain;
                Script(harness.Backend.Script, status);
                return Result.Success;
            },
        };

        (HostRunResult result, _) = harness.Execute(game, harness.Options(o => o with { FrameLimit = 2 }));
        harness.SyncBackend();

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(2, result.FramesRun);
        (long frame0, RenderTarget target0) = probe.Targets[0];
        (long frame1, RenderTarget target1) = probe.Targets[1];
        Assert.Equal((0, status, 1, next), (frame0, target0.Status, frame1, target1.Status));

        // Only Acquired and Recreated come with an image; every frame was submitted, with or without one.
        Assert.Equal(status == AcquireStatus.Recreated, !target0.Image.Texture.IsNull);
        Assert.False(target1.Image.Texture.IsNull);
        Assert.Equal(2, harness.Journal.Count(entry => entry == "backend Execute"));

        // A lost surface: the swapchain was destroyed and created again after the frame's submit, before its end, and the
        // context has the new one.
        if (status == AcquireStatus.SurfaceLost)
        {
            int submit = harness.Journal.IndexOf("backend Execute");
            int recreate = harness.Journal.IndexOf("backend CreateSwapchain", submit);
            Assert.InRange(recreate, submit + 1, harness.Journal.IndexOf("end a") - 1);
            Assert.NotEqual(initial, harness.Context!.Swapchain);
            Assert.False(harness.Context.Swapchain.IsNull);
        }
        else
        {
            Assert.Equal(initial, harness.Context!.Swapchain);
        }
    }

    [Theory]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Cancelled)] // cancelled while the main window isn't minimised: only a minimised window waits
    public void FailedRecreation_AfterSurfaceLost_Fatal(ErrorKind kind)
    {
        using GraphicsHarness harness = new();
        RenderProbe probe = new(harness, "a");
        EngineError error = new(kind, "The surface is gone for good.", 3);
        GraphicsGame game = new(harness, probe)
        {
            OnInitialize = _ =>
            {
                harness.Backend.Script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, 3);
                harness.Backend.Script.FailNext(FakeBackendOperation.CreateSwapchain, error);
                return Result.Success;
            },
        };

        (HostRunResult result, HostRun run) = harness.Execute(game, harness.Options(o => o with { FrameLimit = 3 }));

        // The frame completed (its end ran), then the run ended through the fatal path in the Running phase. The loop
        // destroyed the lost swapchain and its surface, and the failed creation its new surface; the teardown had no
        // swapchain left to destroy, and the device's leak check found nothing.
        Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.Running, error), result.Failure);
        Assert.Equal(1, result.FramesRun);
        Assert.Single(harness.Journal, entry => entry == "end a");
        Assert.True(harness.Context!.Swapchain.IsNull);
        Assert.Contains(GraphicsHarness.LogLines(run.LogTail!), line => line.StartsWith("Critical Runtime The run failed at the Running step", StringComparison.Ordinal));
        Assert.DoesNotContain(GraphicsHarness.LogLines(run.LogTail!), line => line.Contains("leak check", StringComparison.Ordinal));
        string device = "device DestroySwapchain DestroySurface DestroySurface Dispose";
        Assert.Equal(["shutdown", "dispose window, " + device, "dispose platform, " + device], harness.Journal[^3..]);
    }

    [Theory]
    [InlineData(true, 1)] // the main window's close request ends the run after that frame
    [InlineData(false, 3)] // another window's is the game's to handle
    public void WindowCloseRequested_MainWindowOnly(bool mainWindow, long framesRun)
    {
        using GraphicsHarness harness = new();
        GraphicsGame game = new(harness)
        {
            OnInitialize = context =>
            {
                Result<IWindow> other = context.Platform.CreateWindow(new WindowOptions { Title = "Tools", Surface = WindowSurface.None });
                harness.Platform!.Windows[mainWindow ? 0 : 1].RequestClose();
                return other.ToResult();
            },
        };

        (HostRunResult result, _) = harness.Execute(game, harness.Options(o => o with { FrameLimit = 3 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(framesRun, result.FramesRun);
    }

    [Fact]
    public void SwapchainSetter_OffTheMainThread_Throws()
    {
        using GraphicsHarness harness = new();
        _ = harness.Execute(new GraphicsGame(harness), harness.Options());
        EngineContext context = harness.Context!;
        SwapchainHandle before = context.Swapchain;
        Exception? exception = null;
        Thread thread = new(() => exception = Record.Exception(() => context.Swapchain = default));

        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        WrongThreadException wrong = Assert.IsType<WrongThreadException>(exception);
        Assert.Contains("EngineContext.Swapchain", wrong.Message, StringComparison.Ordinal);
        Assert.Equal(before, context.Swapchain);
    }

    [Fact]
    public void WindowCloseRequested_NoMainWindow_DoesNotEndTheRun()
    {
        using GraphicsHarness harness = new();
        GraphicsGame game = new(harness)
        {
            // A run without a surface has no main window; the game's own window asks to close before the first pump.
            OnInitialize = context =>
            {
                Result<IWindow> created = context.Platform.CreateWindow(new WindowOptions { Title = "Tools", Surface = WindowSurface.None });
                harness.Platform!.Windows[0].RequestClose();
                return created.ToResult();
            },
        };

        (HostRunResult result, _) = harness.Execute(game, harness.Options(o => o with { Headless = HeadlessMode.NoSurface, FrameLimit = 3 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(3, result.FramesRun);
        Assert.Null(harness.Context!.Window);
    }

    // Scripts the next acquire to report a status: an out-of-date acquire is recreated and retried (Recreated); with a
    // recreation that fails as cancelled (a zero extent) it is Minimised, and with any other failure Skipped.
    private static void Script(FakeBackendScript script, AcquireStatus status)
    {
        if (status == AcquireStatus.SurfaceLost)
        {
            script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, 3);
            return;
        }

        script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.OutOfDate, 2);
        if (status != AcquireStatus.Recreated)
        {
            script.FailNext(FakeBackendOperation.CreateSwapchain, new EngineError(status == AcquireStatus.Minimised ? ErrorKind.Cancelled : ErrorKind.Native, "Recreation failed.", 1));
        }
    }
}
