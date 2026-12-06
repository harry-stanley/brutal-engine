using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using BrutalEngine.World;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace BrutalEngine.Generators.Tests;

public sealed partial class ComponentDiagnosticTests
{
    private const string FilePath = "Game/Components.cs";

    // Every fixture has this valid neighbour after the declaration under test: it must still be emitted and get no
    // diagnostic. Its explicit SchemaVersion 1 is the first valid version, beside BE2005's 0.
    private const string Neighbour = "\n[Component(SchemaVersion = 1)]\npublic partial struct Good { public int X; }\n";

    [Theory]
    [InlineData("public partial class Outer { public partial record struct Mid { [Component] public struct Bad { public int X; } } }", "N.Outer.Mid.Bad")]
    [InlineData("[Component] public partial class Bad { public int X; }", "N.Bad")]
    [InlineData("[Component] public record struct Bad(int X);", "N.Bad")]
    [InlineData("[Component] public partial record struct Bad(int X);", "N.Bad")]
    [InlineData("[Component] public partial record Bad(int X);", "N.Bad")]
    public void BE2001(string declaration, string name)
    {
        AssertSingle(declaration, "BE2001", "Component '" + name + "' must be declared as a 'partial struct' (not a class, record or record struct)", "Bad");
    }

    [Theory]
    [InlineData("public partial class Outer { public partial record struct Mid { [Component] public partial struct Bad { public string Name; } } }", "N.Outer.Mid.Bad")]
    [InlineData("[Component] public partial struct Bad { public Holder Value; }\npublic struct Holder { public object Item; }", "N.Bad")]
    public void BE2002(string declaration, string name)
    {
        AssertSingle(declaration, "BE2002", "Component '" + name + "' must be unmanaged: it may not contain reference-type fields", "Bad");
    }

    [Theory]
    [InlineData("[Component] public partial struct Bad<T> where T : unmanaged { public T X; }", "N.Bad<T>")]
    [InlineData("public partial class Outer<T> { public partial record struct Mid { [Component] public partial struct Bad { public int X; } } }", "N.Outer<T>.Mid.Bad")]
    public void BE2003(string declaration, string name)
    {
        AssertSingle(declaration, "BE2003", "Component '" + name + "' must not be generic or nested in a generic type", "Bad");
    }

    [Theory]
    [InlineData("public partial class Outer { public partial record struct Mid { [Component(SchemaVersion = 0)] public partial struct Bad { public int X; } } }", "N.Outer.Mid.Bad", "SchemaVersion = 0")]
    [InlineData("public static class Versions { public const uint None = 0; }\n[Component(SchemaVersion = Versions.None)] public partial struct Bad { public int X; }", "N.Bad", "SchemaVersion = Versions.None")]
    public void BE2005(string declaration, string name, string marker)
    {
        AssertSingle(declaration, "BE2005", "Component '" + name + "' has SchemaVersion 0; schema versions start at 1", marker);
    }

    [Fact]
    public void BE2004()
    {
        // The two names hash to the same FNV-1a 64 value, 0xC0D838B409D191AF (found with a scratch distinguished-point
        // search over 13-letter identifiers; checked here against the runtime's own hash). Velocity and velocity differ
        // only in case, so their ids differ and neither is reported.
        Assert.Equal(new StableComponentId(0xC0D838B409D191AF), StableComponentId.FromFullName("N.CbqyDtfbyAlpsd"));
        Assert.Equal(new StableComponentId(0xC0D838B409D191AF), StableComponentId.FromFullName("N.CukypoizlcdAtf"));
        const string declaration = """
            [Component] public partial struct CukypoizlcdAtf { public int X; }
            [Component] public partial struct Velocity { public float X; }
            [Component] public partial struct velocity { public float X; }
            [Component] public partial struct CbqyDtfbyAlpsd { public int X; }
            """;
        (string source, GeneratorRunResult result) = Run(declaration);

        Diagnostic[] diagnostics = [.. result.Diagnostics.OrderBy(d => d.Location.SourceSpan.Start)];
        Assert.Equal(2, diagnostics.Length);
        AssertDiagnostic(diagnostics[0], source, "BE2004", "Components 'N.CukypoizlcdAtf' and 'N.CbqyDtfbyAlpsd' share stable id 0xC0D838B409D191AF; rename one of them", "CukypoizlcdAtf");
        AssertDiagnostic(diagnostics[1], source, "BE2004", "Components 'N.CbqyDtfbyAlpsd' and 'N.CukypoizlcdAtf' share stable id 0xC0D838B409D191AF; rename one of them", "CbqyDtfbyAlpsd");
        Assert.Equal(["N.Good", "N.Velocity", "N.velocity"], Emitted(result));
    }

    [Fact]
    public void Invalid_EmitsNothing()
    {
        // One declaration per diagnostic, plus a component in a container that isn't partial: that shape gets no
        // implementation and no diagnostic.
        const string source = """
            using BrutalEngine.World;
            namespace N;
            [Component] public struct NotPartial { public int X; }
            [Component] public partial struct Managed { public string Name; }
            [Component] public partial struct Generic<T> where T : unmanaged { public T X; }
            [Component] public partial struct CbqyDtfbyAlpsd { public int X; }
            [Component] public partial struct CukypoizlcdAtf { public int X; }
            [Component(SchemaVersion = 0)] public partial struct Unversioned { public int X; }
            public class Plain { [Component] public partial struct Hidden { public int X; } }
            """;
        GeneratorRunResult result = GeneratorHarness.RunReporting(
            new ComponentGenerator().AsSourceGenerator(), Compile(source), TestContext.Current.CancellationToken);

        Assert.True(result.GeneratedSources.IsEmpty, "generated " + string.Join(", ", result.GeneratedSources.Select(s => s.HintName)));
        Assert.Equal(["BE2001", "BE2002", "BE2003", "BE2004", "BE2004", "BE2005"], result.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Invalid_ReportsEveryRuleThatApplies()
    {
        // The rules are independent: one declaration that breaks four of them gets all four, at their own locations.
        (string source, GeneratorRunResult result) = Run("[Component(SchemaVersion = 0)] public struct Bad<T> { public string Name; }");

        Diagnostic[] diagnostics = [.. result.Diagnostics.OrderBy(d => d.Id, StringComparer.Ordinal)];
        Assert.Equal(["BE2001", "BE2002", "BE2003", "BE2005"], diagnostics.Select(d => d.Id));
        AssertDiagnostic(diagnostics[0], source, "BE2001", "Component 'N.Bad<T>' must be declared as a 'partial struct' (not a class, record or record struct)", "Bad");
        AssertDiagnostic(diagnostics[1], source, "BE2002", "Component 'N.Bad<T>' must be unmanaged: it may not contain reference-type fields", "Bad");
        AssertDiagnostic(diagnostics[2], source, "BE2003", "Component 'N.Bad<T>' must not be generic or nested in a generic type", "Bad");
        AssertDiagnostic(diagnostics[3], source, "BE2005", "Component 'N.Bad<T>' has SchemaVersion 0; schema versions start at 1", "SchemaVersion = 0");
        Assert.Equal(["N.Good"], Emitted(result));
    }

    [Fact]
    public void Incremental_UnrelatedEdit_DiagnosticsCached()
    {
        // The checks are values (locations as path and spans), so an edit to another file leaves them equal: every
        // output, the reported diagnostics included, is served from the cache, and BE2001 is still reported.
        string source = "using BrutalEngine.World;\nnamespace N;\n[Component] public struct Bad { public int X; }" + Neighbour;
        const string otherFile = "namespace N; public static class Other { }";
        CSharpCompilation first = Compile(source).AddSyntaxTrees(CSharpSyntaxTree.ParseText(otherFile, GeneratorHarness.ParseOptions, "Game/Other.cs", cancellationToken: TestContext.Current.CancellationToken));
        GeneratorDriver driver = GeneratorHarness.CreateDriver(new ComponentGenerator().AsSourceGenerator())
            .RunGenerators(first, TestContext.Current.CancellationToken);

        string edited = otherFile.Replace("Other { }", "Other { public static int Count() => 1; }", StringComparison.Ordinal);
        CSharpCompilation second = first.ReplaceSyntaxTree(first.SyntaxTrees[1], CSharpSyntaxTree.ParseText(edited, GeneratorHarness.ParseOptions, "Game/Other.cs", cancellationToken: TestContext.Current.CancellationToken));
        GeneratorRunResult result = Assert.Single(driver.RunGenerators(second, TestContext.Current.CancellationToken).GetRunResult().Results);

        IncrementalStepRunReason[] outputs = [.. result.TrackedOutputSteps["SourceOutput"].SelectMany(step => step.Outputs).Select(output => output.Reason)];
        Assert.Equal(2, outputs.Length);
        Assert.All(outputs, reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        AssertDiagnostic(Assert.Single(result.Diagnostics), source, "BE2001", "Component 'N.Bad' must be declared as a 'partial struct' (not a class, record or record struct)", "Bad");
        Assert.Equal(["N.Good"], Emitted(result));
    }

    // One invalid declaration: exactly one diagnostic, at the marker, and only the neighbour is emitted.
    private static void AssertSingle(string declaration, string id, string message, string marker)
    {
        (string source, GeneratorRunResult result) = Run(declaration);
        AssertDiagnostic(Assert.Single(result.Diagnostics), source, id, message, marker);
        Assert.Equal(["N.Good"], Emitted(result));
    }

    private static void AssertDiagnostic(Diagnostic diagnostic, string source, string id, string message, string marker)
    {
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));

        // The marker's first occurrence: the declaration's identifier, or the attribute argument for BE2005.
        int start = source.IndexOf(marker, StringComparison.Ordinal);
        TextSpan span = new(start, marker.Length);
        FileLinePositionSpan lines = diagnostic.Location.GetLineSpan();
        Assert.Equal(FilePath, lines.Path);
        Assert.Equal(span, diagnostic.Location.SourceSpan);
        Assert.Equal(SourceText.From(source).Lines.GetLinePositionSpan(span), lines.Span);
    }

    private static (string Source, GeneratorRunResult Result) Run(string declaration)
    {
        string source = "using BrutalEngine.World;\nnamespace N;\n" + declaration + Neighbour;
        return (source, GeneratorHarness.RunReporting(new ComponentGenerator().AsSourceGenerator(), Compile(source), TestContext.Current.CancellationToken));
    }

    private static CSharpCompilation Compile(string source) =>
        CSharpCompilation.Create(
            "GeneratorTestInput",
            [CSharpSyntaxTree.ParseText(source, GeneratorHarness.ParseOptions, FilePath, cancellationToken: TestContext.Current.CancellationToken)],
            GeneratorHarness.References(),
            GeneratorHarness.StrictOptions);

    // The full names the generated files implement IComponent for, in ordinal order.
    private static string[] Emitted(GeneratorRunResult result) =>
        [.. result.GeneratedSources.Select(s => FullNameLine().Match(s.SourceText.ToString()).Groups[1].Value).Order(StringComparer.Ordinal)];

    [GeneratedRegex("FullName = \"([^\"]*)\",")]
    private static partial Regex FullNameLine();
}
