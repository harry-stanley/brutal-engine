using System;
using BenchmarkDotNet.Attributes;
using BrutalEngine.World;

namespace BrutalEngine.Benchmarks;

/// <summary>
/// ADR-0006's iteration target: 1,000,000 entities with two components, iterated in under 1 ms (docs/design/world.md,
/// section 12). Every entity holds <see cref="Position"/> and <see cref="Velocity"/>, so they fill one archetype's
/// chunks; each operation integrates every position once.
/// </summary>
[MemoryDiagnoser]
public class IterationBenchmarks : WorldBenchmark
{
    /// <summary>The number of entities iterated.</summary>
    public const int EntityCount = 1_000_000;

    private const float DeltaSeconds = 1f / 60f;

    private EcsWorld? _world;
    private Query? _query;
    private Schedule? _schedule;

    /// <summary>Spawns the entities, builds the hand-written loop's query and adds the generated system.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _world = CreateWorld(EntityCount);
        for (int i = 0; i < EntityCount; i++)
        {
            _ = _world.Spawn(new Position { X = i }, new Velocity { X = 1, Y = 2 });
        }

        _query = _world.Query().Write<Position>().Read<Velocity>().Build();
        _schedule = _world.Schedules[ScheduleLabel.Update];
        _schedule.Add(new IntegrateSystem(), new SystemOptions { Name = nameof(IntegrateSystem) });
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _query?.Dispose();
            _world?.Dispose();
        }
    }

    /// <summary>A hand-written chunk loop over a standalone query: spans per chunk, a plain loop per row.</summary>
    [Benchmark(Baseline = true)]
    public void HandWrittenChunkLoop()
    {
        foreach (ChunkView chunk in _query!)
        {
            Span<Position> positions = chunk.Write<Position>();
            ReadOnlySpan<Velocity> velocities = chunk.Read<Velocity>();
            for (int i = 0; i < positions.Length; i++)
            {
                positions[i].X += velocities[i].X * DeltaSeconds;
                positions[i].Y += velocities[i].Y * DeltaSeconds;
            }
        }
    }

    /// <summary>
    /// The same work in a generated system (<see cref="IntegrateSystem"/>), run through its schedule: the timing
    /// includes <see cref="Schedule.Run"/>'s own work (the tick advance and the end-of-run playback of an empty buffer).
    /// </summary>
    [Benchmark]
    public void GeneratedSystem() => _schedule!.Run(TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60));
}

/// <summary>The generated system <see cref="IterationBenchmarks.GeneratedSystem"/> runs.</summary>
[EcsSystem]
internal sealed partial class IntegrateSystem
{
    private static void Execute(in SystemContext context, ref Position position, in Velocity velocity)
    {
        position.X += velocity.X * context.DeltaSeconds;
        position.Y += velocity.Y * context.DeltaSeconds;
    }
}
