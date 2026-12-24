using System;
using System.Globalization;
using System.IO;
using System.Text;
using BrutalEngine.Importers;

namespace BrutalEngine.Cook.Assets;

/// <summary>
/// Prints for people and build logs, on standard error, in the form that MSBuild gives its own errors, so that IDEs and CI
/// find the file and the line. One diagnostic is one line, whatever is in its path and its message; only the stack of an
/// exception has more, each indented. The id of an asset isn't shown.
/// </summary>
internal sealed class TextDiagnosticPrinter(DiagnosticPrinterOptions options, TextWriter stderr) : DiagnosticPrinter(options.WarningsAsErrors)
{
    /// <summary>Stands where a file would, when there is none.</summary>
    private const string Tool = "brutal-cook";

    // The most characters of a message that are shown, before any is escaped.
    private const int MaxMessage = 8192;

    private readonly string _folder = PrefixOf(options.Folder, OperatingSystem.IsWindows());
    private readonly bool _infos = options.Infos;
    private readonly bool _details = options.Details;

    /// <summary>Gives what stands in front of a path in a folder.</summary>
    /// <param name="folder">The folder as it was given: also <c>.</c>, <c>/</c>, or with a separator at its end.</param>
    /// <param name="isWindows">Whether <c>\</c> at its end is a separator too.</param>
    /// <returns>The folder with one <c>/</c> behind it, in place of the separators at its end. Nothing for an empty text.</returns>
    internal static string PrefixOf(string folder, bool isWindows) =>
        folder.Length == 0 ? string.Empty : string.Concat(folder.AsSpan().TrimEnd(isWindows ? @"/\" : "/"), "/");

    /// <inheritdoc/>
    public override void Print(in CookDiagnostic diagnostic)
    {
        DiagnosticSeverity severity = Count(diagnostic.Diagnostic.Severity);
        if (severity != DiagnosticSeverity.Info || _infos)
        {
            Write(diagnostic, severity);
        }
    }

    /// <inheritdoc/>
    public override void PrintTiming(string step, TimeSpan duration)
    {
        if (_details)
        {
            StringBuilder line = Append(new StringBuilder($"{Tool}: "), step);
            stderr.WriteLine(line.Append(CultureInfo.InvariantCulture, $": {(long)Math.Round(duration.TotalMilliseconds)} ms").ToString());
        }
    }

    /// <inheritdoc/>
    public override void PrintSummary(in CookSummary summary) => Write(Describe(summary), DiagnosticSeverity.Info);

    private void Write(in CookDiagnostic diagnostic, DiagnosticSeverity severity)
    {
        ImportDiagnostic problem = diagnostic.Diagnostic;
        StringBuilder line = new();
        if (FileOf(diagnostic) is not { } file)
        {
            _ = line.Append(Tool);
        }
        else
        {
            _ = Append(Append(line, IsInFolder(file) ? _folder : string.Empty), PathOf(file));
            if (problem.Line > 0)
            {
                string column = problem.Column > 0 ? string.Create(CultureInfo.InvariantCulture, $",{problem.Column}") : string.Empty;
                _ = line.Append(CultureInfo.InvariantCulture, $"({problem.Line}{column})");
            }
        }

        string message = problem.Message ?? string.Empty;
        ReadOnlySpan<char> shown = AssetsArguments.Start(message, MaxMessage);
        _ = Append(line.Append(": ").Append(WordOf(severity)).Append(' '), CodeOf(diagnostic));
        _ = Append(line.Append(": "), shown).Append(shown.Length < message.Length ? "..." : string.Empty);
        if (problem.Offset >= 0)
        {
            _ = line.Append(CultureInfo.InvariantCulture, $" (offset {problem.Offset})");
        }

        if (_details && diagnostic.Exception is { } exception)
        {
            foreach (ReadOnlySpan<char> part in TextOf(exception).AsSpan().EnumerateLines())
            {
                _ = Append(line.Append(stderr.NewLine).Append("  "), part);
            }
        }

        stderr.WriteLine(line.ToString());
    }

    /// <summary>Gives an exception's text, asked for once; or its type's name when that is null or empty, or throws.</summary>
    private static string TextOf(Exception exception)
    {
        try
        {
            return exception.ToString() is { Length: > 0 } text ? text : exception.GetType().ToString();
        }
#pragma warning disable CA1031 // The text is the importer's own code too, and the type still says what was thrown.
        catch (Exception)
#pragma warning restore CA1031
        {
            return exception.GetType().ToString();
        }
    }

    /// <summary>
    /// Appends a text that comes from others, with every character that could break the line or reorder it, and every half
    /// of a surrogate pair, as <c>\uXXXX</c>.
    /// </summary>
    private static StringBuilder Append(StringBuilder line, ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (i + 1 < text.Length && char.IsSurrogatePair(c, text[i + 1]))
            {
                _ = line.Append(c).Append(text[++i]);
            }
            else
            {
                _ = AssetsArguments.IsUnsafe(c) || char.IsSurrogate(c) ? line.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}") : line.Append(c);
            }
        }

        return line;
    }
}
