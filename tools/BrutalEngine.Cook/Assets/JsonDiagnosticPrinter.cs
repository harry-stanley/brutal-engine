using System;
using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BrutalEngine.Importers;

namespace BrutalEngine.Cook.Assets;

/// <summary>
/// Prints for programs, on standard output: one JSON object per diagnostic on a line of its own, which ends with <c>\n</c>
/// on every system. A property that doesn't apply is left out. Infos are always there, timings and stacks never. A message
/// isn't cut. Half of a surrogate pair is <c>\uFFFD</c>, because .NET's readers throw on such a half.
/// </summary>
internal sealed class JsonDiagnosticPrinter(DiagnosticPrinterOptions options, TextWriter stdout) : DiagnosticPrinter(options.WarningsAsErrors)
{
    /// <inheritdoc/>
    public override void Print(in CookDiagnostic diagnostic) => Write(diagnostic, Count(diagnostic.Diagnostic.Severity));

    /// <summary>Does nothing: a program can measure for itself.</summary>
    /// <param name="step">Not used.</param>
    /// <param name="duration">Not used.</param>
    public override void PrintTiming(string step, TimeSpan duration)
    {
    }

    /// <inheritdoc/>
    public override void PrintSummary(in CookSummary summary) => Write(Describe(summary), DiagnosticSeverity.Info);

    private void Write(in CookDiagnostic diagnostic, DiagnosticSeverity severity)
    {
        ImportDiagnostic problem = diagnostic.Diagnostic;
        ArrayBufferWriter<byte> buffer = new();

        // The default encoder writes a quote as \u0022, and the design note has \".
        using (Utf8JsonWriter json = new(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteString("severity"u8, WordOf(severity));
            json.WriteString("code"u8, CodeOf(diagnostic));
            if (FileOf(diagnostic) is { } file)
            {
                json.WriteString("file"u8, PathOf(file));
            }

            WriteFrom(json, 1, "line"u8, problem.Line);
            WriteFrom(json, 1, "column"u8, problem.Column);
            WriteFrom(json, 0, "offset"u8, problem.Offset);
            if (!diagnostic.Asset.IsNone)
            {
                json.WriteString("asset"u8, diagnostic.Asset.ToString());
            }

            json.WriteString("message"u8, problem.Message ?? string.Empty);
            json.WriteEndObject();
        }

        // That encoder leaves letters as they are, and a console's code page could damage them. They only occur in strings.
        string text = Encoding.UTF8.GetString(buffer.WrittenSpan);
        StringBuilder line = new(text.Length + 1);
        foreach (char c in text)
        {
            _ = char.IsAscii(c) ? line.Append(c) : line.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
        }

        stdout.Write(line.Append('\n').ToString());
    }

    /// <summary>Writes a number, unless it is below the first one that says something.</summary>
    private static void WriteFrom(Utf8JsonWriter json, long first, ReadOnlySpan<byte> name, long value)
    {
        if (value >= first)
        {
            json.WriteNumber(name, value);
        }
    }
}
