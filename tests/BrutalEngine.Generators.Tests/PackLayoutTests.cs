using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace BrutalEngine.Generators.Tests;

public sealed class PackLayoutTests
{
    private const string GeneratorEntry = "analyzers/dotnet/cs/BrutalEngine.Generators.dll";
    private static TimeSpan PackTimeout { get; } = TimeSpan.FromMinutes(4);

    [Fact]
    public async Task WorldPackage_ContainsGenerator()
    {
        // Packs the already built World project into a fresh temporary directory (CI packs only after the tests run),
        // as RuntimePropsTests does: --no-build packs this run's configuration, the package and nuspec go to the
        // temporary directory, and package validation is off, so nothing is written under the repository.
        string output = Path.Combine(Path.GetTempPath(), "BrutalEngine.Generators.Tests", "pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        try
        {
            await PackWorldAsync(output);
            string package = Assert.Single(Directory.GetFiles(output, "BrutalEngine.World.*.nupkg"));
            using ZipArchive archive = ZipFile.OpenRead(package);

            // The generator, and nothing else, as an analyzer; never as a package dependency.
            Assert.Equal(
                [GeneratorEntry],
                archive.Entries.Select(e => e.FullName).Where(n => n.StartsWith("analyzers/", StringComparison.Ordinal)));
            XDocument nuspec;
            using (Stream stream = archive.GetEntry("BrutalEngine.World.nuspec")!.Open())
            {
                nuspec = await XDocument.LoadAsync(stream, LoadOptions.None, TestContext.Current.CancellationToken);
            }

            string[] dependencies = [.. nuspec.Descendants().Where(e => e.Name.LocalName == "dependency").Select(e => (string)e.Attribute("id")!)];
            Assert.Contains("BrutalEngine.Core", dependencies);
            Assert.DoesNotContain("BrutalEngine.Generators", dependencies);

            // A consumer: the packaged generators, exactly the component and system generators, loaded as the compiler
            // loads analyzers and run over code that references the packaged World assembly, give the component its
            // IComponent implementation and the system its ISystem implementation.
            string generatorPath = Extract(archive, GeneratorEntry, output);
            string worldPath = Extract(archive, "lib/net11.0/BrutalEngine.World.dll", output);
            ImmutableArray<ISourceGenerator> generators = new AnalyzerFileReference(generatorPath, new GeneratorHarness.IsolatedAnalyzerLoader("PackagedGenerator"))
                .GetGenerators(LanguageNames.CSharp);
            Assert.Equal(["ComponentGenerator", "SystemGenerator"], generators.Select(g => g.GetGeneratorType().Name).Order(StringComparer.Ordinal));
            const string consumer = """
                using BrutalEngine.World;

                namespace Consumer;

                [Component]
                public partial struct Velocity
                {
                    public float X;
                }

                [EcsSystem]
                public sealed partial class MoveSystem
                {
                    private void Execute(ref Velocity velocity) => velocity.X += 1;
                }

                public static class Use
                {
                    public static ComponentInfo Info() => Of<Velocity>();

                    public static ISystem System() => new MoveSystem();

                    private static ComponentInfo Of<T>()
                        where T : IComponent
                        => T.Info;
                }
                """;
            GeneratorDriver driver = CSharpGeneratorDriver.Create(generators, parseOptions: GeneratorHarness.ParseOptions)
                .RunGeneratorsAndUpdateCompilation(
                    GeneratorHarness.Compile(GeneratorHarness.References(worldPath), consumer),
                    out Compilation compiled,
                    out ImmutableArray<Diagnostic> generatorDiagnostics,
                    TestContext.Current.CancellationToken);
            Assert.Empty(generatorDiagnostics);
            Assert.All(driver.GetRunResult().Results, r => Assert.Null(r.Exception));

            // Each full name, then its FNV-1a 64 (computed outside this code base).
            Assert.Equal(
                ["Consumer.MoveSystem.9AA46B5ECDC5968D.g.cs", "Consumer.Velocity.6B41915A0FA4FEF2.g.cs"],
                driver.GetRunResult().GeneratedTrees.Select(t => Path.GetFileName(t.FilePath)).Order(StringComparer.Ordinal));
            Assert.Empty(GeneratorHarness.Problems(compiled.GetDiagnostics(TestContext.Current.CancellationToken)));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    private static async Task PackWorldAsync(string output)
    {
        string root = TestPaths.RepositoryRoot;
        ProcessStartInfo start = new("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = root,
        };
        foreach (string argument in (string[])
            [
                "pack", Path.Combine(root, "src", "BrutalEngine.World", "BrutalEngine.World.csproj"), "-c", TestPaths.Configuration,
                "--no-build", "--no-restore", "-o", output, "-p:NuspecOutputPath=" + Path.Combine(output, "nuspec") + Path.DirectorySeparatorChar,
                "-p:EnablePackageValidation=false", "-nologo",
            ])
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(PackTimeout))
        {
            // Wait for the killed tree to exit, so its files are closed before the caller deletes them.
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail($"dotnet pack didn't finish in {PackTimeout}.");
        }

        string log = await stdout + await stderr;
        Assert.True(process.ExitCode == 0, $"dotnet pack exited with {process.ExitCode}:\n{log}");
    }

    private static string Extract(ZipArchive archive, string entryName, string directory)
    {
        ZipArchiveEntry entry = archive.GetEntry(entryName) ?? throw new InvalidOperationException("No " + entryName + " in the package.");
        string path = Path.Combine(directory, "extracted", Path.GetFileName(entryName));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        entry.ExtractToFile(path);
        return path;
    }
}
