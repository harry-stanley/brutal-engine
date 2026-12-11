using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Tests.Minimised;
using BrutalEngine.Runtime.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Crash;

/// <summary>
/// The crash path at the host boundary (docs/design/runtime.md section 6): an unhandled exception from the game, a
/// system, a frame module or the shutdown ends the run with exit 70 and a report, and nothing touches the game, the
/// modules, the GPU or the platform after it; each guarded stage failing on its own still ends in 70.
/// </summary>
public sealed class CrashBoundaryTests
{
    [Theory]
    [InlineData("Initialize", HostStep.GameInitialize, HostPhase.Starting, 0)]
    [InlineData("System", HostStep.Running, HostPhase.Running, 1)] // the Update system's second run, in frame 1
    [InlineData("Record", HostStep.Running, HostPhase.Running, 1)] // a frame module's Record in frame 1
    [InlineData("Splash", HostStep.Running, HostPhase.Splash, 1)] // a frame module's BeginFrame in a splash frame
    [InlineData("Shutdown", HostStep.GameShutdown, HostPhase.ShuttingDown, 3)] // after the three frames
    public void Throws_AtEachPoint_Exit70NoLaterCalls(string point, HostStep step, HostPhase phase, long frame)
    {
        using CrashRig rig = new();
        InvalidOperationException thrown = new($"The game broke in {point}.");
        LoopProbe probe = new(rig.Harness, "p")
        {
            OnRecord = f => Throw(rig, point == "Record" && f.FrameNumber == 1, thrown),
            OnBegin = f => Throw(rig, point == "Splash" && f.FrameNumber == 1 && f.Phase == HostPhase.Splash, thrown),
        };
        CrashGame game = new(rig, probe)
        {
            InitializeThrows = point == "Initialize" ? thrown : null,
            UpdateThrows = point == "System" ? thrown : null,
            ShutdownThrows = point == "Shutdown" ? thrown : null,
        };

        // The log file on (in the user data directory) for the Log file section, and the splash only for its row.
        (HostRunResult result, _) = rig.Execute(game, rig.Options(o => o with
        {
            Logging = new LoggingOptions(),
            Splash = new SplashOptions { Enabled = point == "Splash" },
        }));

        Assert.Equal(HostExitCode.Crashed, result.ExitCode);
        Assert.Same(thrown, result.CrashException);
        Assert.Null(result.Failure);
        Assert.Equal(Math.Min(frame, 3), result.FramesRun);

        // Nothing ran after the throw: no game, module, platform or window call reached the journal, and the fake backend
        // received no call (no WaitIdle, no destroy, no frame call). Only the log sinks were flushed and disposed.
        Assert.Equal(rig.AtThrow, (rig.Harness.Journal.Count, rig.BackendCalls));
        Assert.Equal("disposed", rig.LoggerState());
        Assert.False(rig.Platform.Windows[0].IsDisposed);
        Assert.Empty(rig.ErrorLines());

        // The one report, in the user data directory's crashes folder, with every section.
        (string path, string text) = Assert.Single(rig.Reports());
        Assert.Equal(path, result.CrashReportPath);
        Assert.Matches("^crash-[0-9]{8}-[0-9]{6}-[0-9a-f]{32}\\.txt$", Path.GetFileName(path));
        Assert.Contains($"\nStep: {step}   Phase: {phase}   Frame: {frame}\n", text, StringComparison.Ordinal);
        Assert.Contains($"\n== Exception ==\nSystem.InvalidOperationException: The game broke in {point}.\n", text, StringComparison.Ordinal);
        foreach (string section in (string[])["== System ==", "== Frame timings ==", "== Log tail ==", "== Log file =="])
        {
            Assert.Contains($"\n\n{section}\n", text, StringComparison.Ordinal);
        }

        // The log tail ends with the crash's own line, and the log file section names the run's log file.
        string tail = text[text.IndexOf("== Log tail ==", StringComparison.Ordinal)..text.IndexOf("\n\n== Log file ==", StringComparison.Ordinal)];
        Assert.EndsWith($" CRIT [Runtime] The run crashed at the {step} step with an unhandled System.InvalidOperationException.", tail, StringComparison.Ordinal);
        string userData = rig.Platform.GetUserDataDirectory().Value;
        Assert.Contains($"\n== Log file ==\nPath: {Path.Join(userData, "logs", "engine.log")}\n", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ToString")] // the exception's ToString throws: the report names it
    [InlineData("Write")] // a file where the crashes folder would go
    [InlineData("Disabled")] // CrashReports.Enabled is false
    [InlineData("StandardErrorThrows")] // a write that fails, with standard error throwing too
    public void StageFails_StillExit70(string stage)
    {
        using CrashRig rig = new(platform =>
        {
            if (stage is "Write" or "StandardErrorThrows")
            {
                File.WriteAllText(Path.Join(platform.GetUserDataDirectory().Value, "crashes"), "");
            }
        })
        {
            StandardError = stage == "StandardErrorThrows" ? new ThrowingWriter() : new StringWriter(),
        };
        Exception thrown = stage == "ToString" ? new ToStringThrowsException("The game broke.") : new InvalidOperationException("The game broke.");
        CrashGame game = new(rig) { InitializeThrows = thrown };

        (HostRunResult result, HostRun run) = rig.Execute(game, rig.Options(o => o with { CrashReports = new CrashReportOptions { Enabled = stage != "Disabled" } }));

        Assert.Equal(HostExitCode.Crashed, result.ExitCode);
        Assert.Same(thrown, result.CrashException);
        Assert.Equal("disposed", rig.LoggerState());
        List<string> errors = stage == "StandardErrorThrows" ? [] : rig.ErrorLines();
        List<string> logErrors = [.. GraphicsHarness.LogLines(run.LogTail!).Where(line => line.StartsWith("Error Runtime ", StringComparison.Ordinal))];
        string crashes = Path.Join(rig.Platform.GetUserDataDirectory().Value, "crashes");
        switch (stage)
        {
            case "Write" or "StandardErrorThrows":
                Assert.Null(result.CrashReportPath);
                Assert.True(File.Exists(crashes));
                string line = Assert.Single(logErrors);
                Assert.StartsWith($"Error Runtime The crash report couldn't be written: Writing '{crashes}", line, StringComparison.Ordinal);
                List<string> written = stage == "Write" ? [line["Error Runtime ".Length..]] : [];
                Assert.Equal(written, errors);
                break;
            case "Disabled":
                Assert.Null(result.CrashReportPath);
                Assert.False(Directory.Exists(crashes));
                const string Off = "No crash report was written: crash reports are turned off (EngineOptions.CrashReports.Enabled is false).";
                Assert.Equal([Off], errors);
                Assert.Equal(["Error Runtime " + Off], logErrors);
                break;
            default:
                (string path, string text) = Assert.Single(rig.Reports());
                Assert.Equal(path, result.CrashReportPath);
                Assert.Empty(logErrors);
                Assert.Contains("\n== Exception ==\nBrutalEngine.Runtime.Tests.Crash.ToStringThrowsException\nMessage: The game broke.\nToString() threw System.NotSupportedException\n", text, StringComparison.Ordinal);
                Assert.Empty(errors);
                break;
        }
    }

    private static void Throw(CrashRig rig, bool now, Exception thrown)
    {
        if (now)
        {
            rig.MarkThrow();
            throw thrown;
        }
    }
}
