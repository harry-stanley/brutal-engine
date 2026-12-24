using System;
using System.Globalization;
using System.IO;
using BrutalEngine.Importers;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>
/// Prints and counts the problems that an asset verb finds in one folder (docs/design/asset-pipeline.md, section 4,
/// "Diagnostics").
/// </summary>
/// <remarks>
/// For one thread at a time. A diagnostic is counted before its line is written, and an exception of the writer, such as
/// that of a closed pipe, reaches the caller: the counts then have the line that got lost.
/// </remarks>
internal abstract class DiagnosticPrinter(bool warningsAsErrors)
{
    /// <summary>The code of a diagnostic that has none.</summary>
    private const string NoCode = "BEC0004";

    /// <summary>Creates a printer. Nothing is written yet.</summary>
    /// <param name="options">What is printed, and how.</param>
    /// <param name="stdout">Gets the lines of <see cref="DiagnosticsFormat.Json"/>, and nothing otherwise. Not disposed.</param>
    /// <param name="stderr">Gets the lines of <see cref="DiagnosticsFormat.Text"/>, and nothing otherwise. Not disposed.</param>
    /// <returns>The printer.</returns>
    public static DiagnosticPrinter Create(in DiagnosticPrinterOptions options, TextWriter stdout, TextWriter stderr) =>
        options.Format == DiagnosticsFormat.Json ? new JsonDiagnosticPrinter(options, stdout) : new TextDiagnosticPrinter(options, stderr);

    /// <summary>Gets how many errors there were, warnings included when they count as errors.</summary>
    /// <value>Each call of <see cref="Print"/> raises this, <see cref="Warnings"/> or, for an info, neither.</value>
    public int Errors { get; private set; }

    /// <summary>Gets how many warnings there were that don't count as errors.</summary>
    public int Warnings { get; private set; }

    /// <summary>Counts a problem and prints it.</summary>
    /// <param name="diagnostic">
    /// The problem. An undefined severity counts as an error, a null code is <c>BEC0004</c>, and a null message is empty.
    /// </param>
    public abstract void Print(in CookDiagnostic diagnostic);

    /// <summary>Prints how long a step took, when text has details.</summary>
    /// <param name="step">What was done, in a word or two.</param>
    /// <param name="duration">How long it took. Printed in milliseconds, rounded to a whole number.</param>
    public abstract void PrintTiming(string step, TimeSpan duration);

    /// <summary>Prints the last line, <c>BEC0001</c>, also when text has no infos. Call it once, after everything else.</summary>
    /// <param name="summary">What was cooked.</param>
    public abstract void PrintSummary(in CookSummary summary);

    /// <summary>Counts a diagnostic.</summary>
    /// <param name="severity">Its severity.</param>
    /// <returns>The severity to print, which is the one it was counted as.</returns>
    protected DiagnosticSeverity Count(DiagnosticSeverity severity)
    {
        switch (severity)
        {
            case DiagnosticSeverity.Info:
                return DiagnosticSeverity.Info;
            case DiagnosticSeverity.Warning when !warningsAsErrors:
                Warnings++;
                return DiagnosticSeverity.Warning;
            default:
                Errors++;
                return DiagnosticSeverity.Error;
        }
    }

    /// <summary>Makes the diagnostic of the last line.</summary>
    protected CookDiagnostic Describe(in CookSummary summary)
    {
        string message = $"cooked {Number(summary.Assets, "asset")} from {Number(summary.Sources, "source")} "
            + string.Create(CultureInfo.InvariantCulture, $"({summary.Imported} imported, {summary.FromCache} from the cache): ")
            + $"{Number(Errors, "error")}, {Number(Warnings, "warning")}";
        return new CookDiagnostic(
            new ImportDiagnostic { Severity = DiagnosticSeverity.Info, Code = "BEC0001", Message = message }, null, default, null);

        static string Number(int count, string noun) => string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");
    }

    /// <summary>Gives the word for a severity that <see cref="Count"/> returned.</summary>
    protected static string WordOf(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Info => "info",
        DiagnosticSeverity.Warning => "warning",
        _ => "error",
    };

    /// <summary>Gives the code to print.</summary>
    protected static string CodeOf(in CookDiagnostic diagnostic) => diagnostic.Diagnostic.Code ?? NoCode;

    /// <summary>Gives the file a diagnostic is about: its own, or else its source.</summary>
    /// <returns>The file, or null when there is none. <c>default(VfsPath)</c> is none.</returns>
    protected static VfsPath? FileOf(in CookDiagnostic diagnostic) =>
        diagnostic.Diagnostic.File is { IsDefault: false } own ? own
        : diagnostic.Source is { IsDefault: false } source ? source
        : null;

    /// <summary>Whether a file is in the folder that is cooked.</summary>
    protected static bool IsInFolder(VfsPath file) => string.Equals(file.Scheme, "res", StringComparison.Ordinal);

    /// <summary>Gives a file's path in the folder, or all of it when it isn't there.</summary>
    protected static string PathOf(VfsPath file) => IsInFolder(file) ? file.RelativePath : file.ToString();
}
