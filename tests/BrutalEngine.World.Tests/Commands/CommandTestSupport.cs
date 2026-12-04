using System;
using System.Collections.Generic;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>A record read back from a command stream: its fixed part and its component entries.</summary>
internal sealed record ReadRecord(CommandOp Op, byte Flags, int ComponentCount, int PayloadBytes, Entity Target, IReadOnlyList<ReadEntry> Entries);

/// <summary>A component entry read back from a record: the id, the value byte count, the value bytes and the padding.</summary>
internal sealed record ReadEntry(int Id, int ValueBytes, byte[] Value, byte[] Padding);

/// <summary>Shared helpers for the command buffer tests: worlds, record reads and the members the misuse rows call.</summary>
internal static class CommandTestSupport
{
    /// <summary>The member name a misuse exception names for <paramref name="member"/>.</summary>
    public static string ApiName(CommandMember member) => member switch
    {
        CommandMember.Constructor => "CommandBuffer.CommandBuffer",
        CommandMember.Spawn0 or CommandMember.Spawn1 or CommandMember.Spawn2 or CommandMember.Spawn3 or CommandMember.Spawn4 => "CommandBuffer.Spawn",
        CommandMember.SpawnBatch1 or CommandMember.SpawnBatch2 or CommandMember.SpawnBatch3 or CommandMember.SpawnBatch4 => "CommandBuffer.SpawnBatch",
        _ => "CommandBuffer." + member,
    };

    /// <summary>
    /// Calls <paramref name="member"/> on <paramref name="buffer"/>, targeting <paramref name="target"/> where it takes an
    /// entity. Returns the entity a spawn returned, otherwise <see cref="Entity.Null"/>.
    /// </summary>
    public static Entity Invoke(CommandBuffer buffer, EcsWorld world, CommandMember member, Entity target)
    {
        switch (member)
        {
            case CommandMember.Constructor:
                using (new CommandBuffer(world))
                {
                }

                break;
            case CommandMember.World:
                _ = buffer.World;
                break;
            case CommandMember.CommandCount:
                _ = buffer.CommandCount;
                break;
            case CommandMember.ByteCount:
                _ = buffer.ByteCount;
                break;
            case CommandMember.Spawn0:
                return buffer.Spawn();
            case CommandMember.Spawn1:
                return buffer.Spawn(new Position(1, 2));
            case CommandMember.Spawn2:
                return buffer.Spawn(new Position(1, 2), new Health(3));
            case CommandMember.Spawn3:
                return buffer.Spawn(new Position(1, 2), new Health(3), default(Marker));
            case CommandMember.Spawn4:
                return buffer.Spawn(new Position(1, 2), new Health(3), default(Marker), new Payload(4));
            case CommandMember.SpawnBatch1:
            case CommandMember.SpawnBatch2:
            case CommandMember.SpawnBatch3:
            case CommandMember.SpawnBatch4:
                var batch = new Entity[1];
                SpawnBatchTests.Batch(buffer, member - CommandMember.SpawnBatch1 + 1, 1, batch);
                return batch[0];
            case CommandMember.Despawn:
                buffer.Despawn(target);
                break;
            case CommandMember.Set:
                buffer.Set(target, new Health(5));
                break;
            case CommandMember.Remove:
                buffer.Remove<Health>(target);
                break;
            case CommandMember.LastPlaybackSkippedCount:
                _ = buffer.LastPlaybackSkippedCount;
                break;
            case CommandMember.Playback:
                buffer.Playback();
                break;
            case CommandMember.Clear:
                buffer.Clear();
                break;
            case CommandMember.Dispose:
                buffer.Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, null);
        }

        return Entity.Null;
    }

    /// <summary>Reads every committed record of <paramref name="buffer"/>'s stream, checking that they fill it exactly.</summary>
    public static unsafe List<ReadRecord> ReadRecords(CommandBuffer buffer)
    {
        CommandStream stream = buffer.Stream;
        List<ReadRecord> records = [];
        int offset = 0;
        while (offset < stream.Length)
        {
            Assert.Equal(0, offset % CommandRecord.Alignment);
            var record = (CommandRecord*)stream.At(offset);
            Assert.Equal(0, record->PayloadBytes % CommandRecord.Alignment);
            List<ReadEntry> entries = [];
            byte* entry = (byte*)(record + 1);
            for (int i = 0; i < record->ComponentCount; i++)
            {
                var header = (CommandComponent*)entry;
                int padded = CommandRecord.Align(header->ValueBytes);
                byte* value = entry + CommandComponent.Size;
                entries.Add(new ReadEntry(
                    header->Id,
                    header->ValueBytes,
                    new ReadOnlySpan<byte>(value, header->ValueBytes).ToArray(),
                    new ReadOnlySpan<byte>(value + header->ValueBytes, padded - header->ValueBytes).ToArray()));
                entry = value + padded;
            }

            Assert.Equal(record->PayloadBytes, (int)(entry - (byte*)(record + 1)));
            records.Add(new ReadRecord(record->Op, record->Flags, record->ComponentCount, record->PayloadBytes, record->Target, entries));
            offset += CommandRecord.Size + record->PayloadBytes;
        }

        Assert.Equal(stream.Length, offset);
        return records;
    }

    /// <summary>The bytes of a value, as a record holds them.</summary>
    public static unsafe byte[] BytesOf<T>(T value)
        where T : unmanaged => new ReadOnlySpan<byte>(&value, sizeof(T)).ToArray();

    /// <summary>The number of pending entities in the world's table.</summary>
    public static int PendingCount(EcsWorld world) => world.Entities.PendingCount;

    /// <summary>The generation the world's table holds now for <paramref name="entity"/>'s slot.</summary>
    public static uint SlotGeneration(EcsWorld world, Entity entity) => world.Entities.GetRecord((int)entity.Index).Generation;

    /// <summary>A fresh tracking allocator and a world over it with small chunks.</summary>
    public static (TrackingAllocator Tracking, EcsWorld World) NewTrackedWorld(int maxEntities = 1 << 20)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        return (tracking, EntityTestSupport.NewWorld(tracking, initialEntityCapacity: Math.Min(16, maxEntities), maxEntities: maxEntities));
    }
}
