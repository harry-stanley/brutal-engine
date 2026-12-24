using System;
using System.Globalization;
using System.Linq;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Importers;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary>What is printed and counted in both forms (docs/design/asset-pipeline.md, section 4).</summary>
public sealed class DiagnosticPrinterTests
{
    /// <summary>An info, a warning behind which an exception stands, a timing and the summary.</summary>
    [Theory]
    [InlineData(false, false, false, "warning,summary")]
    [InlineData(false, true, false, "info,warning,summary")]
    [InlineData(false, false, true, "warning,stack,timing,summary")]
    [InlineData(false, true, true, "info,stack,warning,stack,timing,summary")]
    public void Verbose(bool isJson, bool infos, bool details, string expected)
    {
        PrinterRig rig = new(isJson, infos: infos, details: details);
        TimeoutException exception = new("too slow");

        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Info, exception: exception));
        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Warning, exception: exception));
        rig.Printer.PrintTiming("import", TimeSpan.FromSeconds(1.234));
        rig.Printer.PrintSummary(new CookSummary(2, 2, 1, 1));

        Assert.Equal(
            expected.Split(',').Select(line => line switch
            {
                "info" => isJson ? """{"severity":"info","code":"BEC1002","message":"broken"}""" : "brutal-cook: info BEC1002: broken",
                "warning" => isJson ? """{"severity":"warning","code":"BEC1002","message":"broken"}""" : "brutal-cook: warning BEC1002: broken",
                "stack" => "  System.TimeoutException: too slow",
                "timing" => "brutal-cook: import: 1234 ms",
                _ => SummaryLine(isJson, "cooked 2 assets from 2 sources (1 imported, 1 from the cache): 0 errors, 1 warning"),
            }),
            rig.Lines);
    }

    [Theory]
    [InlineData(false, false, "warning", 1, 2)]
    [InlineData(false, true, "error", 3, 0)]
    public void WarningsAsErrors(bool isJson, bool warningsAsErrors, string word, int errors, int warnings)
    {
        PrinterRig rig = new(isJson, warningsAsErrors: warningsAsErrors);

        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Warning));
        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Error));
        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Info));
        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Warning));

        Assert.Equal(
            new[] { word, "error", "info", word }.Select(w => isJson ? $$"""{"severity":"{{w}}","code":"BEC1002","message":"broken"}""" : $"brutal-cook: {w} BEC1002: broken"),
            rig.Lines);
        Assert.Equal((errors, warnings), (rig.Printer.Errors, rig.Printer.Warnings));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 0, 0, "cooked 0 assets from 0 sources (0 imported, 0 from the cache): 0 errors, 0 warnings")]
    [InlineData(1, 1, 1, 0, 1, 1, "cooked 1 asset from 1 source (1 imported, 0 from the cache): 1 error, 1 warning")]
    [InlineData(1200, 870, 3, 867, 2, 3, "cooked 1200 assets from 870 sources (3 imported, 867 from the cache): 2 errors, 3 warnings")]
    public void Summary(int assets, int sources, int imported, int fromCache, int errors, int warnings, string expected)
    {
        foreach (bool isJson in (bool[])[false])
        {
            PrinterRig rig = new(isJson, infos: false);
            foreach (DiagnosticSeverity severity in (DiagnosticSeverity[])[.. Enumerable.Repeat(DiagnosticSeverity.Error, errors), .. Enumerable.Repeat(DiagnosticSeverity.Warning, warnings), DiagnosticSeverity.Info])
            {
                rig.Printer.Print(PrinterRig.Problem(severity));
            }

            rig.Printer.PrintSummary(new CookSummary(assets, sources, imported, fromCache));

            // The summary doesn't count itself.
            Assert.Equal(SummaryLine(isJson, expected), rig.Lines[^1]);
            Assert.Equal(errors + warnings + (isJson ? 2 : 1), rig.Lines.Length);
            Assert.Equal((errors, warnings), (rig.Printer.Errors, rig.Printer.Warnings));
        }
    }

    /// <summary>The text is asked for once, and the message never, because either is code of the importer's.</summary>
    [Theory]
    [InlineData("stack", "  Broken: layer 2|     at Importer.Import()|  ")]
    [InlineData("breaks", @"  a|  b|  c|  d|  e|  f|  g|  h\u000Bi\u001B[2K\u202Ej")]
    [InlineData("long", null)]
    [InlineData("null", "  BrutalEngine.Cook.Tests.Assets.DiagnosticPrinterTests+OddException")]
    [InlineData("empty", "  BrutalEngine.Cook.Tests.Assets.DiagnosticPrinterTests+OddException")]
    [InlineData("throws", "  BrutalEngine.Cook.Tests.Assets.DiagnosticPrinterTests+OddException")]
    public void Exceptions(string text, string? expected)
    {
        string xs = new('x', 10_000);
        OddException exception = new(() => text switch
        {
            "stack" => "Broken: layer 2\r\n   at Importer.Import()\n",
            "breaks" => "a\rb\nc\r\nd\fe\u0085f\u2028g\u2029h\vi\u001B[2K\u202Ej",
            "long" => xs,
            "null" => null,
            "empty" => string.Empty,
            _ => throw new TimeoutException(),
        });
        PrinterRig rig = new(isJson: false, details: true);

        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Error, file: "res://a.png", line: 4, exception: exception));

        Assert.Equal(["assets/a.png(4): error BEC1002: broken", .. (expected ?? "  " + xs).Split('|')], rig.Lines);
        Assert.Equal((1, 0), (exception.TextReads, exception.MessageReads));
    }

    [Theory]
    [InlineData(false, "default", "brutal-cook: error BEC0004:  (offset 0)")]
    [InlineData(false, "severity -1", "brutal-cook: error BEC1002: broken")]
    [InlineData(false, "code", @"brutal-cook: error B\u000AC: broken")]
    public void OddInput(bool isJson, string what, string expected)
    {
        CookDiagnostic good = PrinterRig.Problem(DiagnosticSeverity.Error);
        PrinterRig rig = new(isJson);

        rig.Printer.Print(what switch
        {
            "default" => default,
            "code" => good with { Diagnostic = good.Diagnostic with { Code = "B\nC" } },
            _ => PrinterRig.Problem((DiagnosticSeverity)(what == "severity -1" ? -1 : 3)),
        });

        Assert.Equal([expected], rig.Lines);
        Assert.Equal((1, 0), (rig.Printer.Errors, rig.Printer.Warnings));
    }

    /// <summary>Under a culture that writes a minus sign of its own.</summary>
    [Theory]
    [InlineData("import", 1234.4, "brutal-cook: import: 1234 ms")]
    [InlineData("import", 1234.6, "brutal-cook: import: 1235 ms")]
    [InlineData("scan", 0, "brutal-cook: scan: 0 ms")]
    [InlineData("write\npack", 5_400_000, @"brutal-cook: write\u000Apack: 5400000 ms")]
    [InlineData("clock set back", -20, "brutal-cook: clock set back: -20 ms")]
    public void Timing_IsInMilliseconds(string step, double milliseconds, string expected)
    {
        PrinterRig rig = new(isJson: false, details: true);
        CultureInfo before = CultureInfo.CurrentCulture;
        var odd = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        odd.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = odd;
            rig.Printer.PrintTiming(step, TimeSpan.FromMilliseconds(milliseconds));
            rig.Printer.PrintSummary(new CookSummary(-1, -2, -3, -4));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }

        Assert.Equal([expected, SummaryLine(isJson: false, "cooked -1 assets from -2 sources (-3 imported, -4 from the cache): 0 errors, 0 warnings")], rig.Lines);
    }

    private static string SummaryLine(bool isJson, string sentence) =>
        isJson ? $$"""{"severity":"info","code":"BEC0001","message":"{{sentence}}"}""" : $"brutal-cook: info BEC0001: {sentence}";

    /// <summary>An exception whose text is whatever a test makes of it, and which counts who asks.</summary>
    private sealed class OddException(Func<string?> text) : Exception
    {
        public int TextReads { get; private set; }

        public int MessageReads { get; private set; }

        public override string Message
        {
            get
            {
                MessageReads++;
                return "the message";
            }
        }

        public override string ToString()
        {
            TextReads++;
            return text()!;
        }
    }
}
