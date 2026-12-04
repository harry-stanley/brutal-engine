using System;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Structural;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// <see cref="CommandBuffer.SpawnBatch{T1}"/> and its overloads: values, reservations, the record, the argument checks
/// and their order, and releasing a batch that is never played back (docs/design/world.md, section 6).
/// </summary>
public sealed class SpawnBatchTests
{
    // More rows than a Payload chunk of the tests' 16 KiB chunks holds, so a batch crosses a chunk boundary.
    private const int Rows = 70;

    // Three Health values and the padding after them, as a batch record holds them.
    private static readonly int[] _healthColumn = [1000, 1001, 1002, 0];

    [Fact]
    public void Values_AndLengthMismatch_Throws()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            // Rows already in the archetype, so the batch starts part way into a chunk.
            for (int i = 0; i < 5; i++)
            {
                _ = world.Spawn(new Payload(-1), new Health(-1));
            }

            using CommandBuffer buffer = new(world);
            var entities = new Entity[Rows];
            buffer.SpawnBatch<Payload, Health>(Payloads(Rows), Healths(Rows), entities);

            Assert.Equal(Rows, new System.Collections.Generic.HashSet<Entity>(entities).Count);
            Assert.All(entities, e => Assert.True(world.IsPending(e)));
            Health[] tooShort = Healths(Rows - 1);
            ArgumentException error = Assert.Throws<ArgumentException>(() => buffer.SpawnBatch<Payload, Health>(Payloads(Rows), tooShort, new Entity[Rows]));
            Assert.Equal("c2", error.ParamName);
            Assert.Contains("every span must have one value per entity", error.Message, StringComparison.Ordinal);
            Assert.Equal(1, buffer.CommandCount);
            Assert.Equal(Rows, CommandTestSupport.PendingCount(world));

            // The buffer still plays back what it held before the throw.
            buffer.Playback();

            for (int i = 0; i < Rows; i++)
            {
                Assert.True(world.IsAlive(entities[i]));
                Assert.True(EntityComponents.Same(new Payload(i), world.Get<Payload>(entities[i])));
                Assert.Equal(1000 + i, world.Get<Health>(entities[i]).Value);
            }

            Assert.Equal(5 + Rows, world.EntityCount);
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void EveryArity_PlacesEveryValue(int arity, bool batching)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);
            buffer.BatchingEnabled = batching;
            var entities = new Entity[Rows];
            Batch(buffer, arity, Rows, entities);

            buffer.Playback();

            for (int i = 0; i < Rows; i++)
            {
                AssertBatchRow(world, entities[i], arity, i);
            }

            Assert.Equal(Rows, world.EntityCount);
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    [InlineData(3, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 1)]
    [InlineData(4, 2)]
    [InlineData(4, 3)]
    [InlineData(4, 4)]
    public void LengthMismatch_EverySpan_ThrowsAndChangesNothing(int arity, int span)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Unused(1));
            using CommandBuffer buffer = new(world);
            Entity spawned = buffer.Spawn(new Unused(2));
            buffer.Set(target, new Unused(3));
            int bytes = buffer.ByteCount;
            int registered = world.Components.Count;
            var entities = new Entity[3];
            Array.Fill(entities, new Entity(9, 9));

            ArgumentException error = Assert.Throws<ArgumentException>(() => Batch(buffer, arity, 3, entities, mismatchedSpan: span));

            Assert.Equal("c" + span, error.ParamName);
            Assert.Contains("CommandBuffer.SpawnBatch was given 4 values", error.Message, StringComparison.Ordinal);
            Assert.All(entities, e => Assert.Equal(new Entity(9, 9), e));
            Assert.Equal(2, buffer.CommandCount);
            Assert.Equal(bytes, buffer.ByteCount);
            Assert.Equal(1, CommandTestSupport.PendingCount(world));
            Assert.Equal(registered, world.Components.Count);
            Assert.False(world.Components.TryGetId<Position>(out _));

            buffer.Playback();

            Assert.Equal(2, world.Get<Unused>(spawned).Value);
            Assert.Equal(3, world.Get<Unused>(target).Value);
            Assert.Equal(2, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(2, 1, 2)]
    [InlineData(3, 1, 2)]
    [InlineData(3, 1, 3)]
    [InlineData(3, 2, 3)]
    [InlineData(4, 1, 2)]
    [InlineData(4, 1, 3)]
    [InlineData(4, 2, 3)]
    [InlineData(4, 1, 4)]
    [InlineData(4, 2, 4)]
    [InlineData(4, 3, 4)]
    public void SameTypeTwice_EveryPair_ThrowsBeforeLengthCheck(int arity, int first, int second)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);
            var p = new Position[2];
            var h = new Health[2];
            var entities = new Entity[3];

            // Span `first` and `second` are Positions; every span is also the wrong length.
            Action call = (arity, first, second) switch
            {
                (2, _, _) => () => buffer.SpawnBatch<Position, Position>(p, p, entities),
                (3, 1, 2) => () => buffer.SpawnBatch<Position, Position, Health>(p, p, h, entities),
                (3, 1, 3) => () => buffer.SpawnBatch<Position, Health, Position>(p, h, p, entities),
                (3, _, _) => () => buffer.SpawnBatch<Health, Position, Position>(h, p, p, entities),
                (4, 1, 2) => () => buffer.SpawnBatch<Position, Position, Health, Marker>(p, p, h, new Marker[2], entities),
                (4, 1, 3) => () => buffer.SpawnBatch<Position, Health, Position, Marker>(p, h, p, new Marker[2], entities),
                (4, 2, 3) => () => buffer.SpawnBatch<Health, Position, Position, Marker>(h, p, p, new Marker[2], entities),
                (4, 1, 4) => () => buffer.SpawnBatch<Position, Health, Marker, Position>(p, h, new Marker[2], p, entities),
                (4, 2, 4) => () => buffer.SpawnBatch<Health, Position, Marker, Position>(h, p, new Marker[2], p, entities),
                _ => () => buffer.SpawnBatch<Health, Marker, Position, Position>(h, new Marker[2], p, p, entities),
            };

            ArgumentException error = Assert.Throws<ArgumentException>(call);

            Assert.Equal("c" + second, error.ParamName);
            Assert.Contains("more than once", error.Message, StringComparison.Ordinal);
            Assert.Equal(0, buffer.CommandCount);
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Empty_RecordsAndRegistersNothing(int arity)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);

            Batch(buffer, arity, 0, Span<Entity>.Empty);

            Assert.Equal(0, buffer.CommandCount);
            Assert.Equal(0, buffer.ByteCount);
            Assert.Equal(0, world.Components.Count);
            buffer.Playback();
            Assert.Equal(0, world.EntityCount);
            Assert.Equal(1, world.ArchetypeCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public unsafe void Record_HoldsEntitiesThenColumns()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world, 8);

            // Dirty the stream first: a set of a value whose bytes are all ones covers both padding ranges below.
            Payload ones = default;
            for (int i = 0; i < 32; i++)
            {
                ones.Values[i] = -1;
            }

            buffer.Set(world.Spawn(), ones);
            buffer.Clear();
            var entities = new Entity[3];
            buffer.SpawnBatch<Health, Marker>(Healths(3), new Marker[3], entities);

            // 16 fixed, 8 count, 3 x 8 entities, Health's entry and 12 value bytes padded to 16, Marker's entry alone.
            Assert.Equal(16 + 8 + 24 + (8 + 16) + 8, buffer.ByteCount);
            Assert.Equal(1, buffer.CommandCount);
            var record = (CommandRecord*)buffer.Stream.At(0);
            Assert.Equal(CommandOp.SpawnBatch, record->Op);
            Assert.Equal(0, record->Flags);
            Assert.Equal(2, record->ComponentCount);
            Assert.Equal(buffer.ByteCount - 16, record->PayloadBytes);
            Assert.Equal(Entity.Null, record->Target);
            byte* payload = (byte*)(record + 1);
            Assert.Equal(3, *(int*)payload);
            Assert.Equal(0, *(int*)(payload + 4));
            Assert.Equal(entities, new ReadOnlySpan<Entity>(payload + 8, 3).ToArray());
            var health = (CommandComponent*)(payload + 32);
            Assert.True(world.Components.TryGetId<Health>(out ComponentId healthId));
            Assert.Equal(healthId.Index, health->Id);
            Assert.Equal(4, health->ValueBytes);
            Assert.Equal(_healthColumn, new ReadOnlySpan<int>(health + 1, 4).ToArray());
            var marker = (CommandComponent*)(payload + 56);
            Assert.True(world.Components.TryGetId<Marker>(out ComponentId markerId));
            Assert.Equal(markerId.Index, marker->Id);
            Assert.Equal(0, marker->ValueBytes);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void ValueSpanOverlappingEntities_RecordsTheGivenValues(int arity)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);

            // A data span read after the other columns shares its block with the entities: Position (8 bytes, as long as
            // an entity) for arities 1, 2 and 4, Health for arity 3, whose last span is the tag Marker. The entities must
            // be written only after every value span is read.
            const int Count = 4;
            byte[] block = new byte[Count * 8];
            Span<Entity> entities = MemoryMarshal.Cast<byte, Entity>(block.AsSpan());
            Span<Position> positions = MemoryMarshal.Cast<byte, Position>(block.AsSpan());
            Span<Health> healths = MemoryMarshal.Cast<byte, Health>(block.AsSpan())[..Count];
            if (arity == 3)
            {
                Healths(Count).CopyTo(healths);
            }
            else
            {
                Positions(Count).CopyTo(positions);
            }

            switch (arity)
            {
                case 1:
                    buffer.SpawnBatch<Position>(positions, entities);
                    break;
                case 2:
                    buffer.SpawnBatch<Health, Position>(Healths(Count), positions, entities);
                    break;
                case 3:
                    buffer.SpawnBatch<Position, Health, Marker>(Positions(Count), healths, new Marker[Count], entities);
                    break;
                default:
                    buffer.SpawnBatch<Health, Marker, Unused, Position>(Healths(Count), new Marker[Count], new Unused[Count], positions, entities);
                    break;
            }

            buffer.Playback();

            for (int i = 0; i < Count; i++)
            {
                Assert.True(EntityComponents.Same(new Position(i, -i), world.Get<Position>(entities[i])));
                if (arity >= 2)
                {
                    Assert.Equal(1000 + i, world.Get<Health>(entities[i]).Value);
                }
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void PlaybackOutOfMemoryMidBatch_KeepsPlacedRows_ReleasesTheRest()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = EntityTestSupport.NewWorld(failing))
        {
            // The archetype and its first chunk exist, so the batch's first allocation is its second chunk.
            _ = world.Spawn(new Payload(-1));
            using CommandBuffer buffer = new(world);
            var entities = new Entity[Rows];
            buffer.SpawnBatch<Payload>(Payloads(Rows), entities);
            Entity later = buffer.Spawn(new Health(1));

            failing.FailNext = true;
            _ = Assert.Throws<InsufficientMemoryException>(buffer.Playback);

            int placed = world.EntityCount - 1;
            Assert.InRange(placed, 1, Rows - 1);
            for (int i = 0; i < Rows; i++)
            {
                Assert.Equal(i < placed, world.IsAlive(entities[i]));
                Assert.False(world.IsPending(entities[i]));
                if (i < placed)
                {
                    Assert.True(EntityComponents.Same(new Payload(i), world.Get<Payload>(entities[i])));
                }
            }

            Assert.False(world.IsPending(later));
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
            Assert.Equal(0, buffer.CommandCount);
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OutOfSlots_ReleasesTheBatchsReservations()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld(maxEntities: 8);
        using (world)
        {
            _ = world.Spawn(new Health(1));
            _ = world.Spawn(new Health(2));
            using CommandBuffer buffer = new(world);
            Entity earlier = buffer.Spawn(new Health(3));
            var entities = new Entity[6];

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => buffer.SpawnBatch<Health>(Healths(6), entities));

            Assert.Contains("MaxEntities", error.Message, StringComparison.Ordinal);
            Assert.All(entities, e => Assert.Equal(Entity.Null, e));
            Assert.Equal(1, buffer.CommandCount);
            Assert.Equal(1, CommandTestSupport.PendingCount(world));
            Assert.Equal(3, world.Entities.PlacedCount + CommandTestSupport.PendingCount(world));

            // The released slots are free again: a batch that fits now succeeds, and the earlier spawn plays back.
            var fits = new Entity[5];
            buffer.SpawnBatch<Health>(Healths(5), fits);
            buffer.Playback();
            Assert.Equal(3, world.Get<Health>(earlier).Value);
            Assert.Equal(1004, world.Get<Health>(fits[4]).Value);
            Assert.Equal(8, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void EntityTableGrowthFails_ReleasesTheBatchsReservations()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = EntityTestSupport.NewWorld(failing, initialEntityCapacity: 4))
        {
            using CommandBuffer buffer = new(world, 4096);
            Entity earlier = buffer.Spawn(new Health(3));
            var entities = new Entity[10];

            // The stream has room, so the first allocation is the entity table's growth, part way through the batch.
            failing.FailNext = true;
            _ = Assert.Throws<InsufficientMemoryException>(() => buffer.SpawnBatch<Health>(Healths(10), entities));

            Assert.All(entities, e => Assert.Equal(Entity.Null, e));
            Assert.Equal(1, buffer.CommandCount);
            Assert.Equal(1, CommandTestSupport.PendingCount(world));
            buffer.Playback();
            Assert.Equal(3, world.Get<Health>(earlier).Value);
            Assert.Equal(1, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public unsafe void Oversized_ThrowsFullBeforeTouchingTheSpans()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);
            Entity earlier = buffer.Spawn(new Health(3));

            // 2,100,000 Huge values are about 2.15 GB, more than a stream holds. The spans claim that length over a
            // one-element block: the size check runs before either span is read or written.
            const int Count = 2_100_000;
            byte* block = (byte*)NativeMemory.AllocZeroed(2048);
            try
            {
                var one = (Huge*)block;
                var slot = (Entity*)(block + 1024);
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
                    buffer.SpawnBatch<Huge>(new ReadOnlySpan<Huge>(one, Count), new Span<Entity>(slot, Count)));

                Assert.Contains("The command buffer is full", error.Message, StringComparison.Ordinal);
                Assert.Equal(Entity.Null, *slot);
            }
            finally
            {
                NativeMemory.Free(block);
            }

            Assert.Equal(1, buffer.CommandCount);
            Assert.Equal(1, CommandTestSupport.PendingCount(world));
            buffer.Playback();
            Assert.Equal(3, world.Get<Health>(earlier).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearOrDispose_ReleasesEveryReservation(bool dispose)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            CommandBuffer buffer = new(world);
            var entities = new Entity[4];
            buffer.SpawnBatch<Health>(Healths(4), entities);
            Entity single = buffer.Spawn();

            if (dispose)
            {
                buffer.Dispose();
            }
            else
            {
                buffer.Clear();
                buffer.Dispose();
            }

            Assert.Equal(0, CommandTestSupport.PendingCount(world));
            foreach (Entity entity in entities)
            {
                Assert.False(world.IsPending(entity));
                Assert.Equal(entity.Generation + 1, CommandTestSupport.SlotGeneration(world, entity));
            }

            Assert.False(world.IsPending(single));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void PlaybackFailure_ReleasesALaterBatch()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer other = new(world);
            Entity pending = other.Spawn();
            using CommandBuffer buffer = new(world);
            var before = new Entity[2];
            var after = new Entity[3];
            buffer.SpawnBatch<Health>(Healths(2), before);
            buffer.Set(pending, new Health(5));
            buffer.SpawnBatch<Health>(Healths(3), after);

            _ = Assert.Throws<InvalidOperationException>(buffer.Playback);

            Assert.All(before, e => Assert.True(world.IsAlive(e)));
            Assert.All(after, e => Assert.False(world.IsPending(e) || world.IsAlive(e)));
            Assert.Equal(1, CommandTestSupport.PendingCount(world));
            Assert.Equal(0, buffer.CommandCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void DisposedBuffer_LengthMismatch_ThrowsDisposedFirst(int arity)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            CommandBuffer buffer = new(world);
            buffer.Dispose();

            _ = Assert.Throws<ObjectDisposedException>(() => Batch(buffer, arity, 2, new Entity[2], mismatchedSpan: 1));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void OtherThread_LengthMismatch_ThrowsWrongThreadFirst(int arity)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);

            Exception? failure = EntityTestSupport.RunOnOtherThread(() => Batch(buffer, arity, 2, new Entity[2], mismatchedSpan: arity));

            Assert.Equal("CommandBuffer.SpawnBatch", Assert.IsType<WrongThreadException>(failure).ApiName);
            Assert.Equal(0, buffer.CommandCount);
        }

        tracking.ThrowIfLeaks();
    }

    /// <summary>Health values 1000, 1001, ...: one per entity.</summary>
    internal static Health[] Healths(int count)
    {
        var values = new Health[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = new Health(1000 + i);
        }

        return values;
    }

    /// <summary>Payload values seeded 0, 1, ...: one per entity.</summary>
    internal static Payload[] Payloads(int count)
    {
        var values = new Payload[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = new Payload(i);
        }

        return values;
    }

    /// <summary>Position values (i, -i): one per entity.</summary>
    internal static Position[] Positions(int count)
    {
        var values = new Position[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = new Position(i, -i);
        }

        return values;
    }

    /// <summary>
    /// Records a batch of <paramref name="count"/> entities with the first <paramref name="arity"/> of Payload, Health,
    /// Marker and Position. Span <paramref name="mismatchedSpan"/> (1-based; 0 for none) gets one value too many.
    /// </summary>
    internal static void Batch(CommandBuffer buffer, int arity, int count, Span<Entity> entities, int mismatchedSpan = 0)
    {
        Payload[] payloads = Payloads(count + (mismatchedSpan == 1 ? 1 : 0));
        Health[] healths = Healths(count + (mismatchedSpan == 2 ? 1 : 0));
        var markers = new Marker[count + (mismatchedSpan == 3 ? 1 : 0)];
        Position[] positions = Positions(count + (mismatchedSpan == 4 ? 1 : 0));
        switch (arity)
        {
            case 1:
                buffer.SpawnBatch<Payload>(payloads, entities);
                break;
            case 2:
                buffer.SpawnBatch<Payload, Health>(payloads, healths, entities);
                break;
            case 3:
                buffer.SpawnBatch<Payload, Health, Marker>(payloads, healths, markers, entities);
                break;
            default:
                buffer.SpawnBatch<Payload, Health, Marker, Position>(payloads, healths, markers, positions, entities);
                break;
        }
    }

    /// <summary>Asserts the components <see cref="Batch"/> gave row <paramref name="i"/>, and only those.</summary>
    internal static void AssertBatchRow(EcsWorld world, Entity entity, int arity, int i)
    {
        Assert.True(world.IsAlive(entity));
        Assert.True(EntityComponents.Same(new Payload(i), world.Get<Payload>(entity)));
        Assert.Equal(arity >= 2, world.Has<Health>(entity));
        Assert.Equal(arity >= 3, world.Has<Marker>(entity));
        Assert.Equal(arity >= 4, world.Has<Position>(entity));
        if (arity >= 2)
        {
            Assert.Equal(1000 + i, world.Get<Health>(entity).Value);
        }

        if (arity >= 4)
        {
            Assert.True(EntityComponents.Same(new Position(i, -i), world.Get<Position>(entity)));
        }
    }
}
