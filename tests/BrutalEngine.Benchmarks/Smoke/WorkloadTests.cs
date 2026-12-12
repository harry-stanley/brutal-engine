using System;
using System.Linq;
using BenchmarkDotNet.Running;
using Perfolizer.Mathematics.OutlierDetection;
using Xunit;

namespace BrutalEngine.Benchmarks.Smoke;

/// <summary>
/// Checks that the suites do the work they document and run as they document: a benchmark that silently stops doing
/// its work, or a run configuration that changes what P99 means, passes the allocation and leak checks.
/// </summary>
public sealed class WorkloadTests
{
    [Fact]
    public void CommandBufferBenchmarks_RunConfiguration_IsOneFramePerMeasurement()
    {
        // Resolved by BenchmarkDotNet itself, so this is the job a benchmark run uses, attributes applied.
        BenchmarkCase[] cases = BenchmarkConverter.TypeToBenchmarks(typeof(CommandBufferBenchmarks)).BenchmarksCases;

        Assert.Equal(
            [nameof(CommandBufferBenchmarks.SpawnDespawnInOrder), nameof(CommandBufferBenchmarks.SpawnDespawnShuffled)],
            cases.Select(c => c.Descriptor.WorkloadMethod.Name).Order(StringComparer.Ordinal));
        foreach (BenchmarkCase benchmark in cases)
        {
            Assert.Equal(OutlierMode.DontRemove, benchmark.Job.Accuracy.OutlierMode);
            Assert.Equal(1, benchmark.Job.Run.InvocationCount);
            Assert.Equal(1, benchmark.Job.Run.UnrollFactor);
            Assert.Equal(200, benchmark.Job.Run.IterationCount);
            Assert.Equal(20, benchmark.Job.Run.WarmupCount);
        }
    }

    [Theory]
    [InlineData(nameof(CommandBufferBenchmarks.SpawnDespawnInOrder))]
    [InlineData(nameof(CommandBufferBenchmarks.SpawnDespawnShuffled))]
    public void CommandBufferBenchmarks_AfterFrames_WorldHoldsOnlyTheBackground(string benchmarkName)
    {
        using CommandBufferBenchmarks suite = new();
        Action frame = typeof(CommandBufferBenchmarks).GetMethod(benchmarkName)!.CreateDelegate<Action>(suite);
        suite.Setup();

        frame();
        frame();

        Assert.Equal(CommandBufferBenchmarks.BackgroundCount, suite.WorldEntityCount);
    }

    [Fact]
    public void ChangeFilterBenchmarks_SteadyOperation_YieldsOneChunkPerWrittenEntity()
    {
        using ChangeFilterBenchmarks suite = new();
        suite.Setup();

        // The query's first run yields every chunk; from the second on, only the chunks written since.
        suite.WriteThenIterateChanged();
        suite.WriteThenIterateChanged();

        Assert.Equal(38, suite.WrittenCount);
        Assert.Equal(suite.WrittenCount, suite.LastChunkCount);
    }
}
