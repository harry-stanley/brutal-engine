using System.Linq;
using System.Text.Json;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Importers;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary>The lines for programs: one JSON object each (docs/design/asset-pipeline.md, section 4).</summary>
public sealed class JsonDiagnosticTests
{
    private const string Meta = "res://ui/hero.png.meta";
    private const string Asset = "0f8fad5b-d9cb-469f-a165-70867728950e";

    [Theory]
    [InlineData(DiagnosticSeverity.Error, Meta, null, 4, 13, -1, null, """{"severity":"error","code":"BEC1002","file":"ui/hero.png.meta","line":4,"column":13,"message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Warning, Meta, null, 4, 0, -1, null, """{"severity":"warning","code":"BEC1002","file":"ui/hero.png.meta","line":4,"message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Info, Meta, null, 0, 13, -1, null, """{"severity":"info","code":"BEC1002","file":"ui/hero.png.meta","column":13,"message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, Meta, null, 0, 0, 0, null, """{"severity":"error","code":"BEC1002","file":"ui/hero.png.meta","offset":0,"message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, Meta, null, 1, 1, long.MaxValue, Asset, """{"severity":"error","code":"BEC1002","file":"ui/hero.png.meta","line":1,"column":1,"offset":9223372036854775807,"asset":"0f8fad5b-d9cb-469f-a165-70867728950e","message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, Meta, null, -4, -13, -2, null, """{"severity":"error","code":"BEC1002","file":"ui/hero.png.meta","message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, null, "res://ui/hero.png", 0, 0, -1, Asset, """{"severity":"error","code":"BEC1002","file":"ui/hero.png","asset":"0f8fad5b-d9cb-469f-a165-70867728950e","message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, "", "res://ui/hero.png", 0, 0, -1, null, """{"severity":"error","code":"BEC1002","file":"ui/hero.png","message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, Meta, "res://ui/hero.png", 0, 0, -1, null, """{"severity":"error","code":"BEC1002","file":"ui/hero.png.meta","message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, null, null, 0, 0, -1, null, """{"severity":"error","code":"BEC1002","message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, "", "", 4, 13, 7, null, """{"severity":"error","code":"BEC1002","line":4,"column":13,"offset":7,"message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, "user://save.bin", null, 0, 0, -1, null, """{"severity":"error","code":"BEC1002","file":"user://save.bin","message":"broken"}""")]
    [InlineData(DiagnosticSeverity.Error, "res://", null, 0, 0, -1, null, """{"severity":"error","code":"BEC1002","file":"","message":"broken"}""")]
    public void Lines(DiagnosticSeverity severity, string? file, string? source, int line, int column, long offset, string? asset, string expected)
    {
        PrinterRig rig = new(isJson: true);

        rig.Printer.Print(PrinterRig.Problem(severity, "broken", file, source, line, column, offset, asset));

        Assert.Equal([expected], rig.Lines);
    }

    /// <summary>The three lines of the design note, character for character.</summary>
    [Fact]
    public void Lines_OfTheNote()
    {
        PrinterRig rig = new(isJson: true);
        CookDiagnostic cel = PrinterRig.Problem(
            DiagnosticSeverity.Error, "cel 3 of frame 2: zlib data decodes to 4100 bytes, expected 4096", "res://sprites/hero.aseprite", offset: 4096, asset: Asset);

        rig.Printer.Print(cel with { Diagnostic = cel.Diagnostic with { Code = "BEC2202" } });
        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Error, "\"settingsVersion\" must be a positive integer", "res://sprites/hero.png.meta", line: 4, column: 13));
        rig.Printer.PrintSummary(new CookSummary(120, 87, 3, 84));

        Assert.Equal(
            [
                """{"severity":"error","code":"BEC2202","file":"sprites/hero.aseprite","offset":4096,"asset":"0f8fad5b-d9cb-469f-a165-70867728950e","message":"cel 3 of frame 2: zlib data decodes to 4100 bytes, expected 4096"}""",
                """{"severity":"error","code":"BEC1002","file":"sprites/hero.png.meta","line":4,"column":13,"message":"\"settingsVersion\" must be a positive integer"}""",
                """{"severity":"info","code":"BEC0001","message":"cooked 120 assets from 87 sources (3 imported, 84 from the cache): 2 errors, 0 warnings"}""",
            ],
            rig.Lines);
    }

    [Theory]
    [InlineData("the importer 'x' said \"no\" \\ <&+>", """the importer 'x' said \"no\" \\ <&+>""")]
    [InlineData("a\r\nb\t\0\u007F", """a\r\nb\t\u0000\u007F""")]
    [InlineData("é\u0085\u2028\u202E猫\U0001F600", """\u00E9\u0085\u2028\u202E\u732B\uD83D\uDE00""")]
    public void Text_ReadsBack(string message, string written)
    {
        PrinterRig rig = new(isJson: true);

        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Error, message, "res://bücher/猫\u202E 'neu'\U0001F600.png"));

        string line = Assert.Single(rig.Lines);
        Assert.Equal($$"""{"severity":"error","code":"BEC1002","file":"b\u00FCcher/\u732B\u202E 'neu'\uD83D\uDE00.png","message":"{{written}}"}""", line);
        using var document = JsonDocument.Parse(line);
        Assert.Equal("bücher/猫\u202E 'neu'\U0001F600.png", document.RootElement.GetProperty("file"u8).GetString());
        Assert.Equal(message, document.RootElement.GetProperty("message"u8).GetString());
    }

    /// <summary>.NET's readers throw on an escaped half of a pair, so it can't be kept.</summary>
    [Fact]
    public void HalfASurrogatePair_IsReplaced()
    {
        PrinterRig rig = new(isJson: true);

        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Error, "a\uD83Db\uDE00"));

        Assert.Equal(["""{"severity":"error","code":"BEC1002","message":"a\uFFFDb\uFFFD"}"""], rig.Lines);
    }

    [Fact]
    public void LongMessage_IsWhole()
    {
        PrinterRig rig = new(isJson: true);
        string message = string.Concat(Enumerable.Repeat("0123456789", 10_000));

        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Error, message));

        Assert.Equal([$$"""{"severity":"error","code":"BEC1002","message":"{{message}}"}"""], rig.Lines);
    }
}
