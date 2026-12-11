using System;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;

namespace BrutalEngine.Runtime.Crash;

/// <summary>
/// The stages of the crash path that don't touch the run's services (docs/design/runtime.md section 6, "Each stage is
/// guarded on its own"): the report's text and its write into the crash folder, the crash's message box, and a guard
/// for the host's own stages. None of them throws.
/// </summary>
/// <remarks>
/// <para>
/// A stage that fails is reported in one line on standard error (the write itself guarded), and, for the report, at
/// <see cref="LogLevel.Error"/> in the log too; the run's exit code doesn't depend on it.
/// </para>
/// <para>
/// One per run. <see cref="WriteReport"/> may be called from any thread (the other-thread handler does); the rest is
/// called on the main thread. Allocates (the crash path may).
/// </para>
/// </remarks>
internal sealed class CrashBoundary
{
    /// <summary>The crash message box's text when there is no report.</summary>
    public const string NoReportMessage = "No crash report could be written; see the log.";

    private readonly EngineOptions _options;
    private readonly FatalErrorReporter _boxes;
    private readonly TextWriter _standardError;

    /// <summary>Creates the run's crash boundary.</summary>
    /// <param name="options">The run's options: its crash report settings, organisation and application.</param>
    /// <param name="boxes">The message-box rule the fatal-error path uses too.</param>
    /// <param name="standardError">Where each failed stage's line goes.</param>
    public CrashBoundary(EngineOptions options, FatalErrorReporter boxes, TextWriter standardError)
    {
        _options = options;
        _boxes = boxes;
        _standardError = standardError;
    }

    /// <summary>
    /// The directory a run without a user data directory uses for its log file and crash reports:
    /// <c>&lt;temp&gt;/&lt;Organization&gt;/&lt;Application&gt;</c> (docs/design/runtime.md section 7).
    /// </summary>
    /// <param name="options">The run's options.</param>
    /// <returns>The fallback directory.</returns>
    public static string FallbackDirectory(EngineOptions options) => Path.Join(Path.GetTempPath(), options.Organization, options.Application);

    /// <summary>
    /// Builds the report's text from <paramref name="input"/> and writes it into the crash folder of
    /// <paramref name="userDataDirectory"/>, or of the fallback directory when that is <see langword="null"/>, then keeps
    /// only the newest <see cref="CrashReportOptions.MaxReports"/> reports there.
    /// </summary>
    /// <param name="input">Gathers the report's input; called inside the stage's guard.</param>
    /// <param name="userDataDirectory">The run's user data directory, or <see langword="null"/> without one.</param>
    /// <param name="log">The host's log category, for the written path and the failure reasons.</param>
    /// <returns>
    /// The report's full path once the file was written (also when trimming the old reports failed afterwards, which is
    /// reported); <see langword="null"/> when reports are disabled, or the text or the write failed, with the reason on
    /// standard error and in the log.
    /// </returns>
    public string? WriteReport(Func<CrashReportInput> input, string? userDataDirectory, LogCategory log)
    {
        if (!_options.CrashReports.Enabled)
        {
            Fail("No crash report was written: crash reports are turned off (EngineOptions.CrashReports.Enabled is false).", log);
            return null;
        }

        string directory;
        string fileName;
        string text;
        try
        {
            CrashReportInput report = input();
            text = CrashReportWriter.Write(report);
            directory = Path.Join(userDataDirectory ?? FallbackDirectory(_options), CrashReportStore.FolderName);
            fileName = CrashReportStore.FileName(report.Time, report.RunId);
        }
#pragma warning disable CA1031 // The crash path must not throw (docs/design/runtime.md section 6): the stage's failure is reported instead.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail($"The crash report couldn't be written: building it threw {Describe(exception)}", log);
            return null;
        }

        Result<string> written = CrashReportStore.Write(directory, fileName, text);
        if (!written.TryGetValue(out string? path))
        {
            Fail($"The crash report couldn't be written: {written.Error.Message}", log);
            return null;
        }

        Guard("Logging the crash report's path", () => log.Information($"Crash report written to '{path}'."));
        if (CrashReportStore.Trim(directory, Path.GetFileName(path), _options.CrashReports.MaxReports).TryGetError(out EngineError trimError))
        {
            Fail($"Old crash reports couldn't be removed: {trimError.Message}", log);
        }

        return path;
    }

    /// <summary>
    /// Shows the crash's message box by the rule of <see cref="FatalErrorReporter"/>, unless
    /// <see cref="CrashReportOptions.ShowMessageBox"/> is off: an error box titled "&lt;Application&gt; stopped
    /// unexpectedly", with the report's path or <see cref="NoReportMessage"/>. A failed or throwing box is ignored after
    /// a line on standard error.
    /// </summary>
    /// <param name="reportPath">The report's path, or <see langword="null"/> when there is none.</param>
    /// <param name="livePlatform">The platform, if it started and isn't disposed or being disposed; otherwise <see langword="null"/>.</param>
    public void ShowBox(string? reportPath, IPlatform? livePlatform)
    {
        if (_options.CrashReports.ShowMessageBox)
        {
            Guard("Showing the crash's message box", () => _boxes.ShowBox(
                $"{_options.Application} stopped unexpectedly",
                reportPath ?? NoReportMessage,
                livePlatform,
                reason => WriteError($"The crash's message box failed: {reason}")));
        }
    }

    /// <summary>Runs one of the host's crash-path stages; an exception from it becomes a line on standard error.</summary>
    /// <param name="stage">What the stage does, for the line.</param>
    /// <param name="action">The stage.</param>
    public void Guard(string stage, Action action)
    {
        try
        {
            action();
        }
#pragma warning disable CA1031 // The crash path must not throw (docs/design/runtime.md section 6): the stage's failure is reported instead.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            WriteError($"{stage} failed on the crash path: {Describe(exception)}");
        }
    }

    // A failed stage of the report: a line on standard error, then the same line in the log.
    private void Fail(string reason, LogCategory log)
    {
        WriteError(reason);
        Guard("Logging why there is no crash report", () => log.Error($"{reason}"));
    }

    // One line on standard error; a writer that throws loses the line, nothing more.
    private void WriteError(string line)
    {
        try
        {
            _standardError.WriteLine(line);
        }
#pragma warning disable CA1031 // Standard error is the last place a failure can go: if writing to it throws, the line is lost on purpose.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    // The exception's type and message on one line, or its type alone when reading the message throws too.
    private static string Describe(Exception exception)
    {
        string type = exception.GetType().FullName ?? exception.GetType().Name;
        try
        {
            return type + ": " + exception.Message.ReplaceLineEndings(" ");
        }
#pragma warning disable CA1031 // A game exception's Message can throw; the line then names the type only.
        catch (Exception)
#pragma warning restore CA1031
        {
            return type;
        }
    }
}
