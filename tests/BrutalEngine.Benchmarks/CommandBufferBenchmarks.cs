using System;
using BenchmarkDotNet.Attributes;
using BrutalEngine.World;
using BrutalEngine.World.Commands;
using Perfolizer.Mathematics.OutlierDetection;

namespace BrutalEngine.Benchmarks;

/// <summary>
/// ADR-0006's structural target: 100,000 spawns plus 100,000 despawns per frame through a command buffer in under
/// 5 ms, in spawn order and shuffled, at p99 too (docs/design/world.md, sections 6 and 12). Each operation is one frame:
/// record the spawns, play them back, record the despawns, play them back. The world holds 1,000,000 entities of the
/// same archetype throughout, as in the S5 prototype's benchmark.
/// </summary>
/// <remarks>
/// One invocation per iteration and no outlier removal, so every measurement is one frame and the P99 column is the
/// 99th percentile of frames. 200 measured frames per benchmark.
/// </remarks>
[MemoryDiagnoser]
[Outliers(OutlierMode.DontRemove)]
[InvocationCount(1)]
[WarmupCount(20)]
[IterationCount(200)]
public class CommandBufferBenchmarks : WorldBenchmark
{
    /// <summary>The entities that exist throughout.</summary>
    public const int BackgroundCount = 1_000_000;

    /// <summary>The entities spawned and despawned per frame.</summary>
    public const int FrameCount = 100_000;

    // About 40 bytes per spawn record and 16 per despawn record: the stream never grows after the first frame.
    private const int StreamBytes = 8 << 20;

    // A fixed seed: every run despawns in the same order.
    private const int ShuffleSeed = 356;

    private readonly Entity[] _spawned = new Entity[FrameCount];
    private readonly int[] _shuffled = new int[FrameCount];
    private EcsWorld? _world;
    private CommandBuffer? _commands;

    /// <summary>Spawns the background entities, creates the buffer and the shuffled despawn order.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _world = CreateWorld(BackgroundCount + FrameCount);
        for (int i = 0; i < BackgroundCount; i++)
        {
            _ = _world.Spawn(new Position { X = i }, new Velocity { X = 1 });
        }

        _commands = new CommandBuffer(_world, StreamBytes);
        for (int i = 0; i < FrameCount; i++)
        {
            _shuffled[i] = i;
        }

        new Random(ShuffleSeed).Shuffle(_shuffled);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _commands?.Dispose();
            _world?.Dispose();
        }
    }

    /// <summary>The number of entities alive in the suite's world.</summary>
    internal int WorldEntityCount => _world!.EntityCount;

    /// <summary>Despawns in spawn order.</summary>
    [Benchmark(Baseline = true)]
    public void SpawnDespawnInOrder()
    {
        Spawn();
        for (int i = 0; i < FrameCount; i++)
        {
            _commands!.Despawn(_spawned[i]);
        }

        _commands!.Playback();
    }

    /// <summary>Despawns in a shuffled order, the case S5 missed the budget on.</summary>
    [Benchmark]
    public void SpawnDespawnShuffled()
    {
        Spawn();
        for (int i = 0; i < FrameCount; i++)
        {
            _commands!.Despawn(_spawned[_shuffled[i]]);
        }

        _commands!.Playback();
    }

    private void Spawn()
    {
        for (int i = 0; i < FrameCount; i++)
        {
            _spawned[i] = _commands!.Spawn(new Position { X = i }, new Velocity { X = 1 });
        }

        _commands!.Playback();
    }
}
