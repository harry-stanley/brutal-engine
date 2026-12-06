using System;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Rendering;

/// <summary>
/// The graphics steps of a run with a window (docs/design/runtime.md section 2): their order, the undo of the completed
/// steps when one fails, the GPU teardown with the device's leak check, and the validation exit code.
/// </summary>
public sealed class GraphicsLifecycleTests
{
    [Theory]
    [InlineData(false)] // the default backend: the GraphicsBackend step runs
    [InlineData(true)] // HostBackends.Graphics set: the step is skipped
    public void StepOrder_WithGraphics(bool customBackend)
    {
        using GraphicsHarness harness = new();
        EngineOptions options = harness.Options(o => customBackend ? o : o with { Backends = o.Backends with { Graphics = null } });

        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness), options);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        string[] start = customBackend ? [] : ["backend"];
        Assert.Equal(
            [.. start, "platform", "user data", "window 'GraphicsTests'", "device", "configure modules", "initialize, device live, swapchain live"],
            harness.Journal[..^3]);
        Assert.IsType<JournalWindow>(harness.Context!.Window);
        Assert.True(harness.Backend.LastDevice!.Request.Validation);
    }

    [Fact]
    public void GraphicsSteps_ForwardTheOptions()
    {
        using GraphicsHarness harness = new();
        harness.Backend.Script.Adapters.Add(FakeBackendScript.CreateAdapter(1));
        WindowOptions window = new() { Title = "Custom title", ContentSize = new WindowSize(800, 450), Mode = WindowMode.BorderlessFullscreen, Resizable = false };
        PresentMode? presentMode = null;
        GraphicsGame game = new(harness)
        {
            OnInitialize = context =>
            {
                presentMode = context.Graphics!.GetSwapchainInfo(context.Swapchain).PresentMode;
                return Result.Success;
            },
        };
        EngineOptions options = harness.Options(o => o with
        {
            Window = window,
            Graphics = new GraphicsSettings { Validation = null, Adapter = AdapterSelection.ByIndex(1), FramesInFlight = 3, PresentMode = PresentMode.Mailbox },
        });

        (HostRunResult result, _) = harness.Execute(game, options);

        // Every setting other than the defaults arrives: the window's options as given (a custom title is kept), the
        // device's validation default (development builds), adapter, frames in flight and name, and the present mode.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(window, harness.WindowOptions);
        FakeBackendDevice device = harness.Backend.LastDevice!;
        Assert.Equal((RuntimeFeatures.IsDevelopmentBuild, 3, "GraphicsTests"), (device.Request.Validation, device.Request.FramesInFlight, device.Request.ApplicationName));
        Assert.Equal(1, device.Adapter.Index);
        Assert.Equal(PresentMode.Mailbox, presentMode);
    }

    [Fact]
    public void StepOrder_NoSurface_SkipsTheGraphicsSteps()
    {
        using GraphicsHarness harness = new();
        EngineOptions options = harness.Options(o => o with { Headless = HeadlessMode.NoSurface, Backends = o.Backends with { Graphics = null } });

        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness), options);

        // No backend, window or device: the fake platform (not headless) would have made each.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(["platform", "user data", "configure modules", "initialize, device none, swapchain none", "shutdown", "dispose platform, device none"], harness.Journal);
    }

    [Fact]
    public void Teardown_Order()
    {
        using GraphicsHarness harness = new();

        (HostRunResult result, HostRun run) = harness.Execute(new GraphicsGame(harness), harness.Options());

        // The swapchain and its surface go, the device is disposed, then the window, then the platform; the device's
        // leak check found nothing (the swapchain was already gone) and the tracking check ran after the device was
        // disposed, so the device's own memory, allocated through the tracker, wasn't reported.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(
            ["shutdown", "dispose window, device DestroySwapchain DestroySurface Dispose", "dispose platform, device DestroySwapchain DestroySurface Dispose"],
            harness.Journal[^3..]);
        Assert.Same(run.LeakTracker, harness.Backend.LastDevice!.Request.Allocator);
        Assert.Equal(0, run.LeakTracker!.LiveAllocationCount);
        Assert.True(run.LeakTracker.TotalAllocationCount > 0);
    }

    [Theory]
    [InlineData("window")]
    [InlineData("device")]
    [InlineData("swapchain")]
    public void Failure_AtEachGraphicsStep_Exit3(string failing)
    {
        EngineError error = new(ErrorKind.Native, failing + " failed", 7);
        using GraphicsHarness harness = new() { Setup = platform => FailWindow(platform, failing, error) };
        if (failing == "device")
        {
            harness.Backend.Script.FailNext(FakeBackendOperation.CreateDevice, error);
        }
        else if (failing == "swapchain")
        {
            harness.Backend.Script.FailNext(FakeBackendOperation.CreateSwapchain, error);
        }

        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness), harness.Options());

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(failing == "window" ? HostStep.Window : HostStep.GraphicsDevice, result.Failure?.Step);
        Assert.Contains(failing + " failed", result.Failure!.Value.Error.Message, StringComparison.Ordinal);

        // Only the completed steps are undone, newest first: a device that was created is disposed before the window.
        string[] expected = failing switch
        {
            "window" => ["platform", "user data", "window 'GraphicsTests'", "dispose platform, device none"],
            "device" => ["platform", "user data", "window 'GraphicsTests'", "device", "dispose window, device none", "dispose platform, device none"],
            _ => ["platform", "user data", "window 'GraphicsTests'", "device", "dispose window, device DestroySurface Dispose", "dispose platform, device DestroySurface Dispose"],
        };
        Assert.Equal(expected, harness.Journal);
    }

    [Fact]
    public void MissingLoader_Exit3()
    {
        using GraphicsHarness harness = new();
        string missing = Path.Combine(Path.GetTempPath(), "brutal-engine-no-such-dir", OperatingSystem.IsWindows() ? "vulkan-1.dll" : "libvulkan.so.1");
        EngineOptions options = harness.Options(o => o with
        {
            Graphics = new GraphicsSettings { VulkanLoaderPath = missing },
            Backends = o.Backends with { Graphics = null },
        });

        // The real Vulkan backend: the explicit loader can't be loaded, so nothing binds and no GPU is needed.
        HostRunResult result = new HostRun(new GraphicsGame(harness), options, options.Backends.CreatePlatform!).Run();

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(HostStep.GraphicsBackend, result.Failure?.Step);
        Assert.Equal(ErrorKind.Unavailable, result.Failure!.Value.Error.Kind);
        Assert.Empty(harness.Journal);
    }

    [Theory]
    [InlineData(true, HostExitCode.RuntimeFailure)]
    [InlineData(false, HostExitCode.Success)] // the device's check runs only with the leak check on
    public void GpuLeak_Exit4(bool leakCheck, HostExitCode expected)
    {
        using GraphicsHarness harness = new();
        GraphicsGame game = new(harness)
        {
            OnInitialize = context => context.Graphics!.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.Vertex, DebugName = "forgotten" }).ToResult(),
        };

        (HostRunResult result, HostRun run) = harness.Execute(game, harness.Options(o => o with { LeakCheck = leakCheck }));

        Assert.Equal(expected, result.ExitCode);
        Assert.Null(result.Failure);
        int reports = GraphicsHarness.LogLines(run.LogTail!).FindAll(line => line.StartsWith("Error Runtime The device's leak check", StringComparison.Ordinal) && line.Contains("forgotten", StringComparison.Ordinal)).Count;
        Assert.Equal(leakCheck ? 1 : 0, reports);

        // The device was still disposed, after the check, and before the window.
        Assert.Equal("dispose window, device DestroySwapchain DestroySurface Dispose", harness.Journal[^2]);
    }

    [Theory]
    [InlineData(1, 0, false, false, HostExitCode.ValidationMessages)]
    [InlineData(0, 1, false, false, HostExitCode.ValidationMessages)]
    [InlineData(0, 0, false, false, HostExitCode.Success)]
    [InlineData(1, 0, true, false, HostExitCode.RuntimeFailure)] // a leak wins over validation messages
    [InlineData(0, 1, false, true, HostExitCode.StartupFailed)] // a run that already failed keeps its code
    public void ValidationMessages_Exit2(int errors, int warnings, bool leak, bool failInitialize, HostExitCode expected)
    {
        using GraphicsHarness harness = new();
        GraphicsGame game = new(harness)
        {
            OnInitialize = context =>
            {
                harness.Backend.LastDevice!.AddValidationMessages(errors, warnings);
                if (leak)
                {
                    _ = context.Graphics!.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.Vertex, DebugName = "forgotten" });
                }

                return failInitialize ? new EngineError(ErrorKind.InvalidData, "The save is broken.") : Result.Success;
            },
        };

        (HostRunResult result, _) = harness.Execute(game, harness.Options());

        Assert.Equal(expected, result.ExitCode);
    }

    private static void FailWindow(FakePlatform platform, string failing, EngineError error)
    {
        if (failing == "window")
        {
            platform.FailNextCreateWindow(error);
        }
    }
}
