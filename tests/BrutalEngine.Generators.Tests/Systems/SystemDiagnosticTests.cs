using System;
using System.Globalization;
using System.Linq;
using BrutalEngine.Generators.Systems;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace BrutalEngine.Generators.Tests.Systems;

public sealed class SystemDiagnosticTests
{
    private const string FilePath = "Game/Systems.cs";

    // The test components' namespace, as the messages print type names.
    private const string T = "BrutalEngine.Generators.Tests.Systems.";

    private const string Usings = "using BrutalEngine.World;\nusing BrutalEngine.Generators.Tests.Systems;\nnamespace N;\n";

    // Every fixture has this valid neighbour after the declaration under test: it must still be emitted and get no
    // diagnostic.
    private const string Neighbour = "\n[EcsSystem]\npublic sealed partial class Good { private void Execute(ref Position p) { } }\n";

    [Theory]
    [InlineData("[EcsSystem] public partial class Bad { private void Execute(ref Position p) { } }", "it is not sealed")]
    [InlineData("[EcsSystem] public sealed class Bad { private void Execute(ref Position p) { } }", "it is not partial")]
    [InlineData("[EcsSystem] public sealed partial record Bad { private void Execute(ref Position p) { } }", "it is a record")]
    [InlineData("[EcsSystem] public sealed partial record class Bad { private void Execute(ref Position p) { } }", "it is a record")]
    [InlineData("[EcsSystem] public static partial class Bad { private static void Execute(ref Position p) { } }", "it is static")]
    [InlineData("[EcsSystem] public sealed partial class Bad { }", "it has no 'Execute' method")]
    [InlineData("[EcsSystem] public sealed partial class Bad { private void Execute(ref Position p) { } private void Execute(ref Health h) { } }", "it has 2 members named 'Execute'")]
    [InlineData("[EcsSystem] public sealed partial class Bad { private void Execute(ref Position p) { } }\npublic partial class Bad { private void Execute(ref Health h) { } private void Execute(ref Velocity v) { } }", "it has 3 members named 'Execute'")]
    [InlineData("[EcsSystem] public sealed partial class Bad { private int Execute => 0; }", "'Execute' is not a method")]
    [InlineData("[EcsSystem] public sealed partial class Bad { private int Execute; }", "'Execute' is not a method")]
    [InlineData("[EcsSystem] public sealed partial class Bad { private void Execute<TValue>(ref Position p) { } }", "'Execute' is generic")]
    [InlineData("[EcsSystem] public sealed partial class Bad { private int Execute(ref Position p) => 0; }", "'Execute' does not return void")]
    public void BE2006_Cases(string declaration, string reason)
    {
        (string source, GeneratorRunResult result) = Run(declaration);

        AssertDiagnostic(Assert.Single(result.Diagnostics), source, "BE2006", "System 'N.Bad' must be a 'sealed partial class' with exactly one 'Execute' method: " + reason, "Bad");
        Assert.Equal(["N.Good"], Emitted(result));
    }

    [Theory]
    [InlineData("Execute(Position p)", "Position p", $"parameter 'p' takes component '{T}Position' by value; pass it by 'ref' to write it or by 'in' to read it")]
    [InlineData("Execute(ref readonly Position p)", "ref readonly Position p", $"parameter 'p' takes component '{T}Position' by 'ref readonly'; pass it by 'ref' to write it or by 'in' to read it")]
    [InlineData("Execute(out Position p) => p = default", "out Position p", $"parameter 'p' takes component '{T}Position' by 'out'; pass it by 'ref' to write it or by 'in' to read it")]
    [InlineData("Execute(ref Position a, in Position b)", "in Position b", $"parameter 'b' takes component '{T}Position', which parameter 'a' already takes")]
    [InlineData("Execute(ref Velocity v, ref Position a, in Health h, in Position b)", "in Position b", $"parameter 'b' takes component '{T}Position', which parameter 'a' already takes")]
    [InlineData("Execute(ref Position p, in Marker m)", "in Marker m", $"parameter 'm' takes tag '{T}Marker', which has no data; filter on it with [With<{T}Marker>] or [Without<{T}Marker>] instead")]
    [InlineData("Execute(ref Frozen f, ref Position p)", "ref Frozen f", $"parameter 'f' takes tag '{T}Frozen', which has no data; filter on it with [With<{T}Frozen>] or [Without<{T}Frozen>] instead")]
    [InlineData("Execute(ref Position p, in Flag f)", "in Flag f", "parameter 'f' takes tag 'N.Flag', which has no data; filter on it with [With<N.Flag>] or [Without<N.Flag>] instead")]
    [InlineData("Execute(ref Position p, in Mark m)", "in Mark m", "parameter 'm' takes tag 'N.Mark', which has no data; filter on it with [With<N.Mark>] or [Without<N.Mark>] instead")]
    [InlineData("Execute(ref int i)", "ref int i", "parameter 'i' takes 'int', which is not a component; components are [Component] partial structs")]
    [InlineData("Execute(ref Position p, in float f)", "in float f", "parameter 'f' takes 'float', which is not a component; components are [Component] partial structs")]
    [InlineData("Execute(ref System.Numerics.Vector2 v)", "ref System.Numerics.Vector2 v", "parameter 'v' takes 'System.Numerics.Vector2', which is not a component; components are [Component] partial structs")]
    [InlineData("Execute(ref Position p, ref Plain s)", "ref Plain s", "parameter 's' takes 'N.Plain', which is not a component; components are [Component] partial structs")]
    [InlineData("Execute(ref Position p, in int? n)", "in int? n", "parameter 'n' takes 'int?', which is not a component; components are [Component] partial structs")]
    [InlineData("Execute(ref Position p, in Kind k)", "in Kind k", "parameter 'k' takes 'N.Kind', which is not a component; components are [Component] partial structs")]
    [InlineData("Execute(in Slot<S1> a, in Slot<S2> b, in Slot<S3> c, in Slot<S4> d, in Slot<S5> e, in Slot<S6> f, in Slot<S7> g, in Slot<S8> h, in Position i)", "in Position i", "parameter 'i' is component 9; 'Execute' takes at most 8")]
    [InlineData("Execute(ref Position p, in string s)", "in string s", "parameter 's' takes 'string', which is not a value type; components are unmanaged structs")]
    [InlineData("Execute(Holder h, ref Position p)", "Holder h", "parameter 'h' takes 'N.Holder', which is not a value type; components are unmanaged structs")]
    [InlineData("Execute(SystemContext c, ref Position p)", "SystemContext c", "parameter 'c' takes SystemContext by value; pass it by 'in'")]
    [InlineData("Execute(ref SystemContext c, ref Position p)", "ref SystemContext c", "parameter 'c' takes SystemContext by 'ref'; pass it by 'in'")]
    [InlineData("Execute(ref Position p, in SystemContext c)", "in SystemContext c", "parameter 'c' is a SystemContext, which may only be the first parameter")]
    [InlineData("Execute(in SystemContext c, in SystemContext d, ref Position p)", "in SystemContext d", "parameter 'd' is a SystemContext, which may only be the first parameter")]
    [InlineData("Execute(Entity e, in SystemContext c, ref Position p)", "in SystemContext c", "parameter 'c' is a SystemContext, which may only be the first parameter")]
    [InlineData("Execute(in Entity e, ref Position p)", "in Entity e", "parameter 'e' takes Entity by 'in'; pass it by value")]
    [InlineData("Execute(in SystemContext c, ref Entity e, ref Position p)", "ref Entity e", "parameter 'e' takes Entity by 'ref'; pass it by value")]
    [InlineData("Execute(ref Position p, Entity e)", "Entity e", "parameter 'e' is an Entity, which may only be the first parameter or follow the SystemContext")]
    [InlineData("Execute(Entity e, Entity f, ref Position p)", "Entity f", "parameter 'f' is an Entity, which may only be the first parameter or follow the SystemContext")]
    [InlineData("Execute(in SystemContext c, Entity e)", "Execute", "'Execute' takes no component; it needs 1 to 8")]
    [InlineData("Execute()", "Execute", "'Execute' takes no component; it needs 1 to 8")]
    public void BE2007_Cases(string execute, string marker, string reason)
    {
        // Flag is a tag declared in source (no instance state), Mark a [Component] tag whose IComponent the component
        // generator would add, Plain a struct with data that isn't a component, Kind an enum, Holder a reference type.
        // Primitives (int, float) look field-less from metadata, so only the component check keeps them from reading
        // as tags.
        string declaration = "[EcsSystem] public sealed partial class Bad { private void " + (execute.Contains("=>", StringComparison.Ordinal) ? execute + ";" : execute + " { }")
            + " }\npublic struct Flag : IComponent { static ComponentInfo IComponent.Info => default; }\n[Component] public partial struct Mark { }"
            + "\npublic struct Plain { public int Value; }\npublic enum Kind { A }\npublic sealed class Holder { }";
        (string source, GeneratorRunResult result) = Run(declaration);

        AssertDiagnostic(Assert.Single(result.Diagnostics), source, "BE2007", "System 'N.Bad' has an invalid 'Execute' parameter list: " + reason, marker);
        Assert.Equal(["N.Good"], Emitted(result));
    }

    [Fact]
    public void BE2007_TenComponents_ReportsEachPastTheEighth()
    {
        (string source, GeneratorRunResult result) = Run(
            "[EcsSystem] public sealed partial class Bad { private void Execute(in Slot<S1> a, in Slot<S2> b, in Slot<S3> c, in Slot<S4> d, in Slot<S5> e, in Slot<S6> f, in Slot<S7> g, in Slot<S8> h, in Position i, in Velocity j) { } }");

        Diagnostic[] diagnostics = [.. result.Diagnostics.OrderBy(d => d.Location.SourceSpan.Start)];
        Assert.Equal(2, diagnostics.Length);
        AssertDiagnostic(diagnostics[0], source, "BE2007", "System 'N.Bad' has an invalid 'Execute' parameter list: parameter 'i' is component 9; 'Execute' takes at most 8", "in Position i");
        AssertDiagnostic(diagnostics[1], source, "BE2007", "System 'N.Bad' has an invalid 'Execute' parameter list: parameter 'j' is component 10; 'Execute' takes at most 8", "in Velocity j");
        Assert.Equal(["N.Good"], Emitted(result));
    }

    [Fact]
    public void Valid_ContextEntityAndComponents_ReportNothing()
    {
        // The documented limits, accepted: the context first, the entity right after it (and the entity alone first),
        // exactly 8 components, ref and in. A struct with a primary-constructor parameter isn't a tag, captured or not
        // (the component generator's IsTag rule, because the compiler may capture it into a hidden field), nor is a
        // component that is a type parameter. A [Component] struct is a component before the component generator adds
        // its IComponent, which this generator never sees. IComponent also counts transitively: through an interface
        // that inherits it (Via, Derived) and through a constraint on a constraint (Chained).
        const string declaration = """
            public struct Captured(int value) : IComponent { public readonly int Value => value; static ComponentInfo IComponent.Info => default; }
            public struct Uncaptured(int value) : IComponent { static ComponentInfo IComponent.Info => default; }
            [Component] public partial struct Sourced { public int Value; }
            public interface IMine : IComponent { }
            public struct Via : IMine { public int Value; static ComponentInfo IComponent.Info => default; }
            [EcsSystem] public sealed partial class Eight { private void Execute(in SystemContext c, Entity e, ref Slot<S1> a, in Slot<S2> b, ref Slot<S3> d, in Slot<S4> f, ref Slot<S5> g, in Slot<S6> h, ref Slot<S7> i, in Slot<S8> j) { } }
            [EcsSystem] public sealed partial class First { private void Execute(Entity e, in Captured c, ref Uncaptured u, ref Sourced s) { } }
            [EcsSystem] public sealed partial class Typed<TComponent> where TComponent : unmanaged, IComponent { private void Execute(ref TComponent value) { } }
            [EcsSystem] public sealed partial class Chained<TComponent, TBase> where TComponent : unmanaged, TBase where TBase : IComponent { private void Execute(ref TComponent value) { } }
            [EcsSystem] public sealed partial class Derived<TComponent> where TComponent : unmanaged, IMine { private void Execute(ref TComponent value) { } }
            [EcsSystem] public sealed partial class Direct { private void Execute(ref Via v) { } }
            """;
        (_, GeneratorRunResult result) = Run(declaration);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(["N.Chained`2", "N.Derived`1", "N.Direct", "N.Eight", "N.First", "N.Good", "N.Typed`1"], Emitted(result));
    }

    [Fact]
    public void BE2007_CircularConstraint_ReportsNotAComponent()
    {
        // The walk through TA's constraints reaches TB, whose only constraint is TA again: it ends, and TA is not a
        // component. The compiler also reports CS0454 for the cycle; result.Diagnostics holds only the generator's
        // own diagnostics, so the row asserts the BE diagnostics alone.
        (string source, GeneratorRunResult result) = Run(
            "[EcsSystem] public sealed partial class Bad<TA, TB> where TA : struct, TB where TB : TA { private void Execute(ref Position p, ref TA a) { } }");

        Diagnostic diagnostic = Assert.Single(result.Diagnostics, d => d.Id.StartsWith("BE", StringComparison.Ordinal));
        AssertDiagnostic(diagnostic, source, "BE2007", "System 'N.Bad<TA, TB>' has an invalid 'Execute' parameter list: parameter 'a' takes 'TA', which is not a component; components are [Component] partial structs", "ref TA a");
        Assert.Equal(["N.Good"], Emitted(result));
    }

    [Fact]
    public void Invalid_ReportsEveryRuleThatApplies()
    {
        // The class and each parameter are checked independently: one declaration that breaks five rules gets all five.
        (string source, GeneratorRunResult result) = Run("[EcsSystem] public class Bad { private int Execute(Position p, in string s) => 0; }");

        Diagnostic[] diagnostics = [.. result.Diagnostics.OrderBy(d => d.Location.SourceSpan.Start).ThenBy(d => d.GetMessage(CultureInfo.InvariantCulture), StringComparer.Ordinal)];
        Assert.Equal(5, diagnostics.Length);
        const string Shape = "System 'N.Bad' must be a 'sealed partial class' with exactly one 'Execute' method: ";
        const string Parameter = "System 'N.Bad' has an invalid 'Execute' parameter list: ";
        AssertDiagnostic(diagnostics[0], source, "BE2006", Shape + "'Execute' does not return void", "Bad");
        AssertDiagnostic(diagnostics[1], source, "BE2006", Shape + "it is not partial", "Bad");
        AssertDiagnostic(diagnostics[2], source, "BE2006", Shape + "it is not sealed", "Bad");
        AssertDiagnostic(diagnostics[3], source, "BE2007", Parameter + $"parameter 'p' takes component '{T}Position' by value; pass it by 'ref' to write it or by 'in' to read it", "Position p");
        AssertDiagnostic(diagnostics[4], source, "BE2007", Parameter + "parameter 's' takes 'string', which is not a value type; components are unmanaged structs", "in string s");
        Assert.Equal(["N.Good"], Emitted(result));
    }

    [Fact]
    public void Invalid_GenericNonVoidExecute_ReportsBoth()
    {
        (string source, GeneratorRunResult result) = Run("[EcsSystem] public sealed partial class Bad { private int Execute<TValue>(ref Position p) => 0; }");

        Diagnostic[] diagnostics = [.. result.Diagnostics.OrderBy(d => d.GetMessage(CultureInfo.InvariantCulture), StringComparer.Ordinal)];
        Assert.Equal(2, diagnostics.Length);
        AssertDiagnostic(diagnostics[0], source, "BE2006", "System 'N.Bad' must be a 'sealed partial class' with exactly one 'Execute' method: 'Execute' does not return void", "Bad");
        AssertDiagnostic(diagnostics[1], source, "BE2006", "System 'N.Bad' must be a 'sealed partial class' with exactly one 'Execute' method: 'Execute' is generic", "Bad");
        Assert.Equal(["N.Good"], Emitted(result));
    }

    [Fact]
    public void NonPartialContainer_ReportsNothing()
    {
        // As for components: none of the rules names a container that isn't partial, so the system gets no
        // implementation and no diagnostic.
        (_, GeneratorRunResult result) = Run("public class Plain { [EcsSystem] public sealed partial class Bad { private void Execute(ref Position p) { } } }");

        Assert.Empty(result.Diagnostics);
        Assert.Equal(["N.Good"], Emitted(result));
    }

    [Fact]
    public void Incremental_UnrelatedEdit_DiagnosticsCached()
    {
        // The checks are values (locations as path and spans), so an edit to another file leaves them equal: every
        // output, the reported diagnostics included, is served from the cache, and BE2006 is still reported.
        string source = Usings + "[EcsSystem] public partial class Bad { private void Execute(ref Position p) { } }" + Neighbour;
        const string otherFile = "namespace N; public static class Other { }";
        CSharpCompilation first = Compile(source).AddSyntaxTrees(CSharpSyntaxTree.ParseText(otherFile, GeneratorHarness.ParseOptions, "Game/Other.cs", cancellationToken: TestContext.Current.CancellationToken));
        GeneratorDriver driver = GeneratorHarness.CreateDriver(new SystemGenerator().AsSourceGenerator())
            .RunGenerators(first, TestContext.Current.CancellationToken);

        string edited = otherFile.Replace("Other { }", "Other { public static int Count() => 1; }", StringComparison.Ordinal);
        CSharpCompilation second = first.ReplaceSyntaxTree(first.SyntaxTrees[1], CSharpSyntaxTree.ParseText(edited, GeneratorHarness.ParseOptions, "Game/Other.cs", cancellationToken: TestContext.Current.CancellationToken));
        GeneratorRunResult result = Assert.Single(driver.RunGenerators(second, TestContext.Current.CancellationToken).GetRunResult().Results);

        IncrementalStepRunReason[] outputs = [.. result.TrackedOutputSteps["SourceOutput"].SelectMany(step => step.Outputs).Select(output => output.Reason)];
        Assert.Equal(2, outputs.Length);
        Assert.All(outputs, reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        AssertDiagnostic(Assert.Single(result.Diagnostics), source, "BE2006", "System 'N.Bad' must be a 'sealed partial class' with exactly one 'Execute' method: it is not sealed", "Bad");
        Assert.Equal(["N.Good"], Emitted(result));
    }

    private static void AssertDiagnostic(Diagnostic diagnostic, string source, string id, string message, string marker)
    {
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));

        // The marker's first occurrence: the class's identifier (BE2006), the parameter, or Execute's identifier.
        int start = source.IndexOf(marker, StringComparison.Ordinal);
        TextSpan span = new(start, marker.Length);
        FileLinePositionSpan lines = diagnostic.Location.GetLineSpan();
        Assert.Equal(FilePath, lines.Path);
        Assert.Equal(span, diagnostic.Location.SourceSpan);
        Assert.Equal(SourceText.From(source).Lines.GetLinePositionSpan(span), lines.Span);
    }

    private static (string Source, GeneratorRunResult Result) Run(string declaration)
    {
        string source = Usings + declaration + Neighbour;
        return (source, GeneratorHarness.RunReporting(new SystemGenerator().AsSourceGenerator(), Compile(source), TestContext.Current.CancellationToken));
    }

    private static CSharpCompilation Compile(string source) =>
        CSharpCompilation.Create(
            "GeneratorTestInput",
            [CSharpSyntaxTree.ParseText(source, GeneratorHarness.ParseOptions, FilePath, cancellationToken: TestContext.Current.CancellationToken)],
            SystemSnippet.References,
            GeneratorHarness.StrictOptions);

    // The systems that got a generated file, by full name, in ordinal order: the hint name up to its hash.
    private static string[] Emitted(GeneratorRunResult result) =>
        [.. result.GeneratedSources.Select(s => s.HintName[..s.HintName.LastIndexOf('.', s.HintName.Length - ".g.cs".Length - 1)]).Order(StringComparer.Ordinal)];
}
