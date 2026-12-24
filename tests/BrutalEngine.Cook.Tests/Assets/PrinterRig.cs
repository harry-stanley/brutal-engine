using System;
using System.IO;
using System.Text;
using BrutalEngine.Assets;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Importers;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary>A printer and what it wrote. Both writers end a line as Windows does, on every system.</summary>
internal sealed class PrinterRig(bool isJson, string folder = "assets", bool warningsAsErrors = false, bool infos = true, bool details = false)
{
    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();
    private DiagnosticPrinter? _printer;

    public DiagnosticPrinter Printer => _printer ??= DiagnosticPrinter.Create(
        new DiagnosticPrinterOptions(isJson ? DiagnosticsFormat.Json : DiagnosticsFormat.Text, folder, warningsAsErrors, infos, details),
        new StringWriter(_stdout) { NewLine = "\r\n" },
        new StringWriter(_stderr) { NewLine = "\r\n" });

    /// <summary>Everything that was written, without the line ends. JSON's is always one character; the other writer has nothing.</summary>
    public string[] Lines
    {
        get
        {
            Assert.Empty((isJson ? _stderr : _stdout).ToString());
            string written = (isJson ? _stdout : _stderr).ToString();
            string end = isJson ? "\n" : "\r\n";
            Assert.True(written.Length == 0 || written.EndsWith(end, StringComparison.Ordinal), written);
            return written.Length == 0 ? [] : written[..^end.Length].Split(end);
        }
    }

    /// <summary>A diagnostic to print. An empty path is <c>default(VfsPath)</c>.</summary>
    public static CookDiagnostic Problem(
        DiagnosticSeverity severity,
        string message = "broken",
        string? file = null,
        string? source = null,
        int line = 0,
        int column = 0,
        long offset = -1,
        string? asset = null,
        Exception? exception = null)
    {
        ImportDiagnostic diagnostic = new() { Severity = severity, Code = "BEC1002", Message = message, File = PathFrom(file), Line = line, Column = column, Offset = offset };
        return new CookDiagnostic(diagnostic, PathFrom(source), asset is null ? default : AssetId.Parse(asset), exception);
    }

    private static VfsPath? PathFrom(string? path) => path switch
    {
        null => null,
        "" => default(VfsPath),
        _ => VfsPath.Parse(path),
    };
}
