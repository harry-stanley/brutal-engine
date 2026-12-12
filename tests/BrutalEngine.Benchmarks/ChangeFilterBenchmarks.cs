using System;
using BenchmarkDotNet.Attributes;
using BrutalEngine.World;

namespace BrutalEngine.Benchmarks;

/// <summary>
/// Change-filtered iteration (docs/design/world.md, section 5): 1,000,000 entities in about 370 chunks, of which one in
/// ten has a changed <see cref="Position"/> each operation. A <c>Changed&lt;Position&gt;</c> query visits only those.
/// </summary>
[MemoryDiagnoser]
public class ChangeFilterBenchmarks : WorldBenchmark
{
    /// <summary>The entities in the world.</summary>
    public const int EntityCount = 1_000_000;

    // A 24-byte row (two 8-byte components and the entity) gives about 2,700 rows per 64 KiB chunk, so one written
    // entity every 27,000 marks about one chunk in ten.
    private const int WriteStride = 27_000;

    private readonly Entity[] _written = new Entity[((EntityCount - 1) / WriteStride) + 1];
    private EcsWorld? _world;
    private Query? _changed;

    /// <summary>Spawns the entities and builds the filtered query.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _world = CreateWorld(EntityCount);
        for (int i = 0; i < EntityCount; i++)
        {
            Entity entity = _world.Spawn(new Position { X = i }, new Velocity { X = 1 });
            if (i % WriteStride == 0)
            {
                _written[i / WriteStride] = entity;
            }
        }

        _changed = _world.Query().Changed<Position>().Read<Velocity>().Build();
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _changed?.Dispose();
            _world?.Dispose();
        }
    }

    /// <summary>The sum of the positions the last <see cref="WriteThenIterateChanged"/> read.</summary>
    internal float LastSum { get; private set; }

    /// <summary>The chunks the filtered query yielded in the last <see cref="WriteThenIterateChanged"/>.</summary>
    internal int LastChunkCount { get; private set; }

    /// <summary>The entities each operation writes, each in a chunk of its own.</summary>
    internal int WrittenCount => _written.Length;

    /// <summary>
    /// Writes one position in every tenth chunk, then sums the positions in the chunks the query yields (kept in
    /// <see cref="LastSum"/>, so the loop can't be removed).
    /// </summary>
    [Benchmark]
    public void WriteThenIterateChanged()
    {
        foreach (Entity entity in _written)
        {
            _world!.Write<Position>(entity).X += 1;
        }

        float sum = 0;
        int chunks = 0;
        foreach (ChunkView chunk in _changed!)
        {
            chunks++;
            ReadOnlySpan<Position> positions = chunk.Read<Position>();
            for (int i = 0; i < positions.Length; i++)
            {
                sum += positions[i].X;
            }
        }

        LastSum = sum;
        LastChunkCount = chunks;
    }
}
