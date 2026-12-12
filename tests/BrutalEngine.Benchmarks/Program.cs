using System;
using System.Linq;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace BrutalEngine.Benchmarks;

/// <summary>
/// The entry point: <c>bench [BenchmarkDotNet options]</c> runs the suites, and every other command line runs the xUnit
/// smoke test exactly as xUnit's generated entry point would.
/// </summary>
/// <remarks>
/// <para>
/// Example: <c>dotnet run --project tests/BrutalEngine.Benchmarks -c Release -- bench --filter '*'</c>. BenchmarkDotNet's
/// own options follow <c>bench</c> (<c>--list flat</c>, <c>--job short</c>, <c>--artifacts &lt;dir&gt;</c>).
/// </para>
/// <para>
/// Benchmarks always run in this process (<see cref="BenchmarkArguments.ForInProcessRun"/> adds <c>--inProcess</c>):
/// BenchmarkDotNet's default toolchain generates and builds a project inside the build output, under the repository's
/// build settings (warnings as errors, locked restores), which it can't satisfy. In-process runs also keep this
/// project's garbage-collector settings, so <c>MemoryDiagnoser</c> measures what the smoke test measures.
/// </para>
/// </remarks>
internal static class Program
{
    /// <summary>The first argument that selects a benchmark run.</summary>
    public const string BenchCommand = "bench";

    /// <summary>Runs the benchmarks or the smoke test.</summary>
    /// <param name="args">The command line.</param>
    /// <returns>
    /// For a benchmark run, 0 when every benchmark ran and 1 when any failed or the configuration was invalid; for a
    /// test run, the test platform's exit code.
    /// </returns>
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == BenchCommand)
        {
            return RunBenchmarks(args.AsSpan(1).ToArray());
        }

        // What xUnit's generated entry point does: the test platform for dotnet test, xUnit's console runner otherwise.
        return args.Any(arg => arg is "--server" or "--internal-msbuild-node")
            ? Xunit.MicrosoftTestingPlatform.TestPlatformTestFramework.RunAsync(args, SelfRegisteredExtensions.AddSelfRegisteredExtensions).GetAwaiter().GetResult()
            : Xunit.Runner.InProc.SystemConsole.ConsoleRunner.Run(args).GetAwaiter().GetResult();
    }

    private static int RunBenchmarks(string[] args)
    {
        IConfig config = ManualConfig.Create(DefaultConfig.Instance).AddColumn(PercentileColumn.P99);
        Summary[] summaries = [.. BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(BenchmarkArguments.ForInProcessRun(args), config)];
        bool failed = summaries.Any(s => s.HasCriticalValidationErrors || s.Reports.Any(r => !r.Success));
        return failed ? 1 : 0;
    }
}
