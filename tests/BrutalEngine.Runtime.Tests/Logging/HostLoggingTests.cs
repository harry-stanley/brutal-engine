using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Internal.Logging;
using BrutalEngine.Runtime.Tests.Lifecycle;
using BrutalEngine.Runtime.Tests.Minimised;
using BrutalEngine.Runtime.Tests.Rendering;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Logging;

public sealed class HostLoggingTests
{
    private const string FaultText = "RotatingFileLogSink failed";

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Options_SelectSinks(bool console, bool file)
    {
        using TempFolder folder = new();
        using MemoryStream output = new();
        using MemoryStream errors = new();
        RecordingSink first = new();
        RecordingSink second = new();
        LoggingOptions options = new()
        {
            Console = console,
            File = file,
            MemoryTailEntries = 7,
            MemoryTailBytes = 1000,
            AdditionalSinks = [first, second],
        };

        HostLogging logging = new(options, null, new ConsoleLogSinkOptions { Output = output, ErrorOutput = errors });
        LogCategory log = logging.Logger.CreateCategory("Test");
        log.Information($"before");
        logging.AttachFile(folder.Path);
        log.Information($"after");
        MemoryLogSink tail = logging.Tail;
        logging.Dispose();

        // The console gets every entry when on, and doesn't exist when off.
        Assert.Equal(console, logging.Console is not null);
        string written = Encoding.UTF8.GetString(output.ToArray());
        Assert.Equal(console ? 2 : 0, CountOf(written, "[Test] "));

        // The file gets both lines once each when on; with it off, attaching creates nothing.
        Assert.Equal(file, logging.File is not null);
        string path = Path.Join(folder.Path, "logs", "engine.log");
        if (file)
        {
            Assert.Equal(["[Test] before", "[Test] after"], TempFolder.ReadLog(path));
        }
        else
        {
            Assert.False(Directory.Exists(Path.Join(folder.Path, "logs")));
        }

        // The tail has the given capacities; each additional sink got every entry, once, in order.
        Assert.Equal((7, 1000), (tail.CapacityEntries, tail.CapacityBytes));
        Assert.Equal(["before", "after"], first.Messages);
        Assert.Equal(["before", "after"], second.Messages);
    }

    [Theory]
    [InlineData(LogLevel.Information, null, "information warning")]
    [InlineData(LogLevel.Warning, null, "warning")]
    [InlineData(LogLevel.Debug, null, "debug information warning")]
    [InlineData(LogLevel.Warning, LogLevel.Debug, "debug information warning")]
    [InlineData(LogLevel.Debug, LogLevel.Warning, "warning")]
    public void MinimumLevel_CommandLineOverOptions(LogLevel level, LogLevel? commandLine, string expected)
    {
        RecordingSink sink = new();
        HostLogging logging = new(new LoggingOptions { Console = false, File = false, MinimumLevel = level, AdditionalSinks = [sink] }, commandLine);
        LogCategory log = logging.Logger.CreateCategory("Test");
        log.Debug($"debug");
        log.Information($"information");
        log.Warning($"warning");
        logging.Dispose();

        Assert.Equal(expected, string.Join(' ', sink.Messages));
    }

    [Fact]
    public void AdditionalSinks_NotDisposed()
    {
        using TempFolder folder = new();
        using HostHarness harness = new() { Setup = platform => platform.UserDataDirectory = folder.Path };
        RecordingSink sink = new();

        HostRunResult result = harness.Run(
            new ProbeGame(harness) { OnInitialize = context => context.Logger.CreateCategory("Game").Information($"hello") },
            options => options with { Logging = new LoggingOptions { AdditionalSinks = [sink] } });

        // The host's logger wrote to the sink and flushed it when it was disposed, but never disposed it.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal("disposed", harness.LoggerState());
        Assert.Contains("hello", sink.Messages);
        Assert.True(sink.Flushes > 0);
        Assert.False(sink.Disposed);
    }

    [Theory]
    [InlineData(LogLevel.Debug, null)]
    [InlineData(LogLevel.Error, LogLevel.Debug)]
    public void Host_ForwardsLoggingOptions(LogLevel level, LogLevel? commandLine)
    {
        using TempFolder folder = new();
        using HostHarness harness = new() { Setup = platform => platform.UserDataDirectory = folder.Path };
        RecordingSink sink = new();
        EngineOptions options = harness.Options(o => o with
        {
            Logging = new LoggingOptions { Console = false, MinimumLevel = level, MemoryTailEntries = 9, MemoryTailBytes = 999, AdditionalSinks = [sink] },
        });
        HostRun run = new(
            new ProbeGame(harness) { OnInitialize = context => context.Logger.CreateCategory("Game").Debug($"debug line") },
            options,
            options.Backends.CreatePlatform!,
            logLevel: commandLine);

        HostRunResult result = run.Run();

        // The options reached the logger: no console, the file under the user data directory, the tail's capacities, the
        // sink, and the level (Debug from code, or the command line's Debug over Error from code; GameHost hands the
        // parsed --log-level to the run, EngineCommandLineTests' rows).
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        HostLogging logging = run.Logging!;
        Assert.Null(logging.Console);
        Assert.Equal((9, 999), (logging.Tail.CapacityEntries, logging.Tail.CapacityBytes));
        Assert.Equal([(LogLevel.Debug, "Game", "debug line")], sink.Entries.Where(entry => entry.Category == "Game"));
        Assert.Contains("[Game] debug line", TempFolder.ReadLog(Path.Join(folder.Path, "logs", "engine.log")));
    }

    [Fact]
    public void UserData_WritesFileUnderUserData()
    {
        string application = UniqueApplication();
        using TempFolder folder = new();
        using HostHarness harness = new() { Setup = platform => platform.UserDataDirectory = folder.Path };

        HostRunResult result = harness.Run(
            new ProbeGame(harness) { OnInitialize = context => context.Logger.CreateCategory("Game").Information($"hello") },
            options => options with { Application = application, Logging = new LoggingOptions { Console = false } });

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        List<string> lines = TempFolder.ReadLog(Path.Join(folder.Path, "logs", "engine.log"));
        Assert.Contains("[Game] hello", lines);
        Assert.DoesNotContain(lines, line => line.Contains(FaultText, StringComparison.Ordinal));
        Assert.False(Directory.Exists(FallbackDirectory(application)));
    }

    [Theory]
    [InlineData("no directory")]
    [InlineData("uncreatable directory")]
    public void UserDataDegraded_UsesFallbackDirectory(string route)
    {
        string application = UniqueApplication();
        using TempFolder folder = new();
        string blocker = Path.Join(folder.Path, "file");
        File.WriteAllText(blocker, "");
        using HostHarness harness = new()
        {
            Setup = platform =>
            {
                if (route == "no directory")
                {
                    platform.Inner.FailNextGetUserDataDirectory(new EngineError(ErrorKind.Io, "No home.", 2));
                }
                else
                {
                    platform.UserDataDirectory = Path.Join(blocker, "user");
                }
            },
        };
        try
        {
            HostRunResult result = harness.Run(
                new ProbeGame(harness) { OnInitialize = context => context.Logger.CreateCategory("Game").Information($"hello") },
                options => options with { Application = application, Logging = new LoggingOptions { Console = false } });

            // The run degraded, and its log (the degradation's warning, logged before the file existed, included) is in
            // <temp>/<Organization>/<Application>/logs.
            Assert.Equal(HostExitCode.Success, result.ExitCode);
            Assert.Equal(HostStep.UserData, Assert.Single(result.Degradations).Step);
            List<string> lines = TempFolder.ReadLog(Path.Join(FallbackDirectory(application), "logs", "engine.log"));
            Assert.Single(lines, line => line.StartsWith("[Runtime] There is no user data directory", StringComparison.Ordinal));
            Assert.Contains("[Game] hello", lines);
        }
        finally
        {
            if (Directory.Exists(FallbackDirectory(application)))
            {
                Directory.Delete(FallbackDirectory(application), recursive: true);
            }
        }
    }

    [Fact]
    public void SinkFault_ReportedOnce()
    {
        using TempFolder folder = new();

        // logs is a file, so the file sink can't create its directory, on any OS: it starts faulted.
        File.WriteAllText(Path.Join(folder.Path, "logs"), "");
        using HostHarness harness = new() { Setup = platform => platform.UserDataDirectory = folder.Path };
        RecordingSink sink = new();

        HostRunResult result = harness.Run(
            new ProbeGame(harness) { OnInitialize = context => context.Logger.CreateCategory("Game").Information($"hello") },
            options => options with { Logging = new LoggingOptions { AdditionalSinks = [sink] } });

        // The fault was reported once when the file was attached and once at exit, as the last line; the exit code is
        // the run's own.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Empty(result.Degradations);
        List<(LogLevel Level, string Category, string Message)> reports = [.. sink.Entries.Where(entry => entry.Message.Contains(FaultText, StringComparison.Ordinal))];
        Assert.Equal([(LogLevel.Warning, "Runtime"), (LogLevel.Error, "Runtime")], reports.Select(entry => (entry.Level, entry.Category)));
        Assert.Equal(reports[1], sink.Entries[^1]);
        Assert.Contains(Path.Join(folder.Path, "logs"), reports[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExitOrder()
    {
        using TempFolder folder = new();
        using HostHarness harness = new() { Setup = platform => platform.UserDataDirectory = folder.Path };
        RecordingSink sink = new();
        EngineOptions options = harness.Options(o => o with { Logging = new LoggingOptions { AdditionalSinks = [sink] } });
        HostRun run = new(new ProbeGame(harness), options, options.Backends.CreatePlatform!);
        sink.OnFlush = () => harness.Journal.Add("logger flush, " + SinkStates(run));

        _ = run.Run();

        // The platform was disposed with the logger alive; the logger's flush at its disposal came last, with the host's
        // sinks still open; they were disposed after it, the additional sink never.
        Assert.StartsWith("dispose platform, world disposed, logger alive", harness.Journal[^2], StringComparison.Ordinal);
        Assert.Equal("logger flush, console alive, file alive", harness.Journal[^1]);
        Assert.Equal("disposed", harness.LoggerState());
        Assert.Equal("console disposed, file disposed", SinkStates(run));
        Assert.False(sink.Disposed);
    }

    [Fact]
    public void ExitOrder_GpuTimeoutAbandonsPlatform()
    {
        using GraphicsHarness harness = new();
        RecordingSink sink = new();
        LoopProbe probe = new(harness, "p")
        {
            OnEnd = frame =>
            {
                if (frame.FrameNumber == 0)
                {
                    harness.Backend.Script.FailNext(FakeBackendOperation.WaitForFrame, new EngineError(ErrorKind.Timeout, "The fence wait ran out of time.", -4));
                }
            },
        };
        EngineOptions options = harness.Options(o => o with { FrameLimit = 3, Logging = new LoggingOptions { AdditionalSinks = [sink] } });
        HostRun run = new(new GraphicsGame(harness, probe), options, (platformOptions, _) => harness.CreatePlatform(platformOptions), harness.CreateBackend);
        sink.OnFlush = () => harness.Journal.Add("logger flush, " + SinkStates(run));
        GraphicsDevice? graphics = null;
        try
        {
            HostRunResult result = run.Run();
            graphics = harness.Context!.Graphics;

            // The GPU timeout abandoned the platform (never disposed); the logger was still flushed and disposed last,
            // then the host's sinks.
            Assert.Equal(ErrorKind.Timeout, result.Failure!.Value.Error.Kind);
            Assert.DoesNotContain(harness.Journal, entry => entry.StartsWith("dispose platform", StringComparison.Ordinal));
            Assert.Equal("logger flush, console alive, file alive", harness.Journal[^1]);
            Assert.Equal("console disposed, file disposed", SinkStates(run));
            Assert.False(sink.Disposed);
        }
        finally
        {
            // The host abandoned the device: free its memory.
            graphics?.Dispose();
        }
    }

    // Whether the run's console and file sinks are still usable.
    private static string SinkStates(HostRun run)
    {
        HostLogging logging = run.Logging!;
        string console;
        try
        {
            logging.Console!.Flush();
            console = "alive";
        }
        catch (ObjectDisposedException)
        {
            console = "disposed";
        }

        return $"console {console}, file {(logging.File!.IsDisposed ? "disposed" : "alive")}";
    }

    private static int CountOf(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // An application name no other row or run uses, so the fallback folder is this row's alone.
    private static string UniqueApplication() => "LoggingTests-" + Guid.NewGuid().ToString("N");

    private static string FallbackDirectory(string application) => Path.Join(Path.GetTempPath(), "BrutalEngine", application);
}
