using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Structural;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// Batched playback of spawn runs: one archetype lookup per run of consecutive spawn records with the same components,
/// runs split where the set changes, chunks filled a chunk at a time, and a chunk failure part way through a run
/// (docs/design/world.md, section 6, "Playback order").
/// </summary>
public sealed class SpawnRunTests
{
    [Fact]
    public void OneLookupPerRun()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);
            var first = new Entity[100];
            for (int i = 0; i < first.Length; i++)
            {
                first[i] = buffer.Spawn(new Payload(i), new Health(1000 + i));
            }

            // The same set in the other order, as a batch: it joins the first run.
            var batch = new Entity[50];
            buffer.SpawnBatch<Health, Payload>(SpawnBatchTests.Healths(50), SpawnBatchTests.Payloads(50), batch);
            var second = new Entity[10];
            for (int i = 0; i < second.Length; i++)
            {
                second[i] = buffer.Spawn(new Position(i, -i));
            }

            var third = new Entity[5];
            for (int i = 0; i < third.Length; i++)
            {
                third[i] = buffer.Spawn(new Payload(i), new Health(1000 + i));
            }

            int lookups = world.Archetypes.SignatureLookups;

            buffer.Playback();

            Assert.Equal(3, world.Archetypes.SignatureLookups - lookups);
            Assert.Equal(3, buffer.SpawnRun.RunCount);
            Assert.Equal(99 + 1 + 9 + 4, buffer.SpawnRun.CachedRecordCount);
            int capacity = ArchetypeOf(world, first[0]).Layout.Capacity;
            Assert.InRange(capacity, 2, 149);
            Assert.Equal(ChunksSpanned(0, 150, capacity) + 1 + ChunksSpanned(150, 5, capacity), buffer.SpawnRun.ChunkCount);
            for (int i = 0; i < 100; i++)
            {
                AssertPayloadHealth(world, first[i], i);
            }

            for (int i = 0; i < 50; i++)
            {
                AssertPayloadHealth(world, batch[i], i);
            }

            for (int i = 0; i < 10; i++)
            {
                Assert.True(EntityComponents.Same(new Position(i, -i), world.Get<Position>(second[i])));
            }

            for (int i = 0; i < 5; i++)
            {
                AssertPayloadHealth(world, third[i], i);
            }

            Assert.Equal(165, world.EntityCount);
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SameSetInAnotherOrder_JoinsTheRun_WithEachValueInItsColumn()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);
            Entity a = buffer.Spawn(new Position(1, 2), new Health(3));
            Entity b = buffer.Spawn(new Health(4), new Position(5, 6));
            var batch = new Entity[2];
            buffer.SpawnBatch<Health, Position>([new Health(7), new Health(8)], [new Position(9, 10), new Position(11, 12)], batch);

            buffer.Playback();

            Assert.Equal(1, buffer.SpawnRun.RunCount);
            Assert.Equal(2, buffer.SpawnRun.CachedRecordCount);
            Assert.True(EntityComponents.Same(new Position(1, 2), world.Get<Position>(a)));
            Assert.Equal(3, world.Get<Health>(a).Value);
            Assert.True(EntityComponents.Same(new Position(5, 6), world.Get<Position>(b)));
            Assert.Equal(4, world.Get<Health>(b).Value);
            Assert.True(EntityComponents.Same(new Position(11, 12), world.Get<Position>(batch[1])));
            Assert.Equal(8, world.Get<Health>(batch[1]).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void DifferentSets_AreNotMerged()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);

            // Same count but another component (joined by a batch of the same set), a superset, another superset of the
            // same count, an empty set, and the first set again.
            Entity position = buffer.Spawn(new Position(1, 2));
            Entity health = buffer.Spawn(new Health(3));
            var batch = new Entity[1];
            buffer.SpawnBatch<Health>([new Health(8)], batch);
            Entity both = buffer.Spawn(new Health(4), new Position(5, 6));
            Entity tagged = buffer.Spawn(new Health(7), default(Marker));
            Entity empty = buffer.Spawn();
            Entity again = buffer.Spawn(new Position(9, 10));
            int lookups = world.Archetypes.SignatureLookups;

            buffer.Playback();

            Assert.Equal(6, buffer.SpawnRun.RunCount);
            Assert.Equal(6, world.Archetypes.SignatureLookups - lookups);
            Assert.Equal(1, buffer.SpawnRun.CachedRecordCount);
            AssertOnly(world, position, hasPosition: true, hasHealth: false, hasMarker: false);
            AssertOnly(world, health, hasPosition: false, hasHealth: true, hasMarker: false);
            AssertOnly(world, both, hasPosition: true, hasHealth: true, hasMarker: false);
            AssertOnly(world, tagged, hasPosition: false, hasHealth: true, hasMarker: true);
            AssertOnly(world, empty, hasPosition: false, hasHealth: false, hasMarker: false);
            AssertOnly(world, batch[0], hasPosition: false, hasHealth: true, hasMarker: false);
            AssertOnly(world, again, hasPosition: true, hasHealth: false, hasMarker: false);
            Assert.Equal(3, world.Get<Health>(health).Value);
            Assert.Equal(7, world.Get<Health>(tagged).Value);
            Assert.Equal(8, world.Get<Health>(batch[0]).Value);
            Assert.True(EntityComponents.Same(new Position(9, 10), world.Get<Position>(again)));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OtherRecordsEndARun()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);
            Entity a = buffer.Spawn(new Health(1));
            buffer.Set(a, new Health(2));
            Entity b = buffer.Spawn(new Health(3));
            buffer.Despawn(b);
            Entity c = buffer.Spawn(new Health(4));

            buffer.Playback();

            Assert.Equal(3, buffer.SpawnRun.RunCount);
            Assert.Equal(0, buffer.SpawnRun.CachedRecordCount);
            Assert.Equal(2, world.Get<Health>(a).Value);
            Assert.False(world.IsAlive(b));
            Assert.Equal(4, world.Get<Health>(c).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void BatchingDisabled_LooksUpEveryRecord()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world) { BatchingEnabled = false };
            for (int i = 0; i < 5; i++)
            {
                _ = buffer.Spawn(new Health(i));
            }

            buffer.SpawnBatch<Health>(SpawnBatchTests.Healths(3), new Entity[3]);
            int lookups = world.Archetypes.SignatureLookups;

            buffer.Playback();

            Assert.Equal(8, world.Archetypes.SignatureLookups - lookups);
            Assert.Equal(0, buffer.SpawnRun.RunCount);
            Assert.Equal(8, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void NewChunkFails_PlacedRowsKeepTheirValues_RestReleased(bool batching, bool asBatch)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = EntityTestSupport.NewWorld(failing))
        {
            // Fill the archetype's first chunk but for three rows, so the fourth row the buffer places needs a new chunk.
            Entity probe = world.Spawn(new Payload(-1), new Health(-1));
            int capacity = ArchetypeOf(world, probe).Layout.Capacity;
            for (int i = 1; i < capacity - 3; i++)
            {
                _ = world.Spawn(new Payload(-1), new Health(-1));
            }

            using CommandBuffer buffer = new(world) { BatchingEnabled = batching };
            var entities = new Entity[6];
            if (asBatch)
            {
                buffer.SpawnBatch<Payload, Health>(SpawnBatchTests.Payloads(6), SpawnBatchTests.Healths(6), entities);
            }
            else
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    entities[i] = buffer.Spawn(new Payload(i), new Health(1000 + i));
                }
            }

            failing.FailNext = true;
            _ = Assert.Throws<InsufficientMemoryException>(buffer.Playback);

            for (int i = 0; i < 3; i++)
            {
                AssertPayloadHealth(world, entities[i], i);
            }

            for (int i = 3; i < 6; i++)
            {
                Assert.False(world.IsAlive(entities[i]));
                Assert.False(world.IsPending(entities[i]));
                Assert.Equal(entities[i].Generation + 1, CommandTestSupport.SlotGeneration(world, entities[i]));
            }

            Assert.Equal(capacity, world.EntityCount);
            Assert.Equal(1, world.ChunkCount);
            Assert.Equal(0, buffer.CommandCount);
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RowTooWide_LeavesTheRunUnapplied(bool batching)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world) { BatchingEnabled = batching };
            Entity before = buffer.Spawn(new Health(1));
            Entity huge = buffer.Spawn(new Huge(2));
            Entity after = buffer.Spawn(new Huge(3));

            _ = Assert.Throws<InvalidOperationException>(buffer.Playback);

            Assert.Equal(1, world.Get<Health>(before).Value);
            Assert.False(world.IsAlive(huge) || world.IsPending(huge));
            Assert.False(world.IsAlive(after) || world.IsPending(after));
            Assert.Equal(1, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_RestampsThePreExistingChunk_AndCountsEveryChunk()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            // An old row in chunk 0 at tick 1; the run fills the rest of chunk 0 and two new chunks at a later tick. Only
            // the last chunk can have room, so chunk 0 is the only pre-existing chunk a run can reach; the new chunks get
            // the tick from the chunk table, so the count of chunks the run stamped pins that each one was reached.
            Entity old = world.Spawn(new Payload(-1), new Health(-1));
            Archetype archetype = ArchetypeOf(world, old);
            int capacity = archetype.Layout.Capacity;
            world.AdvanceChangeTick();
            world.AdvanceChangeTick();
            using CommandBuffer buffer = new(world);
            int count = (2 * capacity) + 1;
            buffer.SpawnBatch<Payload, Health>(SpawnBatchTests.Payloads(count), SpawnBatchTests.Healths(count), new Entity[count]);

            buffer.Playback();

            uint tick = world.ChangeTick;
            Assert.Equal(3, archetype.Chunks.ChunkCount);
            Assert.Equal(3, buffer.SpawnRun.ChunkCount);
            for (int chunk = 0; chunk < 3; chunk++)
            {
                Assert.All(archetype.Chunks.GetChanged(chunk).ToArray(), t => Assert.Equal(tick, t));
                Assert.All(archetype.Chunks.GetAdded(chunk).ToArray(), t => Assert.Equal(tick, t));
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SecondPlayback_IntoTheSameChunk_StampsItAgain()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);
            Entity first = buffer.Spawn(new Health(1));
            buffer.Playback();
            world.AdvanceChangeTick();
            Entity second = buffer.Spawn(new Health(2));

            // The second run starts in chunk 0, the chunk the previous playback's run ended in.
            buffer.Playback();

            Archetype archetype = ArchetypeOf(world, second);
            Assert.Same(archetype, ArchetypeOf(world, first));
            Assert.Equal(1, archetype.Chunks.ChunkCount);
            AssertStamped(archetype, 0, world.ChangeTick);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void RunInAnotherArchetype_EndingAtTheSameChunkIndex_StampsItsOwnChunk()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity old = world.Spawn(new Position(0, 0));
            world.AdvanceChangeTick();
            world.AdvanceChangeTick();
            using CommandBuffer buffer = new(world);

            // Two runs in one playback, each in chunk 0 of its own archetype; the second chunk existed before.
            _ = buffer.Spawn(new Health(1));
            Entity position = buffer.Spawn(new Position(1, 1));
            buffer.Playback();

            Archetype archetype = ArchetypeOf(world, position);
            Assert.Same(archetype, ArchetypeOf(world, old));
            Assert.Equal(2, buffer.SpawnRun.RunCount);
            AssertStamped(archetype, 0, world.ChangeTick);
        }

        tracking.ThrowIfLeaks();
    }

    private static void AssertStamped(Archetype archetype, int chunk, uint tick)
    {
        Assert.All(archetype.Chunks.GetChanged(chunk).ToArray(), t => Assert.Equal(tick, t));
        Assert.All(archetype.Chunks.GetAdded(chunk).ToArray(), t => Assert.Equal(tick, t));
    }

    /// <summary>The number of chunks rows <paramref name="start"/> to <paramref name="start"/> + <paramref name="rows"/> - 1 span.</summary>
    private static int ChunksSpanned(int start, int rows, int capacity) => ((start + rows - 1) / capacity) - (start / capacity) + 1;

    private static Archetype ArchetypeOf(EcsWorld world, Entity entity)
    {
        Assert.True(world.Entities.TryGetLocation(entity, out EntityRecord record));
        return world.Archetypes[record.Archetype];
    }

    private static void AssertPayloadHealth(EcsWorld world, Entity entity, int i)
    {
        Assert.True(world.IsAlive(entity));
        Assert.True(EntityComponents.Same(new Payload(i), world.Get<Payload>(entity)));
        Assert.Equal(1000 + i, world.Get<Health>(entity).Value);
    }

    private static void AssertOnly(EcsWorld world, Entity entity, bool hasPosition, bool hasHealth, bool hasMarker)
    {
        Assert.True(world.IsAlive(entity));
        Assert.Equal(hasPosition, world.Has<Position>(entity));
        Assert.Equal(hasHealth, world.Has<Health>(entity));
        Assert.Equal(hasMarker, world.Has<Marker>(entity));
    }
}
