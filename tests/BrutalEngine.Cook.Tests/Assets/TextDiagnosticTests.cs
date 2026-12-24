using BrutalEngine.Cook.Assets;
using BrutalEngine.Importers;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary>The lines for people and build logs, in MSBuild's form (docs/design/asset-pipeline.md, section 4).</summary>
public sealed class TextDiagnosticTests
{
    private const string Meta = "res://ui/hero.png.meta";

    [Theory]
    [InlineData("assets", DiagnosticSeverity.Error, Meta, null, 4, 13, -1, "assets/ui/hero.png.meta(4,13): error BEC1002: broken")]
    [InlineData("assets", DiagnosticSeverity.Warning, Meta, null, 4, 0, -1, "assets/ui/hero.png.meta(4): warning BEC1002: broken")]
    [InlineData("assets", DiagnosticSeverity.Info, Meta, null, 0, 13, -1, "assets/ui/hero.png.meta: info BEC1002: broken")]
    [InlineData("assets", DiagnosticSeverity.Error, Meta, null, 0, 0, 4096, "assets/ui/hero.png.meta: error BEC1002: broken (offset 4096)")]
    [InlineData("assets", DiagnosticSeverity.Error, Meta, null, 1, 1, 0, "assets/ui/hero.png.meta(1,1): error BEC1002: broken (offset 0)")]
    [InlineData("assets", DiagnosticSeverity.Error, Meta, null, -4, 13, -2, "assets/ui/hero.png.meta: error BEC1002: broken")]
    [InlineData("assets", DiagnosticSeverity.Error, Meta, null, 4, -13, long.MaxValue, "assets/ui/hero.png.meta(4): error BEC1002: broken (offset 9223372036854775807)")]
    [InlineData("assets", DiagnosticSeverity.Warning, null, "res://ui/hero.png", 4, 13, -1, "assets/ui/hero.png(4,13): warning BEC1002: broken")]
    [InlineData("assets", DiagnosticSeverity.Error, "", "res://ui/hero.png", 0, 0, -1, "assets/ui/hero.png: error BEC1002: broken")]
    [InlineData("assets", DiagnosticSeverity.Error, Meta, "res://ui/hero.png", 0, 0, -1, "assets/ui/hero.png.meta: error BEC1002: broken")]
    [InlineData("assets", DiagnosticSeverity.Error, null, null, 0, 0, -1, "brutal-cook: error BEC1002: broken")]
    [InlineData("assets", DiagnosticSeverity.Error, "", "", 4, 13, 7, "brutal-cook: error BEC1002: broken (offset 7)")]
    [InlineData("assets", DiagnosticSeverity.Error, "user://save.bin", null, 4, 13, -1, "user://save.bin(4,13): error BEC1002: broken")]
    [InlineData("assets", DiagnosticSeverity.Error, "res://", null, 0, 0, -1, "assets/: error BEC1002: broken")]
    [InlineData("assets/", DiagnosticSeverity.Error, Meta, null, 4, 13, -1, "assets/ui/hero.png.meta(4,13): error BEC1002: broken")]
    [InlineData(".", DiagnosticSeverity.Error, Meta, null, 4, 13, -1, "./ui/hero.png.meta(4,13): error BEC1002: broken")]
    public void Lines(string folder, DiagnosticSeverity severity, string? file, string? source, int line, int column, long offset, string expected)
    {
        PrinterRig rig = new(isJson: false, folder);

        // The id of the asset is JSON's alone.
        rig.Printer.Print(PrinterRig.Problem(severity, "broken", file, source, line, column, offset, "0f8fad5b-d9cb-469f-a165-70867728950e"));

        Assert.Equal([expected], rig.Lines);
    }

    /// <summary>A backslash separates folders on Windows alone; elsewhere it can be a part of a name.</summary>
    [Theory]
    [InlineData("game/assets", false, "game/assets/")]
    [InlineData("assets//", false, "assets/")]
    [InlineData("..", false, "../")]
    [InlineData("/", false, "/")]
    [InlineData("", false, "")]
    [InlineData(@"assets\", false, @"assets\/")]
    [InlineData(@"C:\game\assets", true, @"C:\game\assets/")]
    [InlineData(@"C:\game\assets\", true, @"C:\game\assets/")]
    [InlineData(@"assets/\/", true, "assets/")]
    [InlineData("", true, "")]
    public void Folder_IsAsItWasGiven(string folder, bool isWindows, string prefix) =>
        Assert.Equal(prefix, TextDiagnosticPrinter.PrefixOf(folder, isWindows));

    /// <summary>A path, a folder and a message come from others, and none of them can start a second line or reorder the first.</summary>
    [Fact]
    public void Diagnostic_IsOneLine()
    {
        const string Unsafe = "\u0085\u2028\u2029\u202A\u202B\u202C\u202D\u202E\u2066\u2067\u2068\u2069";
        const string Escaped = @"\u0085\u2028\u2029\u202A\u202B\u202C\u202D\u202E\u2066\u2067\u2068\u2069";
        PrinterRig rig = new(isJson: false, "a\nb" + Unsafe);

        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Error, "x\r\n\0\u001B\u007Fé'\"\\\U0001F600" + Unsafe, $"res://ü{Unsafe}.png"));

        Assert.Equal(
            [$@"a\u000Ab{Escaped}/ü{Escaped}.png: error BEC1002: x\u000D\u000A\u0000\u001B\u007Fé'""\" + "\U0001F600" + Escaped],
            rig.Lines);
    }

    [Fact]
    public void HalfASurrogatePair_IsEscaped()
    {
        PrinterRig rig = new(isJson: false, "a\uD83D");

        rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Error, "\uDE00\uD83D\uD83D\uDE00\uDE00x\uD83D", "res://b"));

        Assert.Equal([@"a\uD83D/b: error BEC1002: \uDE00\uD83D" + "\U0001F600" + @"\uDE00x\uD83D"], rig.Lines);
    }

    /// <summary>8,192 characters are shown, counted as they came, and a pair of surrogates is whole or not there.</summary>
    [Fact]
    public void LongMessage_IsCut()
    {
        string xs = new('x', 8192);

        Assert.Equal(xs, Shown(xs));
        Assert.Equal(xs + "...", Shown(xs + "y"));
        Assert.Equal(xs[2..] + "\U0001F600", Shown(xs[2..] + "\U0001F600"));
        Assert.Equal(xs[1..] + "...", Shown(xs[1..] + "\U0001F600"));
        Assert.Equal(new string('\n', 8192).Replace("\n", @"\u000A", System.StringComparison.Ordinal) + "...", Shown(new string('\n', 9000)));

        static string Shown(string message)
        {
            PrinterRig rig = new(isJson: false);
            rig.Printer.Print(PrinterRig.Problem(DiagnosticSeverity.Error, message, offset: 7));
            string line = Assert.Single(rig.Lines);
            Assert.StartsWith("brutal-cook: error BEC1002: ", line, System.StringComparison.Ordinal);
            Assert.EndsWith(" (offset 7)", line, System.StringComparison.Ordinal);
            return line["brutal-cook: error BEC1002: ".Length..^" (offset 7)".Length];
        }
    }
}
