using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Crash;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Crash;

public sealed class CrashReportWriterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a culture with every number, date and time symbol changed: the text must not move
    public void Exception_AllSections(bool probeCulture)
    {
        Exception exception = Thrown(); // a real stack trace and an inner exception
        CrashReportInput input = ReportFixture.ForException(exception);
        Assert.Equal(1, input.Clock!.SpiralCount);
        Assert.Equal(16, input.Clock.StepCount);

        string text = probeCulture ? ReportFixture.UnderProbeCulture(() => CrashReportWriter.Write(input)) : CrashReportWriter.Write(input);

        string exceptionSection = "== Exception ==\n" + exception.ToString().ReplaceLineEndings("\n") + "\n";
        Assert.Equal(ReportFixture.ExceptionReport(exceptionSection), text);
        Assert.Contains(" ---> System.FormatException: Inner.", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FatalError_AllSections(bool probeCulture)
    {
        CrashReportInput input = ReportFixture.ForError();

        string text = probeCulture ? ReportFixture.UnderProbeCulture(() => CrashReportWriter.Write(input)) : CrashReportWriter.Write(input);

        Assert.Equal(
            "BrutalEngine crash report\n" +
            "Application: Org/App\n" +
            "Engine: BrutalEngine.Runtime 1.0.0-test+abc\n" +
            "Time: 2026-12-06T01:02:03.456Z   Run: run-7\n" +
            "Step: GraphicsDevice   Phase: Starting   Frame: 0\n" +
            "\n" +
            "== Error ==\n" +
            "HostFailure { Step = GraphicsDevice, Error = Unavailable: No adapter. }\n" +
            "\n" +
            "== System ==\n" +
            "OS: TestOS 1.0 (X64)\n" +
            ".NET: .NET 11.0.0-test\n" +
            "Processors: 8\n" +
            "Video driver: (none)\n" +
            "Headless: None\n" +
            "Window pixel size: (none)\n" +
            "Graphics adapter: (none)\n" +
            "\n" +
            "== Frame timings ==\n" +
            "Last 0 frame deltas (ms, oldest first):\n" +
            "FixedUpdateRate: 60   SpiralCount: 0   StepCount: 0\n" +
            "\n" +
            "== Log tail ==\n" +
            "(none)\n" +
            "\n" +
            "== Log file ==\n" +
            "Path: (none)\n" +
            "Fault: Io: Disk full.\n",
            text);
    }

    [Fact]
    public void ToStringThrows_Fallback()
    {
        CrashReportInput input = ReportFixture.ForException(new ToStringThrowsException("Custom message."));

        string text = CrashReportWriter.Write(input);

        Assert.Equal(
            ReportFixture.ExceptionReport(
                "== Exception ==\n" +
                "BrutalEngine.Runtime.Tests.Crash.ToStringThrowsException\n" +
                "Message: Custom message.\n" +
                "ToString() threw System.NotSupportedException\n"),
            text);
    }

    [Fact]
    public void MessageAlsoThrows_Fallback()
    {
        CrashReportInput input = ReportFixture.ForException(new MessageAlsoThrowsException());

        string text = CrashReportWriter.Write(input);

        Assert.Equal(
            ReportFixture.ExceptionReport(
                "== Exception ==\n" +
                "BrutalEngine.Runtime.Tests.Crash.MessageAlsoThrowsException\n" +
                "Message: unreadable, reading it threw System.InvalidOperationException\n" +
                "ToString() threw System.NotSupportedException\n"),
            text);
    }

    [Fact]
    public void FailingSection_OneLine()
    {
        Exception exception = new InvalidOperationException("Boom.");
        CrashReportInput input = ReportFixture.ForException(exception);
        CrashReportWriter.Section[] sections = CrashReportWriter.StandardSections(input);
        Assert.Equal("== System ==", sections[2].Name);

        // The failing section has already appended part of its text: that part goes too.
        sections[2] = new CrashReportWriter.Section("== System ==", static (text, input) =>
        {
            _ = text.Append("== System ==\nOS: half");
            throw new FormatException("Broken\r\nfacts.");
        });

        string report = CrashReportWriter.Write(input, sections);

        Assert.Equal(
            string.Join(
                "\n",
                ReportFixture.ExceptionHeader,
                "== Exception ==\nSystem.InvalidOperationException: Boom.\n",
                "== System == failed: System.FormatException: Broken  facts.\n",
                ReportFixture.ExceptionFrameTimings,
                ReportFixture.ExceptionLogTail,
                ReportFixture.ExceptionLogFile),
            report);
    }

    [Fact]
    public void FailingSection_MessageThrows_NamesTheTypes()
    {
        CrashReportInput input = ReportFixture.ForError();
        CrashReportWriter.Section[] sections = CrashReportWriter.StandardSections(input);
        Assert.Equal("Header", sections[0].Name);
        sections[0] = new CrashReportWriter.Section("Header", static (_, _) => throw new MessageAlsoThrowsException());

        string report = CrashReportWriter.Write(input, sections);

        Assert.StartsWith(
            "Header failed: BrutalEngine.Runtime.Tests.Crash.MessageAlsoThrowsException " +
            "(reading its Message threw System.InvalidOperationException)\n\n== Error ==\n",
            report,
            StringComparison.Ordinal);
        Assert.EndsWith("Fault: Io: Disk full.\n", report, StringComparison.Ordinal);
    }

    [Fact]
    public void StandardSections_DocumentedOrder()
    {
        string[] forException = [.. CrashReportWriter.StandardSections(ReportFixture.ForException(new InvalidOperationException())).Select(s => s.Name)];
        string[] forError = [.. CrashReportWriter.StandardSections(ReportFixture.ForError()).Select(s => s.Name)];

        Assert.Equal(["Header", "== Exception ==", "== System ==", "== Frame timings ==", "== Log tail ==", "== Log file =="], forException);
        Assert.Equal(["Header", "== Error ==", "== System ==", "== Frame timings ==", "== Log tail ==", "== Log file =="], forError);
    }

    [Fact]
    public void LogTail_OldestFirstComplete()
    {
        // Both of the tail's limits are reached: 4 entries of 16 bytes fill its 64 bytes, after 6 were written.
        var tail = new MemoryLogSink(4, 64);
        for (int i = 1; i <= 6; i++)
        {
            ReportFixture.Log(tail, (LogLevel)(i % 6), "C", ReportFixture.Time.AddSeconds(i), $"Line {i} 123456789");
        }

        Assert.Equal(2, tail.DroppedCount);
        CrashReportInput input = ReportFixture.ForException(new InvalidOperationException()) with { LogTail = tail };

        string text = CrashReportWriter.Write(input);

        Assert.Contains(
            "\n\n== Log tail ==\n" +
            "2026-12-06T01:02:06.456Z WARN [C] Line 3 123456789\n" +
            "2026-12-06T01:02:07.456Z EROR [C] Line 4 123456789\n" +
            "2026-12-06T01:02:08.456Z CRIT [C] Line 5 123456789\n" +
            "2026-12-06T01:02:09.456Z TRCE [C] Line 6 123456789\n" +
            "\n== Log file ==\n",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void LogTail_EveryLevelToken()
    {
        var tail = new MemoryLogSink(8, 1_024);
        for (LogLevel level = LogLevel.Trace; level <= LogLevel.Critical; level++)
        {
            ReportFixture.Log(tail, level, "Cat", ReportFixture.Time, "m");
        }

        CrashReportInput input = ReportFixture.ForException(new InvalidOperationException()) with { LogTail = tail };

        string text = CrashReportWriter.Write(input);

        Assert.Contains(
            "== Log tail ==\n" +
            "2026-12-06T01:02:03.456Z TRCE [Cat] m\n" +
            "2026-12-06T01:02:03.456Z DBUG [Cat] m\n" +
            "2026-12-06T01:02:03.456Z INFO [Cat] m\n" +
            "2026-12-06T01:02:03.456Z WARN [Cat] m\n" +
            "2026-12-06T01:02:03.456Z EROR [Cat] m\n" +
            "2026-12-06T01:02:03.456Z CRIT [Cat] m\n\n",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void LogTail_EmptySink_None()
    {
        CrashReportInput input = ReportFixture.ForException(new InvalidOperationException()) with { LogTail = new MemoryLogSink(4, 64) };

        Assert.Contains("== Log tail ==\n(none)\n\n", CrashReportWriter.Write(input), StringComparison.Ordinal);
    }

    [Fact]
    public void LogFile_PathAndFault_BothLines()
    {
        CrashReportInput input = ReportFixture.ForException(new InvalidOperationException()) with
        {
            LogFileFault = new EngineError((ErrorKind)(-3), "Disk\r\nfull.", 28), // undefined kind, CRLF in the message
        };

        Assert.EndsWith(
            "== Log file ==\nPath: /home/user/.local/share/Org/App/logs/engine.log\nFault: -3: Disk\nfull. (native code 28)\n",
            ReportFixture.UnderProbeCulture(() => CrashReportWriter.Write(input)),
            StringComparison.Ordinal);
    }

    [Fact]
    public void FrameTimings_FullRing_Last120InLinesOfTen()
    {
        var ring = new FrameTimingRing();
        for (int i = 1; i <= 125; i++)
        {
            ring.Add(TimeSpan.FromTicks(i * TimeSpan.TicksPerMillisecond));
        }

        CrashReportInput input = ReportFixture.ForException(new InvalidOperationException()) with { FrameTimes = ring };

        string text = CrashReportWriter.Write(input);

        string values = string.Join(
            "\n",
            Enumerable.Range(0, 12).Select(row => string.Join(' ', Enumerable.Range(6 + (row * 10), 10).Select(ms => $"{ms}.000"))));
        Assert.Contains(
            "== Frame timings ==\nLast 120 frame deltas (ms, oldest first):\n" + values + "\nFixedUpdateRate: 60",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Write_UndefinedEnumValues_InvariantNumbers()
    {
        CrashReportInput input = ReportFixture.ForError() with
        {
            Step = (HostStep)(-5),
            Phase = (HostPhase)(-6),
            FrameNumber = -1,
            Options = new EngineOptions { Organization = "Org", Application = "App", Headless = (HeadlessMode)(-7) },
        };

        string text = ReportFixture.UnderProbeCulture(() => CrashReportWriter.Write(input));

        Assert.Contains("\nStep: -5   Phase: -6   Frame: -1\n", text, StringComparison.Ordinal);
        Assert.Contains("\nHeadless: -7\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_NullInput_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => CrashReportWriter.Write(null!));

        Assert.Equal("input", exception.ParamName);
    }

    [Fact]
    public void Write_NeitherExceptionNorError_Throws()
    {
        CrashReportInput input = ReportFixture.ForError() with { Error = null };

        ArgumentException exception = Assert.Throws<ArgumentException>(() => CrashReportWriter.Write(input));

        Assert.Equal("input", exception.ParamName);
        Assert.Contains("Exactly one of Exception and Error", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_BothExceptionAndError_Throws()
    {
        CrashReportInput input = ReportFixture.ForError() with { Exception = new InvalidOperationException() };

        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => CrashReportWriter.Write(input, CrashReportWriter.StandardSections(input)));

        Assert.Equal("input", exception.ParamName);
        Assert.Contains("Exactly one of Exception and Error", exception.Message, StringComparison.Ordinal);
    }

    private static InvalidOperationException Thrown()
    {
        try
        {
            try
            {
                throw new FormatException("Inner.");
            }
            catch (FormatException inner)
            {
                throw new InvalidOperationException("Outer.", inner);
            }
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
    }
}
