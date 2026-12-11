using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Tests.Minimised;
using BrutalEngine.Runtime.Tests.Rendering;
using BrutalEngine.TestUtilities;
using BrutalEngine.World.Commands;
using Xunit;

namespace BrutalEngine.Runtime.Tests.DeviceLoss;

/// <summary>
/// Device loss in the frame loop (docs/design/runtime.md section 4, "Device loss"): a reported loss is recovered before
/// the next frame, a failed recovery writes a crash report and ends the run with exit 4, and a loss to a GPU timeout ends
/// it without waiting on the device, abandoning the GPU objects, the window and the platform.
/// </summary>
public sealed class DeviceLossTests
{
    private static EngineError Lost => new(ErrorKind.Unavailable, "The device is gone.", -4);

    [Theory]
    [InlineData("BeginFrame")] // the backend's frame open
    [InlineData("WaitForFrame")] // BeginFrame's wait for the slot's previous frame
    [InlineData("AcquireSwapchainImage")]
    [InlineData("SubmitFrame")] // the backend's execute
    [InlineData("Present")] // SubmitFrame's present
    [InlineData("SubmitFrameAfterSurfaceLost")] // a lost surface on a lost device: recovery replaces the surface instead
    [InlineData("CreateBuffer")] // a creation in frame 1's EndFrame, after the frame calls: still recovered before frame 2
    public void ReportedLoss_AtEachCall_Recovers(string call)
    {
        using GraphicsHarness harness = new();
        LoopProbe probe = new(harness, "p")
        {
            OnEnd = frame =>
            {
                ScriptLossAfterFrame0(harness, frame, call);
                if (call == "CreateBuffer" && frame.FrameNumber == 1)
                {
                    Assert.Equal(ErrorKind.Unavailable, frame.Engine.Graphics!.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.Vertex }).Error.Kind);
                }
            },
        };

        (HostRunResult result, HostRun run) = harness.Execute(new GraphicsGame(harness, probe), harness.Options(o => o with { FrameLimit = 3 }));

        // Frame 1 completed on the lost device, the device was recovered (a second backend device) before frame 2 began,
        // and the run went on to its frame limit; frame 2's acquire recreated the swapchain on the new surface.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Null(result.Failure);
        Assert.Null(result.CrashReportPath);
        Assert.Equal(3, result.FramesRun);
        Assert.Equal(2, harness.Journal.Count(entry => entry == "device"));
        int recovered = harness.Journal.LastIndexOf("device");
        Assert.InRange(recovered, Nth(harness.Journal, "end p", 2) + 1, Nth(harness.Journal, "begin p", 3) - 1);
        Assert.Equal([(0L, AcquireStatus.Acquired), (2L, AcquireStatus.Recreated)], probe.Targets.Where(t => t.Frame != 1).Select(t => (t.Frame, t.Target.Status)));
        Assert.Contains("stop p, device lost False", harness.Journal);
        Assert.DoesNotContain(GraphicsHarness.LogLines(run.LogTail!), line => line.StartsWith("Critical", StringComparison.Ordinal));
    }

    [Fact]
    public void Owners_LostThenRecreated()
    {
        using GraphicsHarness harness = new();
        LoopProbe probe = new(harness, "p") { OwnsGpuResources = true, OnEnd = frame => ScriptLossAfterFrame0(harness, frame, "SubmitFrame") };

        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness, probe), harness.Options(o => o with { FrameLimit = 3 }));

        // After frame 1's end: the owner is told of the loss, the device is made again, then the owner recreates, all
        // before frame 2 begins.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        int end = Nth(harness.Journal, "end p", 2);
        Assert.Equal(["end p", "owner lost", "device", "owner recreated", "begin p"], harness.Journal[end..(end + 5)]);
        Assert.Single(harness.Journal, entry => entry == "owner lost");
    }

    [Fact]
    public void RecoverFails_ReportAndExit4()
    {
        using GraphicsHarness harness = new();
        EngineError error = new(ErrorKind.Native, "The probe's atlas can't be made again.", 9);
        CrashReportFiles report = new(harness);
        GraphicsAdapterInfo? adapter = null;
        WindowSize pixels = default;
        LoopProbe probe = new(harness, "p")
        {
            OwnsGpuResources = true,
            Recreated = error,
            OnEnd = frame => ScriptLossAfterFrame0(harness, frame, "SubmitFrame"),
            OnStop = context =>
            {
                report.Capture();
                adapter = context.Graphics!.Adapter;
                pixels = harness.Platform!.Windows[0].PixelSize;
            },
        };

        (HostRunResult result, HostRun run) = harness.Execute(new GraphicsGame(harness, probe) { OnInitialize = _ => report.Locate() }, harness.Options(o => o with { FrameLimit = 3 }));

        // Recover's failure ends the run after frame 1 through the fatal path; the run then shut down normally (the
        // owner's failure leaves the device usable): the modules stopped, the game shut down, and the GPU objects, the
        // window and the platform were disposed.
        Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.Running, error), result.Failure);
        Assert.Equal(2, result.FramesRun);
        Assert.Equal(2, harness.Journal.Count(entry => entry == "begin p"));
        // The recovered device's swapchain has a new surface but no backend swapchain yet (the next acquire would make it).
        string device = "device DestroySurface Dispose";
        Assert.Equal(["owner recreated", "shutdown", "stop p, device lost False", "dispose window, " + device, "dispose platform, " + device], harness.Journal[^5..]);
        Assert.Contains(GraphicsHarness.LogLines(run.LogTail!), line => line.StartsWith("Critical Runtime The run failed at the Running step", StringComparison.Ordinal));

        // The report is the one file in the user data directory's crashes folder: an error report naming Recover's error.
        (string path, string text) = Assert.Single(report.Files);
        Assert.Equal(path, result.CrashReportPath);
        Assert.Matches("^crash-20260101-000000-[0-9a-f]{32}\\.txt$", Path.GetFileName(path));
        Assert.Contains("Step: Running   Phase: Running   Frame: 1\n", text, StringComparison.Ordinal);
        Assert.Contains("\n== Error ==\n", text, StringComparison.Ordinal);
        Assert.Contains(error.Message, text, StringComparison.Ordinal);
        Assert.DoesNotContain("== Exception ==", text, StringComparison.Ordinal);
        Assert.Contains("Video driver: fake\n", text, StringComparison.Ordinal);
        Assert.Contains($"\nWindow pixel size: {pixels.Width}x{pixels.Height}\n", text, StringComparison.Ordinal);
        Assert.Contains($"\nGraphics adapter: {adapter!.Name}, driver {adapter.Driver}, API {adapter.ApiVersion}\n", text, StringComparison.Ordinal);
        Assert.Contains("Last 2 frame deltas", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RecoverFails_ReportUnwritable_StillExit4()
    {
        // A file where the crashes folder would go: the folder can't be created.
        using GraphicsHarness harness = new() { Setup = platform => File.WriteAllText(Path.Join(platform.GetUserDataDirectory().Value, "crashes"), "") };
        EngineError error = new(ErrorKind.Native, "The probe's atlas can't be made again.", 9);
        LoopProbe probe = new(harness, "p") { OwnsGpuResources = true, Recreated = error, OnEnd = frame => ScriptLossAfterFrame0(harness, frame, "SubmitFrame") };

        (HostRunResult result, HostRun run) = harness.Execute(new GraphicsGame(harness, probe), harness.Options(o => o with { FrameLimit = 3 }));

        // No report, the reason logged once; the run still failed with Recover's error and exit 4.
        Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.Running, error), result.Failure);
        Assert.Null(result.CrashReportPath);
        string line = Assert.Single(GraphicsHarness.LogLines(run.LogTail!), line => line.StartsWith("Error Runtime The crash report couldn't be written", StringComparison.Ordinal));
        Assert.Contains("crashes", line, StringComparison.Ordinal);
    }

    [Fact]
    public void RecoverFails_NoUserData_ReportInFallbackDirectory()
    {
        // The UserData step degraded: the report goes to the fallback directory, under an application name of this row's
        // own so no other run shares it.
        string application = "LossFallback-" + Guid.NewGuid().ToString("N")[..12];
        string fallback = Path.Join(Path.GetTempPath(), "BrutalEngine", application);
        using GraphicsHarness harness = new() { Setup = platform => platform.FailNextGetUserDataDirectory(new EngineError(ErrorKind.Io, "No home.", 2)) };
        EngineError error = new(ErrorKind.Native, "The probe's atlas can't be made again.", 9);
        LoopProbe probe = new(harness, "p") { OwnsGpuResources = true, Recreated = error, OnEnd = frame => ScriptLossAfterFrame0(harness, frame, "SubmitFrame") };
        try
        {
            (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness, probe), harness.Options(o => o with { Application = application, FrameLimit = 3 }));

            Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
            Assert.Equal(new HostFailure(HostStep.Running, error), result.Failure);
            string report = Assert.Single(Directory.GetFiles(Path.Join(fallback, "crashes")));
            Assert.Equal(report, result.CrashReportPath);
            Assert.Contains(error.Message, File.ReadAllText(report), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(fallback))
            {
                Directory.Delete(fallback, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("BeginFrame")] // BeginFrame's fence wait timed out
    [InlineData("SubmitFrame")] // the submission timed out
    public void TimedOut_AbandonsWithoutWaiting(string call)
    {
        using GraphicsHarness harness = new();
        CrashReportFiles report = new(harness);
        LoopProbe probe = new(harness, "p") { OnEnd = frame => ScriptLossAfterFrame0(harness, frame, call, ErrorKind.Timeout), OnStop = _ => report.Capture() };
        GraphicsDevice? graphics = null;
        try
        {
            (HostRunResult result, HostRun run) = harness.Execute(new GraphicsGame(harness, probe) { OnInitialize = _ => report.Locate() }, harness.Options(o => o with { FrameLimit = 3 }));
            graphics = harness.Context!.Graphics!;

            // The run ended after frame 1 with exit 4 and a Timeout failure naming the call and the native code.
            Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
            EngineError error = result.Failure!.Value.Error;
            Assert.Equal((HostStep.Running, ErrorKind.Timeout, -4), (result.Failure.Value.Step, error.Kind, error.NativeCode));
            Assert.Contains(call, error.Message, StringComparison.Ordinal);
            Assert.Equal(2, result.FramesRun);

            // The game shut down and the modules stopped (on the lost device); nothing was disposed after them, and
            // nothing waited on or destroyed through the device: no Recover, no Dispose (each logs the device's abandon
            // line), no WaitIdle. The world was disposed. The host's abandon line came once.
            int end = Nth(harness.Journal, "end p", 2);
            Assert.Equal(["end p", "shutdown", "stop p, device lost True"], harness.Journal[end..]);
            Assert.True(graphics.IsLost);

            // The main swapchain was abandoned with the device, not destroyed: it is still live on it (a destroyed one
            // throws StaleHandleException).
            _ = graphics.GetSwapchainInfo(harness.Context.Swapchain);
            Assert.False(harness.Platform!.Windows[0].IsDisposed);
            Assert.DoesNotContain(harness.Backend.LastDevice!.Calls, call => call.Operation is FakeBackendOperation.WaitIdle or FakeBackendOperation.Dispose
                or FakeBackendOperation.DestroySwapchain or FakeBackendOperation.DestroySurface or FakeBackendOperation.Destroy);
            Assert.Throws<ObjectDisposedException>(() => harness.Context.World.Spawn());
            List<string> lines = GraphicsHarness.LogLines(run.LogTail!);
            Assert.DoesNotContain(lines, line => line.StartsWith("Error Graphics Device abandoned", StringComparison.Ordinal));
            Assert.Single(lines, line => line.StartsWith("Error Runtime The GPU stopped responding", StringComparison.Ordinal));
            Assert.Contains(lines, line => line.StartsWith("Critical Runtime The run failed at the Running step", StringComparison.Ordinal));

            (string path, string text) = Assert.Single(report.Files);
            Assert.Equal(path, result.CrashReportPath);
            Assert.Contains("\n== Error ==\n", text, StringComparison.Ordinal);
            Assert.Contains(error.Message, text, StringComparison.Ordinal);
        }
        finally
        {
            // The host abandoned the device: free its memory (no backend call after a timeout).
            graphics?.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TimedOut_LeakCheckWorldOnly(bool worldLeaks)
    {
        using GraphicsHarness harness = new();
        LeakingModule leaking = new(worldLeaks);
        LoopProbe probe = new(harness, "p") { OnEnd = frame => ScriptLossAfterFrame0(harness, frame, "SubmitFrame", ErrorKind.Timeout) };
        (HostRunResult result, HostRun run) = harness.Execute(new GraphicsGame(harness, probe, leaking), harness.Options(o => o with { FrameLimit = 3 }));
        TrackingAllocator tracker = run.LeakTracker!;
        List<string> leakLines = [.. GraphicsHarness.LogLines(run.LogTail!).Where(line => line.Contains("leak check", StringComparison.Ordinal))];

        // The abandoned device still holds engine allocations, which the engine-wide check would report; only the world's
        // are checked, and a world leak is still found.
        Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
        Assert.True(tracker.LiveAllocationCount > 0);
        if (worldLeaks)
        {
            string line = Assert.Single(leakLines);
            Assert.StartsWith("Error Runtime ", line, StringComparison.Ordinal);
            Assert.Contains("Allocator 'world'", line, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(leakLines);
        }

        // Freeing the leak and the device leaves nothing: they were all the engine allocator still held.
        leaking.Release();
        harness.Context!.Graphics!.Dispose();
        Assert.Equal(0, tracker.LiveAllocationCount);
    }

    [Fact]
    public void Recovered_LeakCheckCoversEngineAllocator()
    {
        using GraphicsHarness harness = new();
        INativeAllocator? deviceAllocator = null;
        nint leaked = 0;
        LoopProbe probe = new(harness, "p")
        {
            OnEnd = frame =>
            {
                ScriptLossAfterFrame0(harness, frame, "SubmitFrame");
                if (frame.FrameNumber == 0)
                {
                    // A block allocated through the device's allocator and never freed by the run: an engine allocation
                    // the world never saw.
                    deviceAllocator = harness.Backend.LastDevice!.Request.Allocator;
                    leaked = Allocate(deviceAllocator);
                }
            },
        };
        try
        {
            (HostRunResult result, HostRun run) = harness.Execute(new GraphicsGame(harness, probe), harness.Options(o => o with { FrameLimit = 3 }));

            // The reported loss was recovered and the run reached its limit; with no timeout the check covers the whole
            // engine allocator, the device's allocations included, so it found the block.
            Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
            Assert.Equal(3, result.FramesRun);
            Assert.Equal(2, harness.Journal.Count(entry => entry == "device"));
            Assert.Same(run.LeakTracker, deviceAllocator);
            string line = Assert.Single(GraphicsHarness.LogLines(run.LogTail!), line => line.Contains("leak check", StringComparison.Ordinal));
            Assert.StartsWith("Error Runtime The leak check found", line, StringComparison.Ordinal);
            Assert.Contains("Allocator 'engine'", line, StringComparison.Ordinal);
        }
        finally
        {
            if (leaked != 0)
            {
                Free(deviceAllocator!, leaked);
            }
        }
    }

    // Allocates 64 bytes from the allocator, returned as an address.
    // Sound: the block is never dereferenced, only freed once through the same allocator by Free.
    private static unsafe nint Allocate(INativeAllocator allocator) => (nint)allocator.Allocate(64, 16);

    // Frees a block Allocate returned. Sound: the address came from this allocator's Allocate and is freed once.
    private static unsafe void Free(INativeAllocator allocator, nint block) => allocator.Free((void*)block);

    // At frame 0's end, scripts frame 1 to lose the device at the call, as a reported loss or, with Timeout, a hung GPU.
    private static void ScriptLossAfterFrame0(GraphicsHarness harness, FrameContext frame, string call, ErrorKind kind = ErrorKind.Unavailable)
    {
        if (frame.FrameNumber != 0)
        {
            return;
        }

        FakeBackendScript script = harness.Backend.Script;
        EngineError error = kind == ErrorKind.Unavailable ? Lost : new EngineError(kind, "The fence wait ran out of time.", Lost.NativeCode);
        switch (call)
        {
            case "BeginFrame" when kind == ErrorKind.Timeout:
            case "WaitForFrame":
                script.FailNext(FakeBackendOperation.WaitForFrame, error);
                break;
            case "BeginFrame":
                script.FailNext(FakeBackendOperation.BeginFrame, error);
                break;
            case "AcquireSwapchainImage":
                script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.DeviceLost, Lost.NativeCode);
                break;
            case "Present":
                script.SwapchainStatusNext(FakeBackendOperation.Present, SwapchainStatus.DeviceLost, Lost.NativeCode);
                break;
            case "CreateBuffer":
                script.FailNext(FakeBackendOperation.CreateBuffer, error);
                break;
            case "SubmitFrameAfterSurfaceLost":
                script.SwapchainStatusNext(FakeBackendOperation.AcquireImage, SwapchainStatus.SurfaceLost, 3);
                script.FailNext(FakeBackendOperation.Execute, error);
                break;
            default:
                script.FailNext(FakeBackendOperation.Execute, error);
                break;
        }
    }

    // The index of the n-th (from 1) entry equal to value.
    private static int Nth(List<string> journal, string value, int n)
    {
        int index = -1;
        for (int i = 0; i < n; i++)
        {
            index = journal.IndexOf(value, index + 1);
            Assert.True(index >= 0, $"'{value}' isn't in the journal {n} times.");
        }

        return index;
    }

    /// <summary>
    /// The files of the run's crash folder, read while the platform is still alive (the fake platform deletes its user
    /// data directory when it is disposed).
    /// </summary>
    private sealed class CrashReportFiles(GraphicsHarness harness)
    {
        private string? _folder;

        public List<(string Path, string Text)> Files { get; } = [];

        public Result Locate()
        {
            _folder = Path.Join(harness.Platform!.GetUserDataDirectory().Value, "crashes");
            return Result.Success;
        }

        public void Capture()
        {
            if (Directory.Exists(_folder))
            {
                Files.AddRange(Directory.GetFiles(_folder).Select(file => (file, File.ReadAllText(file))));
            }
        }
    }

    /// <summary>A module that creates a command buffer from the world at start when told to leak, and never frees it itself.</summary>
    private sealed class LeakingModule(bool leak) : EngineModule(new ModuleInfo { Name = "leaking" })
    {
        private CommandBuffer? _buffer;

        public override Result Start(EngineContext context)
        {
            _buffer = leak ? new CommandBuffer(context.World) : null;
            return Result.Success;
        }

        public void Release() => _buffer?.Dispose();
    }
}
