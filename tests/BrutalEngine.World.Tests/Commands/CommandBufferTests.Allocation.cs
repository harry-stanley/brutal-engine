using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// Steady recording and clearing of a command buffer allocate no managed memory and, once the stream and the entity
/// table have grown to the round's size, make no allocator calls (docs/design/world.md, section 10). Measured on this thread, with background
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

        }

        tracking.ThrowIfLeaks();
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
