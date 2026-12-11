using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Runtime.Crash;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Tests.Logging;
using BrutalEngine.Runtime.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Crash;

/// <summary>
/// The handler for exceptions on other threads (docs/design/runtime.md section 6, "Caught where"): registered at the
/// Logging step and removed when the run ends, it writes a report from the throwing thread with no message box. It is
/// invoked directly, never by crashing the test host.
/// </summary>
public sealed class OtherThreadCrashHandlerTests
{
    [Fact]
    public void Invoked_WritesWithoutBox()
    {
        using CrashRig rig = new();
        InvalidOperationException thrown = new("Off the main thread.");
        List<(string Path, string Text)> reports = [];
        int boxes = -1;
        CrashGame game = new(rig)
        {
            // From another thread while the main thread is in Initialize; then the report and the boxes are read while
            // the platform is alive.
            OnInitialize = _ =>
            {
                UnhandledExceptionEventHandler handler = Assert.Single(rig.Added);
                Thread thread = new(() => handler(AppDomain.CurrentDomain, new UnhandledExceptionEventArgs(thrown, isTerminating: true)));
                thread.Start();
                Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
                reports.AddRange(rig.Reports());
                boxes = rig.Platform.MessageBoxes.Count;
            },
        };

        (HostRunResult result, HostRun run) = rig.Execute(game, rig.Options());

        // The report names the exception and where the main thread was; no box was shown (nor asked of ShowFatalError).
        (string path, string text) = Assert.Single(reports);
        Assert.Matches("^crash-[0-9]{8}-[0-9]{6}-[0-9a-f]{32}\\.txt$", Path.GetFileName(path));
        Assert.Contains("\nStep: GameInitialize   Phase: Starting   Frame: 0\n", text, StringComparison.Ordinal);
        Assert.Contains("\n== Exception ==\nSystem.InvalidOperationException: Off the main thread.\n", text, StringComparison.Ordinal);
        Assert.Equal(0, boxes);
        Assert.Empty(rig.FatalErrorBoxes);
        Assert.Empty(rig.ErrorLines());
        Assert.Contains(
            "Critical Runtime An unhandled System.InvalidOperationException on another thread is ending the process.",
            GraphicsHarness.LogLines(run.LogTail!));

        // The test host survived, so the run went on and ended normally: the handler doesn't end the run itself.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Null(result.CrashReportPath);
    }

    [Fact]
    public void Invoked_FlushesTheLog()
    {
        // The handler flushes the logger after the report, so the log file has its lines before the process ends: the
        // game's sink sees one more flush from the handler than before it ran.
        using CrashRig rig = new();
        RecordingSink sink = new();
        (int Before, int After) flushes = (-1, -1);
        CrashGame game = new(rig)
        {
            OnInitialize = _ =>
            {
                UnhandledExceptionEventHandler handler = Assert.Single(rig.Added);
                int before = sink.Flushes;
                Thread thread = new(() => handler(AppDomain.CurrentDomain, new UnhandledExceptionEventArgs(new InvalidOperationException("Off the main thread."), isTerminating: true)));
                thread.Start();
                Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
                flushes = (before, sink.Flushes);
            },
        };

        _ = rig.Execute(game, rig.Options(o => o with { Logging = o.Logging with { AdditionalSinks = [sink] } }));

        Assert.Equal(flushes.Before + 1, flushes.After);
    }

    [Fact]
    public void Invoked_NotAnException_ReportedWrapped()
    {
        List<Exception> reported = [];
        OtherThreadCrashHandler handler = new(reported.Add, _ => { }, _ => { });

        handler.OnUnhandledException(null, new UnhandledExceptionEventArgs("a thrown string", isTerminating: true));

        RuntimeWrappedException wrapped = Assert.IsType<RuntimeWrappedException>(Assert.Single(reported));
        Assert.Equal("a thrown string", wrapped.WrappedException);
    }

    [Fact]
    public void Invoked_ReportThrows_DoesNotThrow()
    {
        OtherThreadCrashHandler handler = new(_ => throw new IOException("The disk is gone."), _ => { }, _ => { });

        handler.OnUnhandledException(null, new UnhandledExceptionEventArgs(new InvalidOperationException("x"), isTerminating: true));
    }

    [Fact]
    public void RegisterAndUnregister_EachOnce()
    {
        List<UnhandledExceptionEventHandler> added = [];
        List<UnhandledExceptionEventHandler> removed = [];
        OtherThreadCrashHandler handler = new(_ => { }, added.Add, removed.Add);

        handler.Unregister();
        handler.Register();
        handler.Register();
        handler.Unregister();
        handler.Unregister();

        UnhandledExceptionEventHandler registered = Assert.Single(added);
        Assert.Equal(registered, Assert.Single(removed));
        Assert.Equal(handler, registered.Target);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("startup failure")] // Initialize fails: exit 3
    [InlineData("crash")] // Initialize throws: exit 70
    public void Unregistered_AtExit(string ending)
    {
        using CrashRig rig = new();
        int registeredBeforePlatform = -1;
        int removedDuringRun = -1;
        CrashGame game = new(rig)
        {
            OnInitialize = _ =>
            {
                registeredBeforePlatform = rig.AddedAtPlatform;
                removedDuringRun = rig.Removed.Count;
            },
            InitializeResult = ending == "startup failure" ? Result.Failure(new EngineError(ErrorKind.Unavailable, "No.", 1)) : Result.Success,
            InitializeThrows = ending == "crash" ? new InvalidOperationException("The game broke.") : null,
        };

        (HostRunResult result, _) = rig.Execute(game, rig.Options());

        HostExitCode code = ending switch
        {
            "success" => HostExitCode.Success,
            "startup failure" => HostExitCode.StartupFailed,
            _ => HostExitCode.Crashed,
        };
        Assert.Equal(code, result.ExitCode);

        // Registered once, at Logging (before the platform step), kept for the whole run, and removed once at its end.
        UnhandledExceptionEventHandler registered = Assert.Single(rig.Added);
        Assert.Equal(1, registeredBeforePlatform);
        Assert.Equal(0, removedDuringRun);
        Assert.Equal(registered, Assert.Single(rig.Removed));
        Assert.IsType<OtherThreadCrashHandler>(registered.Target);
    }
}
