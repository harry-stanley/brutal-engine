using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BrutalEngine.Analyzers;
using BrutalEngine.Core;
using BrutalEngine.World;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace BrutalEngine.Generators.Tests;

/// <summary>
/// Compiles snippets, runs a generator over them, and checks the result under the repository's compile rules with
/// BrutalEngine.Analyzers and the NativeAOT, trim and single-file analyzers; the SDK's CA and IDE analyzers don't run.
/// </summary>
internal static class GeneratorHarness
{
    private static readonly ImmutableArray<MetadataReference> _framework = CreateFrameworkReferences();

    public static CSharpParseOptions ParseOptions { get; } = new(LanguageVersion.Latest);

    /// <summary>
    /// The repository's compile rules (Directory.Build.props): every warning an error, at every warning level, with
    /// nullable reference types on.
    /// </summary>
    public static CSharpCompilationOptions StrictOptions { get; } = new(
        OutputKind.DynamicallyLinkedLibrary,
        nullableContextOptions: NullableContextOptions.Enable,
        generalDiagnosticOption: ReportDiagnostic.Error,
        warningLevel: 9999);

    /// <summary>The framework, BrutalEngine.Core and the given BrutalEngine.World (default: the one this project builds).</summary>
    public static ImmutableArray<MetadataReference> References(string? worldPath = null) =>
    [
        .. _framework,
        MetadataReference.CreateFromFile(typeof(Result).Assembly.Location),
        MetadataReference.CreateFromFile(worldPath ?? typeof(ComponentInfo).Assembly.Location),
    ];

    public static CSharpCompilation Compile(ImmutableArray<MetadataReference> references, params string[] sources) =>
        CSharpCompilation.Create(
            "GeneratorTestInput",
            sources.Select(source => CSharpSyntaxTree.ParseText(source, ParseOptions)),
            references,
            StrictOptions);

    /// <summary>A driver that records every pipeline step, so tests can see what ran again.</summary>
    public static GeneratorDriver CreateDriver(ISourceGenerator generator) =>
        CSharpGeneratorDriver.Create(
            [generator],
            parseOptions: ParseOptions,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    /// <summary>Runs <paramref name="generator"/> once; a generator that throws fails the test here.</summary>
    public static (Compilation Output, GeneratorRunResult Result) Run(ISourceGenerator generator, Compilation input, CancellationToken cancellationToken)
    {
        GeneratorDriver driver = CreateDriver(generator)
            .RunGeneratorsAndUpdateCompilation(input, out Compilation output, out ImmutableArray<Diagnostic> diagnostics, cancellationToken);
        Assert.Empty(diagnostics);
        GeneratorRunResult result = Assert.Single(driver.GetRunResult().Results);
        Assert.Null(result.Exception);
        return (output, result);
    }

    /// <summary>
    /// Runs <paramref name="generator"/> once and returns what it emitted and the diagnostics it reported; a generator
    /// that throws fails the test here.
    /// </summary>
    public static GeneratorRunResult RunReporting(ISourceGenerator generator, Compilation input, CancellationToken cancellationToken)
    {
        GeneratorRunResult result = Assert.Single(CreateDriver(generator).RunGenerators(input, cancellationToken).GetRunResult().Results);
        Assert.Null(result.Exception);
        return result;
    }

    /// <summary>Every diagnostic that isn't hidden: under <see cref="StrictOptions"/> any warning shows as an error.</summary>
    public static string[] Problems(IEnumerable<Diagnostic> diagnostics) =>
        [.. diagnostics.Where(d => d.Severity != DiagnosticSeverity.Hidden).Select(d => d.ToString())];

    /// <summary>
    /// The analyzers an engine library builds with: BrutalEngine.Analyzers, plus the NativeAOT, trim and single-file
    /// analyzers of an <c>IsAotCompatible</c> library (ILLink.RoslynAnalyzer from the Microsoft.NET.ILLink.Tasks version
    /// BrutalEngine.World's lock file pins).
    /// </summary>
    public static ImmutableArray<DiagnosticAnalyzer> BuildAnalyzers()
    {
        string packages = typeof(GeneratorHarness).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "NuGetPackageRoot").Value!;
        using var lockFile = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot, "src", "BrutalEngine.World", "packages.lock.json")));
        string version = lockFile.RootElement.GetProperty("dependencies").GetProperty("net11.0")
            .GetProperty("Microsoft.NET.ILLink.Tasks").GetProperty("resolved").GetString()!;
        string path = Path.Combine(packages, "microsoft.net.illink.tasks", version, "analyzers", "dotnet", "cs", "ILLink.RoslynAnalyzer.dll");
        ImmutableArray<DiagnosticAnalyzer> analyzers = new AnalyzerFileReference(path, new IsolatedAnalyzerLoader("ILLink")).GetAnalyzers(LanguageNames.CSharp);
        Assert.False(analyzers.IsEmpty, "No analyzers loaded from " + path);
        return [.. analyzers, new DiscardedStatusResultAnalyzer()];
    }

    /// <summary>Runs <paramref name="analyzers"/> with the switches <c>IsAotCompatible</c> sets turned on.</summary>
    public static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        Compilation compilation,
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> properties = new()
        {
            ["build_property.EnableAotAnalyzer"] = "true",
            ["build_property.EnableTrimAnalyzer"] = "true",
            ["build_property.EnableSingleFileAnalyzer"] = "true",
        };
        AnalyzerOptions options = new([], new GlobalOptionsProvider(properties));
        return compilation.WithAnalyzers(analyzers, options).GetAllDiagnosticsAsync(cancellationToken);
    }

    private static ImmutableArray<MetadataReference> CreateFrameworkReferences()
    {
        string trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return
        [
            .. trusted
                .Split(Path.PathSeparator)
                .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal)
                    || Path.GetFileName(path) is "mscorlib.dll" or "netstandard.dll")
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)),
        ];
    }

    /// <summary>
    /// Loads analyzer and generator assemblies into their own load context, from a stream so the file isn't locked and
    /// its temporary directory can be deleted. Roslyn itself resolves from the default context.
    /// </summary>
    internal sealed class IsolatedAnalyzerLoader(string name) : IAnalyzerAssemblyLoader
    {
        private readonly AssemblyLoadContext _context = new(name);

        public void AddDependencyLocation(string fullPath)
        {
        }

        public Assembly LoadFromPath(string fullPath)
        {
            using FileStream stream = File.OpenRead(fullPath);
            return _context.LoadFromStream(stream);
        }
    }

    private sealed class GlobalOptionsProvider(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        private readonly Options _options = new(values);

        public override AnalyzerConfigOptions GlobalOptions => _options;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;

        private sealed class Options(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
                values.TryGetValue(key, out value);
        }
    }
}
