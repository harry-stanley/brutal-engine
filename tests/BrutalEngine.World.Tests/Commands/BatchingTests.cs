using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// Steady batched recording and playback allocate no managed memory and, once the stream, the entity table and the
/// chunk pool have grown to a round's size, make no allocator calls (docs/design/world.md, section 6, "Record format").
/// Measured on this thread, with background collection off in this test host (AllocationMeasurementTests).
/// </summary>
public sealed class BatchingTests
{
    private const int SteadyRounds = 50;
    private const int BatchRows = 40;

    [Fact]
    public void Steady_DoesNotAllocate()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = EntityTestSupport.NewWorld(tracking, initialEntityCapacity: 1024))
        {
            using CommandBuffer buffer = new(world, 8);
            Round round = new(BatchRows);

            // Warm up the exact calls measured below, with the same generic instantiations, so the stream, the entity
            // table and the chunk pool have grown to a round's size and every path is compiled.
            round.Record(buffer);
            buffer.Playback();
            round.Record(buffer);
            buffer.Playback();

            long nativeAllocations = tracking.TotalAllocationCount;
            int runs = buffer.SpawnRun.RunCount;
            int despawnRuns = buffer.DespawnRun.RunCount;
            int moved = buffer.DespawnRun.MovedRowCount;
            long recordAllocated = 0;
            long playbackAllocated = 0;
            long checksum = 0;
            for (int i = 0; i < SteadyRounds; i++)
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                round.Record(buffer);
                long recorded = GC.GetAllocatedBytesForCurrentThread();
                buffer.Playback();
                playbackAllocated += GC.GetAllocatedBytesForCurrentThread() - recorded;
                recordAllocated += recorded - start;
                checksum += world.EntityCount + buffer.LastPlaybackSkippedCount + round.Entities[BatchRows - 1].Index;
            }

            Assert.Equal(0, recordAllocated);
            Assert.Equal(0, playbackAllocated);
            Assert.Equal(nativeAllocations, tracking.TotalAllocationCount);
            Assert.NotEqual(0, checksum);

            // Every round batched its spawn runs (the single spawns, each spawn arity and each batch arity) and its one
            // despawn run, and left the world empty.
            Assert.Equal(runs + (SteadyRounds * Round.RunsPerRound), buffer.SpawnRun.RunCount);
            Assert.Equal(despawnRuns + SteadyRounds, buffer.DespawnRun.RunCount);
            Assert.True(buffer.DespawnRun.MovedRowCount > moved, "No despawn in the measured rounds moved a row.");
            Assert.Equal(1, world.EntityCount);
            Assert.Equal(1, buffer.LastPlaybackSkippedCount);
        }

        tracking.ThrowIfLeaks();
    }

    /// <summary>
    /// One round of commands: a run of single spawns of every arity, a batch of every arity, a despawn of an entity
    /// already dead (skipped), and the despawns of everything the round spawned but its last single spawn, which
    /// survives until the next round despawns it. The rows below that survivor go, so removals move it: the despawn
    /// run's moved-row path runs in every round, and the world returns to the same single entity.
    /// </summary>
    private sealed class Round(int rows)
    {
        public const int RunsPerRound = 10;

        private readonly Payload[] _payloads = SpawnBatchTests.Payloads(rows);
        private readonly Health[] _healths = SpawnBatchTests.Healths(rows);
        private readonly Marker[] _markers = new Marker[rows];
        private readonly Position[] _positions = SpawnBatchTests.Positions(rows);
        private readonly Entity[] _singles = new Entity[rows];
        private readonly Entity[][] _batches = [new Entity[rows], new Entity[rows], new Entity[rows], new Entity[rows]];
        private readonly Entity[] _spawns = new Entity[5];
        private Entity _carried;

        public Entity[] Entities => _batches[3];

        public void Record(CommandBuffer buffer)
        {
            for (int i = 0; i < rows; i++)
            {
                _singles[i] = buffer.Spawn(new Payload(i), new Health(i));
            }

            _spawns[0] = buffer.Spawn();
            _spawns[1] = buffer.Spawn(new Position(1, 2));
            _spawns[2] = buffer.Spawn(new Position(1, 2), new Health(3));
            _spawns[3] = buffer.Spawn(new Position(1, 2), new Health(3), default(Marker));
            _spawns[4] = buffer.Spawn(new Position(1, 2), new Health(3), default(Marker), new Payload(4));
            buffer.SpawnBatch<Payload>(_payloads, _batches[0]);
            buffer.SpawnBatch<Payload, Health>(_payloads, _healths, _batches[1]);
            buffer.SpawnBatch<Payload, Health, Marker>(_payloads, _healths, _markers, _batches[2]);
            buffer.SpawnBatch<Payload, Health, Marker, Position>(_payloads, _healths, _markers, _positions, _batches[3]);
            buffer.Despawn(_spawns[0]);
            buffer.Despawn(_spawns[0]);
            if (!_carried.IsNull)
            {
                buffer.Despawn(_carried);
            }

            DespawnAll(buffer, _singles.AsSpan(0, rows - 1));
            _carried = _singles[rows - 1];
            DespawnAll(buffer, _spawns.AsSpan(1));
            foreach (Entity[] batch in _batches)
            {
                DespawnAll(buffer, batch);
            }
        }

        private static void DespawnAll(CommandBuffer buffer, ReadOnlySpan<Entity> entities)
        {
            foreach (Entity entity in entities)
            {
                buffer.Despawn(entity);
            }
        }
    }
}
