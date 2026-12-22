using System;
using System.Linq;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary><see cref="ImportDiagnostic"/> and <see cref="DiagnosticSeverity"/> (docs/design/asset-pipeline.md, section 2).</summary>
public sealed class ImportDiagnosticTests
{
    [Fact]
    public void Defaults()
    {
        ImportDiagnostic diagnostic = new() { Severity = DiagnosticSeverity.Warning, Code = "BEC1002", Message = "m" };

        Assert.Equal(-1, diagnostic.Offset);
        Assert.Equal(0, diagnostic.Line);
        Assert.Equal(0, diagnostic.Column);
        Assert.Null(diagnostic.File);
    }

    [Fact]
    public void Default_SkipsTheConstructor_OffsetIsZero()
    {
        ImportDiagnostic diagnostic = default;

        Assert.Equal(0, diagnostic.Offset);
        Assert.Null(diagnostic.Code);
    }

    [Fact]
    public void Initialiser_KeepsEveryValue()
    {
        var file = VfsPath.Parse("res://hero.png.meta");

        ImportDiagnostic diagnostic = new()
        {
            Severity = DiagnosticSeverity.Info,
            Code = "BEC1012",
            Message = "created",
            File = file,
            Line = 4,
            Column = 13,
            Offset = 4096,
        };

        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
        Assert.Equal("BEC1012", diagnostic.Code);
        Assert.Equal("created", diagnostic.Message);
        Assert.Equal(file, diagnostic.File);
        Assert.Equal(4, diagnostic.Line);
        Assert.Equal(13, diagnostic.Column);
        Assert.Equal(4096, diagnostic.Offset);
    }

    [Fact]
    public void DiagnosticSeverity_Values()
    {
        // Written from docs/design/asset-pipeline.md section 2: enum DiagnosticSeverity { Error = 0, Warning, Info }.
        (string Name, int Value)[] expected = [("Error", 0), ("Warning", 1), ("Info", 2)];

        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(DiagnosticSeverity)));
        Assert.False(Attribute.IsDefined(typeof(DiagnosticSeverity), typeof(FlagsAttribute)));
        Assert.Equal(
            expected,
            Enum.GetValues<DiagnosticSeverity>().Select(value => (value.ToString(), (int)value)).ToArray());
    }
}
