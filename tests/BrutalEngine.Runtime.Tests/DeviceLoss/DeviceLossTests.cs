using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Tests.Minimised;
using BrutalEngine.Runtime.Tests.Rendering;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.DeviceLoss;

/// <summary>
/// Device loss in the frame loop (docs/design/runtime.md section 4, "Device loss"): a reported loss is recovered before
/// the next frame, and a failed recovery writes a crash report and ends the run with exit 4.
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
        LoopProbe probe = new(harness, "p")
        {
            OwnsGpuResources = true,
            Recreated = error,
            OnEnd = frame => ScriptLossAfterFrame0(harness, frame, "SubmitFrame"),
            OnStop = _ => report.Capture(),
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
        Assert.Contains("Last 2 frame deltas", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)] // a file where the crashes folder would go: the folder can't be created
    [InlineData(true)] // the UserData step degraded: there is no user data directory
    public void RecoverFails_ReportUnwritable_StillExit4(bool noUserData)
    {
        using GraphicsHarness harness = new()
        {
            Setup = platform =>
            {
                if (noUserData)
                {
                    platform.FailNextGetUserDataDirectory(new EngineError(ErrorKind.Io, "No home.", 2));
                }
                else
                {
                    File.WriteAllText(Path.Join(platform.GetUserDataDirectory().Value, "crashes"), "");
                }
            },
        };
        EngineError error = new(ErrorKind.Native, "The probe's atlas can't be made again.", 9);
        LoopProbe probe = new(harness, "p") { OwnsGpuResources = true, Recreated = error, OnEnd = frame => ScriptLossAfterFrame0(harness, frame, "SubmitFrame") };

        (HostRunResult result, HostRun run) = harness.Execute(new GraphicsGame(harness, probe), harness.Options(o => o with { FrameLimit = 3 }));

        // No report, the reason logged once; the run still failed with Recover's error and exit 4.
        Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.Running, error), result.Failure);
        Assert.Null(result.CrashReportPath);
        string line = Assert.Single(GraphicsHarness.LogLines(run.LogTail!), line => line.StartsWith("Error Runtime The crash report couldn't be written", StringComparison.Ordinal));
        Assert.Contains(noUserData ? "no user data directory" : "crashes", line, StringComparison.Ordinal);
    }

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
}
