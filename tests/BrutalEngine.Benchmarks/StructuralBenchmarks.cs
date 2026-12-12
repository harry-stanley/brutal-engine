using BenchmarkDotNet.Attributes;
using BrutalEngine.World;

namespace BrutalEngine.Benchmarks;

/// <summary>
/// Direct structural changes on the world, without a command buffer, for comparison with
/// <see cref="CommandBufferBenchmarks"/>: 100,000 entities per operation among 1,000,000 of the same archetype.
/// </summary>
[MemoryDiagnoser]
public class StructuralBenchmarks : WorldBenchmark
{
    /// <summary>The entities that exist throughout.</summary>
    public const int BackgroundCount = 1_000_000;

    /// <summary>The entities changed per operation.</summary>
    public const int ChangeCount = 100_000;

    private readonly Entity[] _existing = new Entity[ChangeCount];
    private readonly Entity[] _spawned = new Entity[ChangeCount];
    private EcsWorld? _world;

    /// <summary>Spawns the background entities; every tenth one is changed by <see cref="AddRemoveComponent"/>.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _world = CreateWorld(BackgroundCount + ChangeCount);
        for (int i = 0; i < BackgroundCount; i++)
        {
            Entity entity = _world.Spawn(new Position { X = i }, new Velocity { X = 1 });
            if (i % (BackgroundCount / ChangeCount) == 0)
            {
                _existing[i / (BackgroundCount / ChangeCount)] = entity;
            }
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _world?.Dispose();
        }
    }

    /// <summary>Spawns 100,000 entities, then despawns them in spawn order.</summary>
    [Benchmark(Baseline = true)]
    public void SpawnDespawn()
    {
        for (int i = 0; i < ChangeCount; i++)
        {
            _spawned[i] = _world!.Spawn(new Position { X = i }, new Velocity { X = 1 });
        }

        for (int i = 0; i < ChangeCount; i++)
        {
            _world!.Despawn(_spawned[i]);
        }
    }

    /// <summary>Adds <see cref="Health"/> to 100,000 existing entities, then removes it: two archetype moves each.</summary>
    [Benchmark]
    public void AddRemoveComponent()
    {
        for (int i = 0; i < ChangeCount; i++)
        {
            _world!.Add(_existing[i], new Health { Value = i });
        }

        for (int i = 0; i < ChangeCount; i++)
        {
            _ = _world!.Remove<Health>(_existing[i]);
        }
    }
}
