using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// Recording into a command buffer: reservation at record time, the record format, misuse, clearing and disposal
/// (docs/design/world.md, section 6).
/// </summary>
public sealed partial class CommandBufferTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(CommandStream.MaxBytes + 1)]
    public void Constructor_CapacityOutOfRange_Throws(int capacity)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            int live = tracking.LiveAllocationCount;

            ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new CommandBuffer(world, capacity));

            Assert.Equal("initialCapacityBytes", error.ParamName);
            Assert.Equal(live, tracking.LiveAllocationCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Constructor_CapacityAtTheMaximum_PassesValidation()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = EntityTestSupport.NewWorld(failing))
        {
            int live = tracking.LiveAllocationCount;
            failing.FailNext = true;

            // The largest documented capacity is accepted: the stream's allocation is what fails, not validation.
            _ = Assert.ThrowsAny<OutOfMemoryException>(() => new CommandBuffer(world, CommandStream.MaxBytes));

            Assert.False(failing.FailNext);
            Assert.Equal(live, tracking.LiveAllocationCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(4096, 4096)]
    public void Constructor_CapacityInRange_SizesTheStream(int capacity, int expected)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world, capacity);

            Assert.Equal(expected, buffer.Stream.Capacity);
            Assert.Same(world, buffer.World);
            Assert.Equal(0, buffer.CommandCount);
            Assert.Equal(0, buffer.ByteCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Constructor_Default_HoldsFourKilobytes()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);

            Assert.Equal(4096, buffer.Stream.Capacity);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Constructor_NullWorld_Throws()
    {
        ArgumentNullException error = Assert.Throws<ArgumentNullException>(() => new CommandBuffer(null!));

        Assert.Equal("world", error.ParamName);
    }

    [Fact]
    public void Constructor_DisposedWorld_Throws()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        world.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(() => new CommandBuffer(world));

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Spawn0)]
    [InlineData(CommandMember.Spawn1)]
    [InlineData(CommandMember.Spawn2)]
    [InlineData(CommandMember.Spawn3)]
    [InlineData(CommandMember.Spawn4)]
    public void Spawn_ReservesAtRecordTime(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            // A despawned slot first in the reuse queue: the reservation takes it, with the next generation.
            Entity freed = world.Spawn();
            Entity kept = world.Spawn(new Health(1));
            world.Despawn(freed);
            int archetypes = world.ArchetypeCount;
            using CommandBuffer buffer = new(world);

            Entity returned = CommandTestSupport.Invoke(buffer, world, member, Entity.Null);
            Entity reserved = Assert.Single(CommandTestSupport.ReadRecords(buffer)).Target;

            Assert.Equal(reserved, returned);
            Assert.Equal(new Entity(freed.Index, freed.Generation + 1), reserved);
            Assert.True(world.IsPending(reserved));
            Assert.False(world.IsAlive(reserved));
            Assert.Equal(1, world.EntityCount);
            Assert.Equal(1, CommandTestSupport.PendingCount(world));
            Assert.Equal(archetypes, world.ArchetypeCount);
            _ = Assert.Throws<InvalidOperationException>(() => world.Has<Health>(reserved));
            Assert.True(world.IsAlive(kept));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Spawn_ReservesFreshSlotsInIndexOrder()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);

            Entity[] reserved = [buffer.Spawn(), buffer.Spawn(), buffer.Spawn()];

            Assert.Equal<Entity>([new Entity(0, 1), new Entity(1, 1), new Entity(2, 1)], reserved);
            Assert.Equal(3, CommandTestSupport.PendingCount(world));
            Assert.Equal(0, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Spawn_RegistersTypesButCreatesNoArchetype()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);

            _ = buffer.Spawn(new Position(1, 2), new Health(3), default(Marker), new Payload(4));
            buffer.Set(buffer.Spawn(), new Unused(5));
            buffer.Remove<UnusedTag>(buffer.Spawn());

            Assert.Equal(6, world.Components.Count);
            Assert.Equal(1, world.ArchetypeCount);
            Assert.Equal(0, world.ChunkCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Spawn0, 16)]
    [InlineData(CommandMember.Spawn1, 16 + 8 + 8)]
    [InlineData(CommandMember.Spawn2, 16 + 8 + 8 + 8 + 8)]
    [InlineData(CommandMember.Spawn3, 16 + 8 + 8 + 8 + 8 + 8)]
    [InlineData(CommandMember.Spawn4, 16 + 8 + 8 + 8 + 8 + 8 + 8 + 256)]
    [InlineData(CommandMember.Despawn, 16)]
    [InlineData(CommandMember.Set, 16 + 8 + 8)]
    [InlineData(CommandMember.Remove, 16 + 8)]
    public void Record_CountsCommandsAndBytes(CommandMember member, int bytes)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world);

            CommandTestSupport.Invoke(buffer, world, member, target);
            CommandTestSupport.Invoke(buffer, world, member, target);

            Assert.Equal(2, buffer.CommandCount);
            Assert.Equal(2 * bytes, buffer.ByteCount);
            Assert.Equal(2, CommandTestSupport.ReadRecords(buffer).Count);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Record_WritesTheFixedPart()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn();
            using CommandBuffer buffer = new(world, 8);

            Entity spawned = buffer.Spawn();
            buffer.Despawn(target);
            buffer.Despawn(spawned);
            List<ReadRecord> records = CommandTestSupport.ReadRecords(buffer);

            Assert.Equal(3, records.Count);
            AssertRecord(records[0], CommandOp.Spawn, spawned, 0, 0);
            AssertRecord(records[1], CommandOp.Despawn, target, 0, 0);
            AssertRecord(records[2], CommandOp.Despawn, spawned, 0, 0);
            Assert.All(records, r => Assert.Empty(r.Entries));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Record_WritesTheDocumentedFormat()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            StructuralRegister(world);
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world, 64);

            // Leave non-zero bytes where the padding will go, so zeroed padding is the recorder's doing.
            Payload dirty = new(-1);
            buffer.Set(target, dirty);
            buffer.Set(target, dirty);
            buffer.Clear();

            Position position = new(1.5f, -2f);
            Health health = new(7);
            Entity spawned = buffer.Spawn(health, default(Marker), position);
            buffer.Set(target, new Health(9));
            buffer.Remove<Position>(target);
            buffer.Despawn(spawned);
            buffer.Set(target, default(Marker));
            List<ReadRecord> records = CommandTestSupport.ReadRecords(buffer);

            Assert.Equal(5, records.Count);
            byte[] fourZeros = [0, 0, 0, 0];
            AssertRecord(records[0], CommandOp.Spawn, spawned, 3, 8 + 8 + 8 + 8 + 8);
            AssertEntry(records[0].Entries[0], 1, CommandTestSupport.BytesOf(health), fourZeros);
            AssertEntry(records[0].Entries[1], 3, [], []);
            AssertEntry(records[0].Entries[2], 0, CommandTestSupport.BytesOf(position), []);
            AssertRecord(records[1], CommandOp.Set, target, 1, 8 + 8);
            AssertEntry(records[1].Entries[0], 1, CommandTestSupport.BytesOf(new Health(9)), fourZeros);
            AssertRecord(records[2], CommandOp.Remove, target, 1, 8);
            AssertEntry(records[2].Entries[0], 0, [], []);
            AssertRecord(records[3], CommandOp.Despawn, spawned, 0, 0);
            AssertRecord(records[4], CommandOp.Set, target, 1, 8);
            AssertEntry(records[4].Entries[0], 3, [], []);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Spawn1)]
    [InlineData(CommandMember.Spawn2)]
    [InlineData(CommandMember.Spawn3)]
    [InlineData(CommandMember.Spawn4)]
    public unsafe void Spawn_WritesEveryEntryInArgumentOrder(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            StructuralRegister(world);
            using CommandBuffer buffer = new(world);

            Entity reserved = CommandTestSupport.Invoke(buffer, world, member, Entity.Null);

            // The expected record, built field by field in a zeroed buffer: the values Invoke passes, with their ids.
            int arity = member - CommandMember.Spawn0;
            (int Id, byte[] Value)[] entries =
                [(0, CommandTestSupport.BytesOf(new Position(1, 2))), (1, CommandTestSupport.BytesOf(new Health(3))), (3, []), (2, CommandTestSupport.BytesOf(new Payload(4)))];
            int payload = 0;
            for (int i = 0; i < arity; i++)
            {
                payload += CommandComponent.Size + CommandRecord.Align(entries[i].Value.Length);
            }

            byte[] expected = new byte[CommandRecord.Size + payload];
            expected[0] = (byte)CommandOp.Spawn;
            MemoryMarshal.Write(expected.AsSpan(2), (ushort)arity);
            MemoryMarshal.Write(expected.AsSpan(4), payload);
            MemoryMarshal.Write(expected.AsSpan(8), reserved);
            int at = CommandRecord.Size;
            for (int i = 0; i < arity; i++)
            {
                MemoryMarshal.Write(expected.AsSpan(at), entries[i].Id);
                MemoryMarshal.Write(expected.AsSpan(at + 4), entries[i].Value.Length);
                entries[i].Value.CopyTo(expected.AsSpan(at + CommandComponent.Size));
                at += CommandComponent.Size + CommandRecord.Align(entries[i].Value.Length);
            }

            Assert.Equal(expected, new ReadOnlySpan<byte>(buffer.Stream.At(0), buffer.ByteCount).ToArray());
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Record_CopiesValuesAtRecordTime()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world);
            Health value = new(10);
            buffer.Set(target, value);
            value.Value = 20;
            buffer.Set(target, value);
            value.Value = 30;

            List<ReadRecord> records = CommandTestSupport.ReadRecords(buffer);

            Assert.Equal(CommandTestSupport.BytesOf(new Health(10)), records[0].Entries[0].Value);
            Assert.Equal(CommandTestSupport.BytesOf(new Health(20)), records[1].Entries[0].Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Record_PastTheStreamCapacity_KeepsEveryRecord()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world, 8);
            for (uint i = 0; i < 100; i++)
            {
                buffer.Despawn(new Entity(i, i + 1));
            }

            List<ReadRecord> records = CommandTestSupport.ReadRecords(buffer);

            Assert.Equal(100, buffer.CommandCount);
            Assert.Equal(100 * 16, buffer.ByteCount);
            for (uint i = 0; i < 100; i++)
            {
                Assert.Equal(new Entity(i, i + 1), records[(int)i].Target);
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Record_ValuesPastTheStreamCapacity_KeepEveryValue()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world, 8);
            for (int i = 0; i < 100; i++)
            {
                buffer.Set(target, new Payload(i));
            }

            List<ReadRecord> records = CommandTestSupport.ReadRecords(buffer);

            Assert.Equal(100, buffer.CommandCount);
            Assert.Equal(100 * (16 + 8 + 256), buffer.ByteCount);
            for (int i = 0; i < 100; i++)
            {
                Assert.Equal(CommandTestSupport.BytesOf(new Payload(i)), records[i].Entries[0].Value);
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(2, "c2")]
    [InlineData(30, "c2")]
    [InlineData(31, "c3")]
    [InlineData(32, "c3")]
    [InlineData(40, "c2")]
    [InlineData(44, "c3")]
    [InlineData(45, "c3")]
    [InlineData(41, "c4")]
    [InlineData(42, "c4")]
    [InlineData(43, "c4")]
    public void Spawn_SameTypeTwice_ThrowsBeforeAnyEffect(int row, string paramName)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);
            Position p = new(1, 2);
            Health h = new(3);
            Marker m = default;
            // Row tens: the arity; units: which pair repeats (Spawn3 30 (1,2), 31 (1,3), 32 (2,3); Spawn4 40 (1,2),
            // 44 (1,3), 45 (2,3), 41 (1,4), 42 (2,4), 43 (3,4)).
            Action spawn = row switch
            {
                2 => () => buffer.Spawn(p, p),
                30 => () => buffer.Spawn(p, p, h),
                31 => () => buffer.Spawn(p, h, p),
                32 => () => buffer.Spawn(p, h, h),
                40 => () => buffer.Spawn(p, p, h, m),
                44 => () => buffer.Spawn(p, h, p, m),
                45 => () => buffer.Spawn(p, h, h, m),
                41 => () => buffer.Spawn(p, h, m, p),
                42 => () => buffer.Spawn(p, h, m, h),
                43 => () => buffer.Spawn(p, h, m, m),
                _ => throw new ArgumentOutOfRangeException(nameof(row), row, null),
            };

            ArgumentException error = Assert.Throws<ArgumentException>(spawn);

            Assert.Equal(paramName, error.ParamName);
            Assert.Contains("CommandBuffer.Spawn was given component", error.Message, StringComparison.Ordinal);
            AssertNothingRecorded(world, buffer, registered: 0);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    public void NullTarget_ThrowsBeforeAnyEffect(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer buffer = new(world);

            ArgumentException error = Assert.Throws<ArgumentException>(() => CommandTestSupport.Invoke(buffer, world, member, Entity.Null));

            Assert.Equal("entity", error.ParamName);
            AssertNothingRecorded(world, buffer, registered: 0);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    public void StaleOrPendingTarget_IsRecorded(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity stale = world.Spawn();
            world.Despawn(stale);
            using CommandBuffer other = new(world);
            Entity pending = other.Spawn();
            using CommandBuffer buffer = new(world);

            CommandTestSupport.Invoke(buffer, world, member, stale);
            CommandTestSupport.Invoke(buffer, world, member, pending);

            Assert.Equal<Entity>([stale, pending], CommandTestSupport.ReadRecords(buffer).ConvertAll(r => r.Target));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Spawn0)]
    [InlineData(CommandMember.Spawn1)]
    [InlineData(CommandMember.Spawn4)]
    public void Spawn_NoEntitySlotLeft_RecordsNothing(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld(maxEntities: 2);
        using (world)
        {
            _ = world.Spawn();
            using CommandBuffer buffer = new(world);
            Entity first = buffer.Spawn();

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => CommandTestSupport.Invoke(buffer, world, member, Entity.Null));

            Assert.Contains("WorldOptions.MaxEntities", error.Message, StringComparison.Ordinal);
            Assert.Equal(1, buffer.CommandCount);
            Assert.Equal(16, buffer.ByteCount);
            Assert.Equal(first, Assert.Single(CommandTestSupport.ReadRecords(buffer)).Target);
            Assert.Equal(1, CommandTestSupport.PendingCount(world));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Spawn0)]
    [InlineData(CommandMember.Spawn2)]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    public void Record_StreamGrowthFails_RecordsAndReservesNothing(CommandMember member)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = EntityTestSupport.NewWorld(failing))
        {
            Entity target = world.Spawn(new Health(1));

            // Registered up front, so the rows that record components register nothing and the count stays 2.
            world.Components.Register<Position>();
            using CommandBuffer buffer = new(world, 8);
            failing.FailNext = true;

            _ = Assert.ThrowsAny<OutOfMemoryException>(() => CommandTestSupport.Invoke(buffer, world, member, target));

            AssertNothingRecorded(world, buffer, registered: 2);
            CommandTestSupport.Invoke(buffer, world, member, target);
            Assert.Equal(1, buffer.CommandCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Spawn0, CommandMember.Despawn)]
    [InlineData(CommandMember.Spawn1, CommandMember.Set)]
    [InlineData(CommandMember.Spawn2, CommandMember.Remove)]
    [InlineData(CommandMember.Spawn3, CommandMember.Set)]
    [InlineData(CommandMember.Spawn4, CommandMember.Despawn)]
    public void Clear_ReleasesReservations(CommandMember spawn, CommandMember between)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world);

            // Other records between the spawns, so releasing has to step over their payloads.
            var reserved = new Entity[3];
            for (int i = 0; i < reserved.Length; i++)
            {
                _ = CommandTestSupport.Invoke(buffer, world, between, target);
                reserved[i] = CommandTestSupport.Invoke(buffer, world, spawn, Entity.Null);
            }

            buffer.Clear();

            Assert.Equal(0, buffer.CommandCount);
            Assert.Equal(0, buffer.ByteCount);
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
            foreach (Entity entity in reserved)
            {
                Assert.False(world.IsPending(entity));
                Assert.False(world.IsAlive(entity));
                Assert.Equal(entity.Generation + 1, CommandTestSupport.SlotGeneration(world, entity));
                _ = Assert.Throws<StaleHandleException>(() => world.Has<Health>(entity));
            }

            // The other commands were discarded: the target is untouched.
            Assert.True(world.IsAlive(target));
            Assert.Equal(1, world.Get<Health>(target).Value);

            // The released slots are reused first in, first out, in the order the buffer reserved them.
            Assert.Equal(new Entity(reserved[0].Index, 2), world.Spawn());

            // A second clear has nothing left to release.
            buffer.Clear();
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Clear_RetiresAReservationAtTheLastGeneration()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            world.Despawn(world.Spawn());
            world.Entities.SetGenerationForTesting(0, uint.MaxValue);
            using CommandBuffer buffer = new(world);
            Entity reserved = buffer.Spawn();
            Assert.Equal(new Entity(0, uint.MaxValue), reserved);

            buffer.Clear();

            Assert.Equal(1, world.Entities.RetiredCount);
            Assert.False(world.IsPending(reserved));
            Assert.Equal(1u, world.Spawn().Index);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("Clear")]
    [InlineData("Playback")]
    public void Capacity_Kept(string emptiedBy)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world, 16);
            RecordRound(buffer, target);
            int capacity = buffer.Stream.Capacity;
            Assert.True(capacity > 16, "The round didn't grow the stream.");

            Empty(buffer, emptiedBy);
            long allocations = tracking.TotalAllocationCount;
            RecordRound(buffer, target);

            Assert.Equal(capacity, buffer.Stream.Capacity);
            Assert.Equal(allocations, tracking.TotalAllocationCount);
            Empty(buffer, emptiedBy);
            Assert.Equal(capacity, buffer.Stream.Capacity);
            Assert.Equal(0, buffer.ByteCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_FreesStream(bool worldFirst)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        Entity target = world.Spawn(new Health(1));
        CommandBuffer buffer = new(world, 8);
        Entity reserved = buffer.Spawn();
        buffer.Despawn(target);
        if (worldFirst)
        {
            world.Dispose();
            buffer.Dispose();
        }
        else
        {
            int live = tracking.LiveAllocationCount;
            buffer.Dispose();

            Assert.Equal(live - 1, tracking.LiveAllocationCount);
            Assert.False(world.IsPending(reserved));
            Assert.Equal(reserved.Generation + 1, CommandTestSupport.SlotGeneration(world, reserved));
            Assert.Equal(1, world.Get<Health>(target).Value);
            world.Dispose();
        }

        buffer.Dispose();
        tracking.ThrowIfLeaks();
    }

    private static void AssertNothingRecorded(EcsWorld world, CommandBuffer buffer, int registered)
    {
        Assert.Equal(0, buffer.CommandCount);
        Assert.Equal(0, buffer.ByteCount);
        Assert.Equal(0, CommandTestSupport.PendingCount(world));
        Assert.Equal(registered, world.Components.Count);
    }

    private static void AssertRecord(ReadRecord record, CommandOp op, Entity target, int components, int payloadBytes)
    {
        Assert.Equal(op, record.Op);
        Assert.Equal(0, record.Flags);
        Assert.Equal(target, record.Target);
        Assert.Equal(components, record.ComponentCount);
        Assert.Equal(payloadBytes, record.PayloadBytes);
    }

    private static void AssertEntry(ReadEntry entry, int id, byte[] value, byte[] padding)
    {
        Assert.Equal(id, entry.Id);
        Assert.Equal(value.Length, entry.ValueBytes);
        Assert.Equal(value, entry.Value);
        Assert.Equal(padding, entry.Padding);
    }

    // Position 0, Health 1, Payload 2, Marker 3 (a tag).
    private static void StructuralRegister(EcsWorld world) => Structural.StructuralSupport.RegisterInOrder(world);

    /// <summary>One of every record kind, enough to grow a small stream.</summary>
    private static void RecordRound(CommandBuffer buffer, Entity target)
    {
        _ = buffer.Spawn();
        _ = buffer.Spawn(new Position(1, 2), new Payload(3));
        buffer.Set(target, new Payload(4));
        buffer.Remove<Payload>(target);
        buffer.Despawn(target);
    }

    private static void Empty(CommandBuffer buffer, string emptiedBy)
    {
        if (emptiedBy == "Playback")
        {
            buffer.Playback();
        }
        else
        {
            buffer.Clear();
        }
    }
}
