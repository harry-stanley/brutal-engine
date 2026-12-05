using System;
using System.Globalization;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Crash;

namespace BrutalEngine.Runtime.Tests.Crash;

/// <summary>
/// Crash report inputs with every variable field fixed (time, run id, versions, machine facts), so the report's text
/// can be compared byte for byte, and the expected text of each section.
/// </summary>
internal static class ReportFixture
{
    public static readonly DateTimeOffset Time = new(2026, 12, 6, 14, 2, 3, 456, TimeSpan.FromHours(13));

    public static StartupFacts Facts { get; } = new()
    {
        EngineVersion = "1.0.0-test+abc",
        OSDescription = "TestOS 1.0",
        OSArchitecture = "X64",
        FrameworkDescription = ".NET 11.0.0-test",
        ProcessorCount = 8,
    };

    public static GraphicsAdapterInfo Adapter { get; } = new()
    {
        Index = 0,
        Name = "Test GPU",
        Type = AdapterType.Discrete,
        Driver = "1.2.3",
        ApiVersion = "1.3.280",
        RejectionReasons = [],
    };

    /// <summary>A full input for <paramref name="exception"/>: window, adapter, 12 frame deltas, clock and log tail.</summary>
    public static CrashReportInput ForException(Exception exception)
    {
        var ring = new FrameTimingRing();
        for (int i = 1; i <= 12; i++)
        {
            ring.Add(TimeSpan.FromTicks((i * TimeSpan.TicksPerMillisecond) + 1_234)); // i.1234 ms
        }

        // 1 ms ticks at 60 Hz: 17 ms is one step, then 300 ms is clamped to 250 ms (one spiral) for 15 more.
        var clock = new FixedStepClock(new FrameLoopOptions(), 1_000, 0);
        _ = clock.Advance(17);
        _ = clock.Advance(317);

        var tail = new MemoryLogSink(16, 4_096);
        Log(tail, LogLevel.Information, "Runtime", Time, "Started.");
        Log(tail, LogLevel.Warning, "Graphics", Time.AddMilliseconds(1), "Héllo,\r\nwörld.");
        Log(tail, LogLevel.Critical, "Game", Time.AddSeconds(2), "Last line.");

        return new CrashReportInput
        {
            Options = new EngineOptions
            {
                Organization = "Org",
                Application = "App",
                ApplicationVersion = "2.5.0",
                Headless = HeadlessMode.Offscreen,
                Loop = new FrameLoopOptions { FixedUpdateRate = 60 },
            },
            Time = Time,
            RunId = "run-42",
            Step = HostStep.Running,
            Phase = HostPhase.Running,
            FrameNumber = 1_234_567,
            Exception = exception,
            Facts = Facts with { VideoDriver = "x11", WindowPixelSize = new WindowSize(1280, 720), Adapter = Adapter },
            FrameTimes = ring,
            Clock = clock,
            LogTail = tail,
            LogFilePath = "/home/user/.local/share/Org/App/logs/engine.log",
        };
    }

    /// <summary>A minimal input for a fatal error at the graphics device step: nothing after it exists.</summary>
    public static CrashReportInput ForError() => new()
    {
        Options = new EngineOptions { Organization = "Org", Application = "App" },
        Time = Time,
        RunId = "run-7",
        Step = HostStep.GraphicsDevice,
        Phase = HostPhase.Starting,
        FrameNumber = 0,
        Error = new HostFailure(HostStep.GraphicsDevice, new EngineError(ErrorKind.Unavailable, "No adapter.")),
        Facts = Facts,
        LogFileFault = new EngineError(ErrorKind.Io, "Disk full."),
    };

    public const string ExceptionHeader =
        "BrutalEngine crash report\n" +
        "Application: Org/App 2.5.0\n" +
        "Engine: BrutalEngine.Runtime 1.0.0-test+abc\n" +
        "Time: 2026-12-06T01:02:03.456Z   Run: run-42\n" +
        "Step: Running   Phase: Running   Frame: 1234567\n";

    public const string ExceptionSystem =
        "== System ==\n" +
        "OS: TestOS 1.0 (X64)\n" +
        ".NET: .NET 11.0.0-test\n" +
        "Processors: 8\n" +
        "Video driver: x11\n" +
        "Headless: Offscreen\n" +
        "Window pixel size: 1280x720\n" +
        "Graphics adapter: Test GPU, driver 1.2.3, API 1.3.280\n";

    public const string ExceptionFrameTimings =
        "== Frame timings ==\n" +
        "Last 12 frame deltas (ms, oldest first):\n" +
        "1.123 2.123 3.123 4.123 5.123 6.123 7.123 8.123 9.123 10.123\n" +
        "11.123 12.123\n" +
        "FixedUpdateRate: 60   SpiralCount: 1   StepCount: 16\n";

    public const string ExceptionLogTail =
        "== Log tail ==\n" +
        "2026-12-06T01:02:03.456Z INFO [Runtime] Started.\n" +
        "2026-12-06T01:02:03.457Z WARN [Graphics] Héllo,\nwörld.\n" + // a message's CRLF becomes LF
        "2026-12-06T01:02:05.456Z CRIT [Game] Last line.\n";

    public const string ExceptionLogFile =
        "== Log file ==\n" +
        "Path: /home/user/.local/share/Org/App/logs/engine.log\n";

    /// <summary>The expected exception report, with <paramref name="exceptionSection"/> in its place.</summary>
    public static string ExceptionReport(string exceptionSection) => string.Join(
        "\n",
        ExceptionHeader,
        exceptionSection,
        ExceptionSystem,
        ExceptionFrameTimings,
        ExceptionLogTail,
        ExceptionLogFile);

    /// <summary>Runs <paramref name="write"/> under a clone of the invariant culture with every symbol changed.</summary>
    public static string UnderProbeCulture(Func<string> write)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = "'";
        culture.DateTimeFormat.TimeSeparator = ".";
        culture.DateTimeFormat.DateSeparator = "/";
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            return write();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    public static void Log(MemoryLogSink sink, LogLevel level, string category, DateTimeOffset timestamp, string message)
    {
        sink.Write(new LogEntry
        {
            Level = level,
            Category = category,
            Timestamp = timestamp,
            ThreadId = 1,
            Message = Encoding.UTF8.GetBytes(message),
            CallerFilePath = "/src/Caller.cs", // never in the tail's lines
            CallerLineNumber = 12,
        });
    }
}
