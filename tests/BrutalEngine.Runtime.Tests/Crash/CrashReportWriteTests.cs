using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Core.Logging;
using BrutalEngine.Runtime.Crash;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Tests.Logging;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Crash;

/// <summary>
/// <see cref="CrashBoundary.WriteReport"/>, the one write path of every report (docs/design/runtime.md section 6,
/// "Location" and "Each stage is guarded on its own"): the crash folder of the user data directory or the fallback, the
/// retention of <see cref="CrashReportOptions.MaxReports"/>, and each failure as a line on standard error and in the log.
/// </summary>
public sealed class CrashReportWriteTests : IDisposable
{
    // The fixture's time, 2026-12-06T01:02:03.456Z, and run id.
    private const string FileName = "crash-20261206-010203-run-42.txt";

    private readonly string _userData = Directory.CreateTempSubdirectory("brutal-crash-write-").FullName;
    private readonly StringWriter _error = new();
    private readonly RecordingSink _sink = new();
    private readonly Logger _logger;

    public CrashReportWriteTests() => _logger = new Logger(new LoggerOptions { Sinks = [_sink] });

    public void Dispose()
    {
        _logger.Dispose();
        Directory.Delete(_userData, recursive: true);
    }

    [Fact]
    public void WriteReport_WritesTheTextAndLogsThePath()
    {
        CrashReportInput input = ReportFixture.ForException(new InvalidOperationException("The game broke."));

        string? path = Boundary(new CrashReportOptions()).WriteReport(() => input, _userData, Log);

        Assert.Equal(Path.Join(_userData, "crashes", FileName), path);
        Assert.Equal(CrashReportWriter.Write(input), File.ReadAllText(path!));
        Assert.Equal([(LogLevel.Information, $"Crash report written to '{path}'.")], Entries());
        Assert.Empty(_error.ToString());
    }

    [Fact]
    public void WriteReport_Disabled_NoFileAndTheReason()
    {
        string? path = Boundary(new CrashReportOptions { Enabled = false }).WriteReport(Input, _userData, Log);

        const string Reason = "No crash report was written: crash reports are turned off (EngineOptions.CrashReports.Enabled is false).";
        Assert.Null(path);
        Assert.False(Directory.Exists(Path.Join(_userData, "crashes")));
        Assert.Equal(Reason + Environment.NewLine, _error.ToString());
        Assert.Equal([(LogLevel.Error, Reason)], Entries());
    }

    [Fact]
    public void WriteReport_Unwritable_NullAndTheReason()
    {
        File.WriteAllText(Path.Join(_userData, "crashes"), "");

        string? path = Boundary(new CrashReportOptions()).WriteReport(Input, _userData, Log);

        Assert.Null(path);
        (LogLevel level, string message) = Assert.Single(Entries());
        Assert.Equal(LogLevel.Error, level);
        Assert.StartsWith($"The crash report couldn't be written: Writing '{Path.Join(_userData, "crashes", FileName)}' failed: ", message, StringComparison.Ordinal);
        Assert.Equal(message + Environment.NewLine, _error.ToString());
    }

    [Fact]
    public void WriteReport_InputThrows_NullAndTheReason()
    {
        string? path = Boundary(new CrashReportOptions()).WriteReport(() => throw new InvalidOperationException("The clock broke."), _userData, Log);

        const string Reason = "The crash report couldn't be written: building it threw System.InvalidOperationException: The clock broke.";
        Assert.Null(path);
        Assert.False(Directory.Exists(Path.Join(_userData, "crashes")));
        Assert.Equal(Reason + Environment.NewLine, _error.ToString());
        Assert.Equal([(LogLevel.Error, Reason)], Entries());
    }

    [Fact]
    public void WriteReport_NoUserData_FallbackDirectory()
    {
        // An application name of the row's own, so no other run shares the fallback directory.
        EngineOptions options = new() { Organization = "BrutalEngine", Application = "WriteFallback-" + Guid.NewGuid().ToString("N")[..12] };
        string fallback = CrashBoundary.FallbackDirectory(options);
        try
        {
            string? path = new CrashBoundary(options, Reporter(options), _error).WriteReport(Input, null, Log);

            Assert.Equal(Path.Join(Path.GetTempPath(), "BrutalEngine", options.Application, "crashes", FileName), path);
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(fallback))
            {
                Directory.Delete(fallback, recursive: true);
            }
        }
    }

    [Fact]
    public void WriteReport_KeepsMaxReports()
    {
        string crashes = Directory.CreateDirectory(Path.Join(_userData, "crashes")).FullName;
        foreach (string name in (string[])["crash-20250101-000000-a.txt", "crash-20250102-000000-b.txt", "crash-20250103-000000-c.txt"])
        {
            File.WriteAllText(Path.Join(crashes, name), name);
        }

        _ = Boundary(new CrashReportOptions { MaxReports = 2 }).WriteReport(Input, _userData, Log);

        Assert.Equal(["crash-20250103-000000-c.txt", FileName], Directory.GetFiles(crashes).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void WriteReport_SameSecondTwice_KeepsTheSecondReport()
    {
        // Two reports of one run in one second: the second gets the -2 name, and retention keeps it, not the first.
        CrashReportInput input = Input();
        CrashBoundary boundary = Boundary(new CrashReportOptions { MaxReports = 1 });

        string? first = boundary.WriteReport(() => input, _userData, Log);
        string? second = boundary.WriteReport(() => input, _userData, Log);

        string crashes = Path.Join(_userData, "crashes");
        Assert.Equal(Path.Join(crashes, FileName), first);
        Assert.Equal(Path.Join(crashes, "crash-20261206-010203-run-42-2.txt"), second);
        Assert.Equal(["crash-20261206-010203-run-42-2.txt"], Directory.GetFiles(crashes).Select(Path.GetFileName));
        Assert.Equal(CrashReportWriter.Write(input), File.ReadAllText(second!));
        Assert.Empty(_error.ToString());
    }

    [Fact]
    public void WriteReport_TrimFails_PathKeptAndTheReason()
    {
        // On Windows a read-only old report can't be deleted; elsewhere nothing makes only the trim fail, so the row
        // checks there that a normal trim reports nothing.
        string crashes = Directory.CreateDirectory(Path.Join(_userData, "crashes")).FullName;
        string old = Path.Join(crashes, "crash-20250101-000000-a.txt");
        File.WriteAllText(old, "old");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(old, FileAttributes.ReadOnly);
        }

        try
        {
            string? path = Boundary(new CrashReportOptions { MaxReports = 1 }).WriteReport(Input, _userData, Log);

            Assert.Equal(Path.Join(crashes, FileName), path);
            List<string> errors = [.. _error.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)];
            if (OperatingSystem.IsWindows())
            {
                Assert.StartsWith($"Old crash reports couldn't be removed: Removing old crash reports from '{crashes}' failed: ", Assert.Single(errors), StringComparison.Ordinal);
                Assert.Contains((LogLevel.Error, errors[0]), Entries());
            }
            else
            {
                Assert.Empty(errors);
                Assert.False(File.Exists(old));
            }
        }
        finally
        {
            if (File.Exists(old))
            {
                File.SetAttributes(old, FileAttributes.Normal);
            }
        }
    }

    [Fact]
    public void Guard_StageThrows_LineOnStandardErrorAndReturns()
    {
        CrashBoundary boundary = Boundary(new CrashReportOptions());

        boundary.Guard("Flushing the log", () => throw new IOException("The disk is gone."));
        boundary.Guard("Nothing", () => { });

        Assert.Equal("Flushing the log failed on the crash path: System.IO.IOException: The disk is gone." + Environment.NewLine, _error.ToString());
    }

    [Fact]
    public void StandardErrorThrows_StagesStillReturn()
    {
        EngineOptions options = new() { Organization = "Org", Application = "App", CrashReports = new CrashReportOptions { Enabled = false } };
        CrashBoundary boundary = new(options, Reporter(options), new ThrowingWriter());

        boundary.Guard("Flushing the log", () => throw new IOException("The disk is gone."));
        Assert.Null(boundary.WriteReport(Input, _userData, Log));
        Assert.Equal(LogLevel.Error, Assert.Single(Entries()).Level);
    }

    private LogCategory Log => _logger.CreateCategory("Runtime");

    private static CrashReportInput Input() => ReportFixture.ForException(new InvalidOperationException("The game broke."));

    private static FatalErrorReporter Reporter(EngineOptions options) =>
        new(options, _ => null, (_, _) => throw new InvalidOperationException("No box is shown here."));

    private CrashBoundary Boundary(CrashReportOptions crashReports)
    {
        EngineOptions options = new() { Organization = "Org", Application = "App", CrashReports = crashReports };
        return new CrashBoundary(options, Reporter(options), _error);
    }

    private List<(LogLevel Level, string Message)> Entries() => [.. _sink.Entries.Select(entry => (entry.Level, entry.Message))];
}

/// <summary>A standard error whose writes throw.</summary>
internal sealed class ThrowingWriter : StringWriter
{
    public override void Write(char value) => throw new IOException("Standard error is closed.");

    public override void Write(string? value) => throw new IOException("Standard error is closed.");

    public override void WriteLine(string? value) => throw new IOException("Standard error is closed.");
}
