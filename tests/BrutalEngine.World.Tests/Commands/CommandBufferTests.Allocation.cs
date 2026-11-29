using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// Steady recording, playback and clearing of a command buffer allocate no managed memory and, once the stream, the
/// entity table and the chunk pool have grown to the round's size, make no allocator calls (docs/design/world.md,
/// section 10). Measured on this thread, with background
/// collection off in this test host (AllocationMeasurementTests).
/// </summary>
public sealed partial class CommandBufferTests
{
    private const int SteadyRounds = 50;

    [Fact]
    public void Steady_DoesNotAllocate()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = EntityTestSupport.NewWorld(tracking, initialEntityCapacity: 64))
        {
            Entity target = world.Spawn(new Health(1), new Position(2, 3));
            using CommandBuffer buffer = new(world, 8);

            // Warm up every member measured below, with the same generic instantiations, so the stream and the entity
            // table have grown to a round's size and every path is compiled.
            long checksum = RecordEveryKind(buffer, target);
            buffer.Clear();
            checksum += RecordEveryKind(buffer, target);
            buffer.Clear();

            long nativeAllocations = tracking.TotalAllocationCount;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int round = 0; round < SteadyRounds; round++)
            {
                checksum += RecordEveryKind(buffer, target);
                checksum += buffer.CommandCount + buffer.ByteCount;
                buffer.Clear();
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.Equal(nativeAllocations, tracking.TotalAllocationCount);
            Assert.NotEqual(0, checksum);
            Assert.Equal(0, CommandTestSupport.PendingCount(world));

            // Playback, measured on its own: every record kind's path, including a skipped dead target, with each
            // round's spawns despawned again so the world returns to the same rows.
            Entity dead = world.Spawn();
            world.Despawn(dead);
            checksum += PlayRound(buffer, target, dead);
            checksum += PlayRound(buffer, target, dead);
            nativeAllocations = tracking.TotalAllocationCount;
            long playbackAllocated = 0;
            for (int round = 0; round < SteadyRounds; round++)
            {
                RecordPlayRound(buffer, target, dead);
                long start = GC.GetAllocatedBytesForCurrentThread();
                buffer.Playback();
                playbackAllocated += GC.GetAllocatedBytesForCurrentThread() - start;
                checksum += world.Get<Health>(target).Value + world.EntityCount + buffer.LastPlaybackSkippedCount;
            }

            Assert.Equal(0, playbackAllocated);
            Assert.Equal(nativeAllocations, tracking.TotalAllocationCount);
            Assert.Equal(1, world.EntityCount);
            Assert.Equal(1, buffer.LastPlaybackSkippedCount);
        }

        tracking.ThrowIfLeaks();
    }

    private static long PlayRound(CommandBuffer buffer, Entity target, Entity dead)
    {
        RecordPlayRound(buffer, target, dead);
        buffer.Playback();
        return buffer.LastPlaybackSkippedCount;
    }

    /// <summary>
    /// Records one command of every kind for playback: each spawn arity, a set that adds and one that replaces, a tag
    /// set, a removal, a despawn of a dead entity (skipped), and the despawns of the round's spawns.
    /// </summary>
    private static void RecordPlayRound(CommandBuffer buffer, Entity target, Entity dead)
    {
        Entity s0 = buffer.Spawn();
        Entity s1 = buffer.Spawn(new Position(1, 2));
        Entity s2 = buffer.Spawn(new Position(1, 2), new Health(3));
        Entity s3 = buffer.Spawn(new Position(1, 2), new Health(3), default(Marker));
        Entity s4 = buffer.Spawn(new Position(1, 2), new Health(3), default(Marker), new Payload(4));
        buffer.Set(target, new Payload(5));
        buffer.Set(target, new Health(6));
        buffer.Set(target, default(Marker));
        buffer.Remove<Payload>(target);
        buffer.Remove<Marker>(target);
        buffer.Despawn(dead);
        buffer.Despawn(s0);
        buffer.Despawn(s1);
        buffer.Despawn(s2);
        buffer.Despawn(s3);
        buffer.Despawn(s4);
    }

    /// <summary>
    /// Records one command of every kind: each spawn arity (with data components and a tag), a despawn, a set of a data
    /// component and of a tag, and a removal. Returns a checksum over the reserved entities.
    /// </summary>
    private static long RecordEveryKind(CommandBuffer buffer, Entity target)
    {
        long checksum = buffer.Spawn().Index;
        checksum += buffer.Spawn(new Position(1, 2)).Index;
        checksum += buffer.Spawn(new Position(1, 2), new Health(3)).Index;
        checksum += buffer.Spawn(new Position(1, 2), new Health(3), default(Marker)).Index;
        Entity last = buffer.Spawn(new Position(1, 2), new Health(3), default(Marker), new Payload(4));
        checksum += last.Index + last.Generation;
        buffer.Set(target, new Payload(5));
        buffer.Set(target, default(Marker));
        buffer.Remove<Payload>(target);
        buffer.Despawn(last);
        return checksum;
    }
}
