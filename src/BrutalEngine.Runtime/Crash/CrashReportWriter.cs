using System;
using System.Globalization;
using System.Text;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Platform;

namespace BrutalEngine.Runtime.Crash;

/// <summary>
/// Turns a <see cref="CrashReportInput"/> into the crash report's UTF-8 text (docs/design/runtime.md section 6): the
/// header, <c>== Exception ==</c> or <c>== Error ==</c>, <c>== System ==</c>, <c>== Frame timings ==</c>,
/// <c>== Log tail ==</c> and <c>== Log file ==</c>, separated by blank lines.
/// </summary>
/// <remarks>
/// <para>
/// Each section is built in its own guard, so a failing section never stops the report: if
/// <see cref="Exception.ToString"/> throws, the exception section holds the exception's type name, its message (or,
/// if reading that throws too, a note naming that exception's type), and a line saying <c>ToString()</c> threw, with
/// that exception's type; any other failing section is replaced by one line naming the section and the failure.
/// </para>
/// <para>
/// Numbers and times are culture-invariant, an undefined enum value is written as its number, and lines end with
/// <c>\n</c>. Formats only what it is given: no I/O, no platform or device call. Allocates (the crash path may).
/// Thread-safe for different inputs; reading a frame ring or clock while the main thread updates it isn't
/// synchronised.
/// </para>
/// </remarks>
internal static class CrashReportWriter
{
    private const int DeltasPerLine = 10;

    /// <summary>Builds one section's text, appending it to the report.</summary>
    /// <param name="text">The report so far.</param>
    /// <param name="input">The report's input.</param>
    internal delegate void SectionBuilder(StringBuilder text, CrashReportInput input);

    /// <summary>Writes the report's text.</summary>
    /// <param name="input">What to report.</param>
    /// <returns>The report's text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Neither or both of <see cref="CrashReportInput.Exception"/> and
    /// <see cref="CrashReportInput.Error"/> are set.</exception>
    public static string Write(CrashReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Write(input, StandardSections(input));
    }

    /// <summary>The report's sections in their documented order, for <paramref name="input"/>'s kind of failure.</summary>
    /// <param name="input">What to report.</param>
    /// <returns>A new array of the sections.</returns>
    internal static Section[] StandardSections(CrashReportInput input) =>
    [
        new("Header", AppendHeader),
        input.Exception is null ? new("== Error ==", AppendError) : new("== Exception ==", AppendException),
        new("== System ==", AppendSystem),
        new("== Frame timings ==", AppendFrameTimings),
        new("== Log tail ==", AppendLogTail),
        new("== Log file ==", AppendLogFile),
    ];

    /// <summary>Writes the report's text from <paramref name="sections"/>, each in its own guard.</summary>
    /// <param name="input">What to report.</param>
    /// <param name="sections">The sections, in order.</param>
    /// <returns>The report's text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Neither or both of <see cref="CrashReportInput.Exception"/> and
    /// <see cref="CrashReportInput.Error"/> are set.</exception>
    internal static string Write(CrashReportInput input, ReadOnlySpan<Section> sections)
    {
        ArgumentNullException.ThrowIfNull(input);
        if ((input.Exception is null) == (input.Error is null))
        {
            throw new ArgumentException("Exactly one of Exception and Error must be set.", nameof(input));
        }

        var text = new StringBuilder(8 * 1024);
        foreach (Section section in sections)
        {
            if (text.Length > 0)
            {
                _ = text.Append('\n');
            }

            int start = text.Length;
            try
            {
                section.Build(text, input);
            }
            catch (Exception failure)
            {
                // The crash path must not throw: whatever failed, drop the section's partial text and name the failure.
                text.Length = start;
                _ = text.Append(section.Name).Append(" failed: ").Append(Describe(failure)).Append('\n');
            }
        }

        return text.ToString();
    }

    private static void AppendHeader(StringBuilder text, CrashReportInput input)
    {
        EngineOptions options = input.Options;
        _ = text.Append("BrutalEngine crash report\n")
            .Append("Application: ").Append(options.Organization).Append('/').Append(options.Application);
        _ = options.ApplicationVersion is null ? text : text.Append(' ').Append(options.ApplicationVersion);
        _ = text.Append("\nEngine: BrutalEngine.Runtime ").Append(input.Facts.EngineVersion)
            .Append("\nTime: ").Append(Timestamp(input.Time)).Append("   Run: ").Append(input.RunId)
            .Append("\nStep: ").Append(Name(input.Step)).Append("   Phase: ").Append(Name(input.Phase))
            .Append("   Frame: ").Append(Invariant(input.FrameNumber)).Append('\n');
    }

    private static void AppendException(StringBuilder text, CrashReportInput input)
    {
        Exception exception = input.Exception!;
        _ = text.Append("== Exception ==\n");
        string body;
        try
        {
            body = exception.ToString();
        }
        catch (Exception failure)
        {
            // A game exception type can override ToString (or Message) and throw from it.
            string message;
            try
            {
                message = exception.Message;
            }
            catch (Exception messageFailure)
            {
                message = "unreadable, reading it threw " + TypeName(messageFailure);
            }

            _ = text.Append(TypeName(exception)).Append("\nMessage: ").Append(message.ReplaceLineEndings("\n"))
                .Append("\nToString() threw ").Append(TypeName(failure)).Append('\n');
            return;
        }

        _ = text.Append(body.ReplaceLineEndings("\n")).Append('\n');
    }

    private static void AppendError(StringBuilder text, CrashReportInput input) =>
        _ = text.Append("== Error ==\n").Append(input.Error!.Value.ToString().ReplaceLineEndings("\n")).Append('\n');

    private static void AppendSystem(StringBuilder text, CrashReportInput input)
    {
        StartupFacts facts = input.Facts;
        _ = text.Append("== System ==\nOS: ").Append(facts.OSDescription).Append(" (").Append(facts.OSArchitecture)
            .Append(")\n.NET: ").Append(facts.FrameworkDescription)
            .Append("\nProcessors: ").Append(Invariant(facts.ProcessorCount))
            .Append("\nVideo driver: ").Append(facts.VideoDriver ?? "(none)")
            .Append("\nHeadless: ").Append(Name(input.Options.Headless))
            .Append("\nWindow pixel size: ");
        WindowSize? size = facts.WindowPixelSize;
        _ = size is { } pixels
            ? text.Append(Invariant(pixels.Width)).Append('x').Append(Invariant(pixels.Height))
            : text.Append("(none)");
        _ = text.Append("\nGraphics adapter: ");
        _ = facts.Adapter is { } adapter
            ? text.Append(adapter.Name).Append(", driver ").Append(adapter.Driver).Append(", API ").Append(adapter.ApiVersion)
            : text.Append("(none)");
        _ = text.Append('\n');
    }

    private static void AppendFrameTimings(StringBuilder text, CrashReportInput input)
    {
        var deltas = new TimeSpan[FrameTimingRing.Capacity];
        int count = input.FrameTimes?.CopyTo(deltas) ?? 0;
        _ = text.Append("== Frame timings ==\nLast ").Append(Invariant(count)).Append(" frame deltas (ms, oldest first):");
        for (int i = 0; i < count; i++)
        {
            _ = text.Append(i % DeltasPerLine == 0 ? '\n' : ' ')
                .Append(deltas[i].TotalMilliseconds.ToString("0.000", CultureInfo.InvariantCulture));
        }

        _ = text.Append("\nFixedUpdateRate: ").Append(Invariant(input.Options.Loop.FixedUpdateRate))
            .Append("   SpiralCount: ").Append(Invariant(input.Clock?.SpiralCount ?? 0))
            .Append("   StepCount: ").Append(Invariant(input.Clock?.StepCount ?? 0)).Append('\n');
    }

    private static void AppendLogTail(StringBuilder text, CrashReportInput input)
    {
        _ = text.Append("== Log tail ==\n");
        MemoryLogSink? tail = input.LogTail;
        int count = 0;
        MemoryLogRecord[] records = [];
        if (tail is not null)
        {
            // Buffers of the sink's full capacity always receive every entry it holds.
            records = new MemoryLogRecord[tail.CapacityEntries];
            count = tail.CopyTo(records, new byte[tail.CapacityBytes]);
        }

        if (count == 0)
        {
            _ = text.Append("(none)\n");
        }

        foreach (MemoryLogRecord record in records.AsSpan(0, count))
        {
            _ = text.Append(Timestamp(record.Timestamp)).Append(' ').Append(LevelToken(record.Level))
                .Append(" [").Append(record.Category).Append("] ")
                .Append(Encoding.UTF8.GetString(record.Message.Span).ReplaceLineEndings("\n")).Append('\n');
        }
    }

    private static void AppendLogFile(StringBuilder text, CrashReportInput input)
    {
        _ = text.Append("== Log file ==\nPath: ").Append(input.LogFilePath ?? "(none)").Append('\n');
        _ = input.LogFileFault is { } fault
            ? text.Append("Fault: ").Append(Name(fault.Kind)).Append(": ").Append(fault.Message.ReplaceLineEndings("\n"))
                .Append(fault.NativeCode == 0 ? "" : " (native code " + Invariant(fault.NativeCode) + ")").Append('\n')
            : text;
    }

    // One line: the failure's type and message, or a note if reading the message throws too.
    private static string Describe(Exception failure)
    {
        try
        {
            return TypeName(failure) + ": " + failure.Message.Replace('\r', ' ').Replace('\n', ' ');
        }
        catch (Exception messageFailure)
        {
            return TypeName(failure) + " (reading its Message threw " + TypeName(messageFailure) + ")";
        }
    }

    private static string TypeName(Exception exception)
    {
        Type type = exception.GetType();
        return type.FullName ?? type.Name;
    }

    // ISO 8601 in UTC with milliseconds, as the log lines write it.
    private static string Timestamp(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fff'Z'", CultureInfo.InvariantCulture);

    private static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);

    // Enum formatting ignores the format provider, so an undefined value is written as its invariant number.
    private static string Name<TEnum>(TEnum value)
        where TEnum : struct, Enum => Enum.IsDefined(value)
        ? value.ToString()
        : Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);

    private static string LevelToken(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRCE",
        LogLevel.Debug => "DBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "EROR",
        _ => "CRIT", // the memory sink holds nothing above Critical
    };

    /// <summary>One section of the report.</summary>
    /// <param name="Name">The section's heading (<c>Header</c> for the lines before the first heading), used in the
    /// line that replaces it when it fails.</param>
    /// <param name="Build">Appends the section's text, heading included.</param>
    internal readonly record struct Section(string Name, SectionBuilder Build);
}
