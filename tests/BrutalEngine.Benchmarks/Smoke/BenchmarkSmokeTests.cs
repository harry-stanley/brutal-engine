using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BenchmarkDotNet.Attributes;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Benchmarks.Smoke;

/// <summary>
/// Runs every benchmark in this assembly the way BenchmarkDotNet would, without timing it: the suite's global setup,
/// one warm-up invocation, one measured invocation and the global cleanup. The measured invocation must allocate no
/// managed bytes (ADR-0006, docs/design/world.md section 10), and the cleanup must free every native allocation the
/// suite's worlds made. Benchmarks are found by their <see cref="BenchmarkAttribute"/>, so a new one is covered
/// without editing this test.
/// </summary>
public sealed class BenchmarkSmokeTests
{
    // Tracking-table room for every live native allocation of the largest suite, so the measured invocation can't see
    // the tracking allocator's own table grow.
    private const int TrackedAllocations = 4096;

    // Suite shapes this harness doesn't run as BenchmarkDotNet would, so a suite that uses one fails here instead of
    // being smoke-tested with the wrong values.
    private static readonly Type[] _unsupportedAttributes =
    [
        typeof(ParamsAttribute),
        typeof(ParamsSourceAttribute),
        typeof(ParamsAllValuesAttribute),
        typeof(ArgumentsAttribute),
        typeof(ArgumentsSourceAttribute),
        typeof(IterationSetupAttribute),
        typeof(IterationCleanupAttribute),
    ];

    /// <summary>Every benchmark method in this assembly, as (suite full name, method name).</summary>
    /// <returns>The rows of <see cref="EachBenchmark_RunsOnce"/>.</returns>
    public static TheoryData<string, string> Benchmarks()
    {
        TheoryData<string, string> rows = [];
        foreach (Type suite in Suites())
        {
            foreach (MethodInfo method in BenchmarkMethods(suite))
            {
                rows.Add(suite.FullName!, method.Name);
            }
        }

        return rows;
    }

    /// <summary>Every type in this assembly that declares a benchmark method, by full name.</summary>
    /// <returns>The rows of the per-suite checks.</returns>
    public static TheoryData<string> SuiteNames() => [.. Suites().Select(s => s.FullName!)];

    [Theory]
    [MemberData(nameof(Benchmarks))]
    public void EachBenchmark_RunsOnce(string suiteName, string benchmarkName)
    {
        Type suite = SuiteType(suiteName);
        MethodInfo benchmark = suite.GetMethod(benchmarkName, BindingFlags.Public | BindingFlags.Instance)!;
        Assert.Equal(typeof(void), benchmark.ReturnType);
        Assert.Empty(benchmark.GetParameters());

        TrackingAllocator allocator = new(new HeapAllocator(), suiteName, TrackedAllocations);
        var instance = (WorldBenchmark)Activator.CreateInstance(suite)!;
        instance.Allocator = allocator;
        Action invoke = benchmark.CreateDelegate<Action>(instance);
        long allocated;
        try
        {
            RunAll<GlobalSetupAttribute>(instance, benchmark);
            invoke();
            long before = GC.GetAllocatedBytesForCurrentThread();
            invoke();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        finally
        {
            RunAll<GlobalCleanupAttribute>(instance, benchmark);
        }

        Assert.Equal(0, allocated);
        allocator.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(SuiteNames))]
    public void EachSuite_HasMemoryDiagnoser_AndRunsUnderTheHarness(string suiteName)
    {
        Type suite = SuiteType(suiteName);
        Assert.True(suite.IsDefined(typeof(MemoryDiagnoserAttribute), inherit: false), $"{suiteName} has no [MemoryDiagnoser].");
        Assert.True(suite.IsSubclassOf(typeof(WorldBenchmark)), $"{suiteName} doesn't derive from {nameof(WorldBenchmark)}.");
        Assert.True(suite.IsPublic && !suite.IsSealed && !suite.IsAbstract, $"{suiteName} isn't a public, unsealed, concrete class.");
        Assert.Single(Methods<GlobalSetupAttribute>(suite));
        Assert.Single(Methods<GlobalCleanupAttribute>(suite));
        string[] unsupported =
        [
            .. suite.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Where(m => _unsupportedAttributes.Any(a => m.IsDefined(a, inherit: true)))
                .Select(m => m.Name),
        ];
        Assert.Empty(unsupported);
    }

    private static Type SuiteType(string fullName) => typeof(Program).Assembly.GetType(fullName, throwOnError: true)!;

    private static IEnumerable<Type> Suites()
        => typeof(Program).Assembly.GetTypes().Where(t => BenchmarkMethods(t).Any()).OrderBy(t => t.FullName, StringComparer.Ordinal);

    private static IEnumerable<MethodInfo> BenchmarkMethods(Type type)
        => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.IsDefined(typeof(BenchmarkAttribute), inherit: false))
            .OrderBy(m => m.Name, StringComparer.Ordinal);

    private static IEnumerable<MethodInfo> Methods<TAttribute>(Type suite)
        where TAttribute : Attribute
        => suite.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(m => m.IsDefined(typeof(TAttribute), inherit: true));

    // Runs the suite's setup or cleanup methods that apply to the benchmark, as BenchmarkDotNet matches their Targets.
    private static void RunAll<TAttribute>(WorldBenchmark instance, MethodInfo benchmark)
        where TAttribute : TargetedAttribute
    {
        foreach (MethodInfo method in Methods<TAttribute>(instance.GetType()))
        {
            if (method.GetCustomAttribute<TAttribute>(inherit: true)!.Match(benchmark))
            {
                _ = method.Invoke(instance, null);
            }
        }
    }
}
