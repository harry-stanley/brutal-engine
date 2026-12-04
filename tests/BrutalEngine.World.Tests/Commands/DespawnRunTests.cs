using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Structural;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// Batched playback of despawn runs: dead and duplicate targets dropped once, removal sorted by archetype, then chunk
/// and row descending, a pending target, and the run's scratch (docs/design/world.md, section 6, "Playback order").
/// </summary>
public sealed class DespawnRunTests
{
    [Fact]
    public void DuplicatesAndDead_DroppedOnce()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld batched = EntityTestSupport.NewWorld(tracking))
        using (EcsWorld reference = EntityTestSupport.NewWorld(tracking))
        {
            Entity[] entities = SpawnHealths(batched, 10);
            Assert.Equal(entities, SpawnHealths(reference, 10));
            Entity dead = batched.Spawn();
            batched.Despawn(dead);
            Assert.Equal(dead, reference.Spawn());
            reference.Despawn(dead);
            using CommandBuffer fast = new(batched);
            using CommandBuffer slow = new(reference) { BatchingEnabled = false };
            foreach (CommandBuffer buffer in (CommandBuffer[])[fast, slow])
            {
                // A spawn of this buffer despawned twice, a target three times, a dead one, one outside the table.
                Entity own = buffer.Spawn(new Health(50));
                buffer.Despawn(entities[3]);
                buffer.Despawn(own);
                buffer.Despawn(entities[3]);
                buffer.Despawn(dead);
                buffer.Despawn(entities[7]);
                buffer.Despawn(new Entity(999, 1));
                buffer.Despawn(own);
                buffer.Despawn(entities[3]);
            }

            fast.Playback();
            slow.Playback();

            Assert.Equal(1, fast.DespawnRun.RunCount);
            Assert.Equal(5, fast.LastPlaybackSkippedCount);
            Assert.Equal(5, slow.LastPlaybackSkippedCount);
            Assert.Equal(8, batched.EntityCount);
            for (int i = 0; i < entities.Length; i++)
            {
                Assert.Equal(i is not (3 or 7), batched.IsAlive(entities[i]));
                if (batched.IsAlive(entities[i]))
                {
                    Assert.Equal(i, batched.Get<Health>(entities[i]).Value);
                }
            }

            // Each target was freed once, and in recording order: later spawns reuse the same slots in both worlds.
            Assert.Equal(entities[3].Generation + 1, CommandTestSupport.SlotGeneration(batched, entities[3]));
            for (int i = 0; i < 4; i++)
            {
                Assert.Equal(reference.Spawn(), batched.Spawn());
            }

            StructuralSupport.AssertDense(batched);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Deterministic()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld first = EntityTestSupport.NewWorld(tracking))
        using (EcsWorld second = EntityTestSupport.NewWorld(tracking))
        {
            Entity[] healths = SpawnHealths(first, 10);
            Entity[] positions = [first.Spawn(new Position(0, 0)), first.Spawn(new Position(1, 1)), first.Spawn(new Position(2, 2))];
            Assert.Equal(healths, SpawnHealths(second, 10));
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(positions[i], second.Spawn(new Position(i, i)));
            }

            // Rows 5, 9, 2 and 8 of the Health archetype, with the Position archetype's row 0 in between.
            int moved = 0;
            foreach (EcsWorld world in (EcsWorld[])[first, second])
            {
                using CommandBuffer buffer = new(world);
                buffer.Despawn(healths[5]);
                buffer.Despawn(healths[9]);
                buffer.Despawn(positions[0]);
                buffer.Despawn(healths[2]);
                buffer.Despawn(healths[8]);
                buffer.Playback();
                moved = buffer.DespawnRun.MovedRowCount;
            }

            // Removed from the last row down: 9 and 8 are last when removed, so nothing moves; then row 7's entity fills
            // row 5, row 6's fills row 2, and the Position archetype's last row fills its row 0.
            Assert.Equal(3, moved);
            Entity[] expected = [healths[0], healths[1], healths[6], healths[3], healths[4], healths[7]];
            Assert.Equal(expected, RowsOf(first, healths[0]));
            Assert.Equal(expected, RowsOf(second, healths[0]));
            Assert.Equal([positions[2], positions[1]], RowsOf(first, positions[1]));
            Assert.Equal([positions[2], positions[1]], RowsOf(second, positions[1]));
            foreach (Entity entity in expected)
            {
                Assert.Equal((int)entity.Index, first.Get<Health>(entity).Value);
            }

            StructuralSupport.AssertDense(first);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void TailRows_MoveNothing()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity[] entities = SpawnHealths(world, 10);
            using CommandBuffer buffer = new(world);
            buffer.Despawn(entities[7]);
            buffer.Despawn(entities[9]);
            buffer.Despawn(entities[8]);

            buffer.Playback();

            Assert.Equal(0, buffer.DespawnRun.MovedRowCount);
            Assert.Equal(entities[..7], RowsOf(world, entities[0]));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void LaterChunkFirst_KeepsEveryTargetInPlaceUntilRemoved()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            // Two chunks; chunk 1 holds a single row. Chunk 0's row 1 is recorded first.
            Entity probe = world.Spawn(new Payload(0), new Health(0));
            int capacity = ArchetypeOf(world, probe).Layout.Capacity;
            var entities = new Entity[capacity + 1];
            entities[0] = probe;
            for (int i = 1; i < entities.Length; i++)
            {
                entities[i] = world.Spawn(new Payload(i), new Health(i));
            }

            using CommandBuffer buffer = new(world);
            buffer.Despawn(entities[1]);
            buffer.Despawn(entities[capacity]);

            buffer.Playback();

            // Chunk 1's row went first (it was the last row), then chunk 0's last row filled row 1.
            Assert.Equal(1, buffer.DespawnRun.MovedRowCount);
            Assert.Equal(1, world.ChunkCount);
            Entity[] rows = RowsOf(world, entities[0]);
            Assert.Equal(capacity - 1, rows.Length);
            Assert.Equal(entities[capacity - 1], rows[1]);
            for (int i = 0; i < rows.Length; i++)
            {
                Assert.Equal((int)rows[i].Index, world.Get<Health>(rows[i]).Value);
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void MovedRow_StampsTheChunkItFilled()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity[] entities = SpawnHealths(world, 4);
            Archetype archetype = ArchetypeOf(world, entities[0]);
            uint spawned = world.ChangeTick;
            using CommandBuffer buffer = new(world);
            buffer.Despawn(entities[3]);

            buffer.Playback();

            // The last row went without a move: the chunk keeps its tick.
            Assert.Equal(spawned, archetype.Chunks.GetChanged(0)[0]);
            buffer.Despawn(entities[0]);
            buffer.Playback();
            Assert.Equal(world.ChangeTick, archetype.Chunks.GetChanged(0)[0]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void RowMovedFromALaterChunk_StampsOnlyTheChunkItFilled()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            // Two chunks, chunk 1 with three rows: removing a row of chunk 0 moves chunk 1's last row into it, and chunk
            // 1 keeps two rows.
            Entity probe = world.Spawn(new Payload(0), new Health(0));
            Archetype archetype = ArchetypeOf(world, probe);
            int capacity = archetype.Layout.Capacity;
            var entities = new Entity[capacity + 3];
            entities[0] = probe;
            for (int i = 1; i < entities.Length; i++)
            {
                entities[i] = world.Spawn(new Payload(i), new Health(i));
            }

            uint spawned = world.ChangeTick;
            world.AdvanceChangeTick();
            using CommandBuffer buffer = new(world);
            buffer.Despawn(entities[1]);

            buffer.Playback();

            Assert.Equal(1, buffer.DespawnRun.MovedRowCount);
            Assert.Equal(2, archetype.Chunks.ChunkCount);
            Assert.Equal(2, archetype.Chunks.GetCount(1));
            Assert.Equal(entities[capacity + 2], EntityTestSupport.EntityAt(archetype, 0, 1));
            Assert.All(archetype.Chunks.GetChanged(0).ToArray(), t => Assert.Equal(world.ChangeTick, t));
            Assert.All(archetype.Chunks.GetChanged(1).ToArray(), t => Assert.Equal(spawned, t));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingTarget_RemovesTheRunBeforeIt_AndThrows(bool batching)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity[] entities = SpawnHealths(world, 4);
            using CommandBuffer other = new(world);
            Entity pending = other.Spawn();
            using CommandBuffer buffer = new(world) { BatchingEnabled = batching };
            buffer.Despawn(entities[0]);
            buffer.Despawn(new Entity(999, 1));
            buffer.Despawn(pending);
            buffer.Despawn(entities[1]);
            Entity later = buffer.Spawn();

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(buffer.Playback);

            Assert.Contains("is pending: another command buffer reserved it", error.Message, StringComparison.Ordinal);
            Assert.False(world.IsAlive(entities[0]));
            Assert.True(world.IsAlive(entities[1]));
            Assert.False(world.IsPending(later));
            Assert.True(world.IsPending(pending));
            Assert.Equal(1, buffer.LastPlaybackSkippedCount);
            Assert.Equal(0, buffer.CommandCount);
            Assert.Equal(3, world.EntityCount);
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ScratchGrowthFails_ChangesNothing()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = EntityTestSupport.NewWorld(failing))
        {
            Entity[] entities = SpawnHealths(world, 5);
            using CommandBuffer buffer = new(world);
            Entity spawned = buffer.Spawn(new Health(9));
            foreach (Entity entity in entities)
            {
                buffer.Despawn(entity);
            }

            // The spawn needs no allocation (its chunk has room), so the first one is the despawn run's scratch.
            failing.FailNext = true;
            _ = Assert.Throws<InsufficientMemoryException>(buffer.Playback);

            Assert.True(world.IsAlive(spawned));
            Assert.All(entities, e => Assert.True(world.IsAlive(e)));
            Assert.Equal(0, buffer.LastPlaybackSkippedCount);
            Assert.Equal(0, buffer.CommandCount);

            // Nothing was half done: the same despawns succeed once memory is back.
            buffer.Despawn(entities[2]);
            buffer.Playback();
            Assert.False(world.IsAlive(entities[2]));
            Assert.Equal(5, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Scratch_KeptAcrossPlaybacks_FreedByDisposeAfterTheWorld()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        EcsWorld world = EntityTestSupport.NewWorld(tracking);
        CommandBuffer buffer = new(world);
        Entity[] entities = SpawnHealths(world, 40);
        for (int i = 0; i < 20; i++)
        {
            buffer.Despawn(entities[i]);
        }

        buffer.Playback();
        long allocations = tracking.TotalAllocationCount;
        for (int i = 20; i < 40; i++)
        {
            buffer.Despawn(entities[i]);
        }

        buffer.Playback();

        Assert.Equal(allocations, tracking.TotalAllocationCount);
        Assert.Equal(0, world.EntityCount);
        world.Dispose();
        buffer.Dispose();
        tracking.ThrowIfLeaks();
    }

    private static Entity[] SpawnHealths(EcsWorld world, int count)
    {
        var entities = new Entity[count];
        for (int i = 0; i < count; i++)
        {
            entities[i] = world.Spawn(new Health(i));
        }

        return entities;
    }

    private static Archetype ArchetypeOf(EcsWorld world, Entity entity)
    {
        Assert.True(world.Entities.TryGetLocation(entity, out EntityRecord record));
        return world.Archetypes[record.Archetype];
    }

    /// <summary>The entities of every row of <paramref name="member"/>'s archetype, chunk by chunk, in row order.</summary>
    private static Entity[] RowsOf(EcsWorld world, Entity member)
    {
        Archetype archetype = ArchetypeOf(world, member);
        var rows = new Entity[archetype.RowCount];
        int next = 0;
        for (int chunk = 0; chunk < archetype.Chunks.ChunkCount; chunk++)
        {
            for (int row = 0; row < archetype.Chunks.GetCount(chunk); row++)
            {
                rows[next++] = EntityTestSupport.EntityAt(archetype, chunk, row);
            }
        }

        return rows;
    }
}
