using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// The systems' command buffers (docs/design/world.md, section 7, "Sync points" and "Exceptions"): playback in system
/// order at sync points, at the start of exclusive systems and at the end of each run, and clearing when a run throws.
/// </summary>
public sealed class SyncPointTests
{
    [Fact]
    public void Playback_InSystemOrder()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(0));
            Schedule schedule = new(world, ScheduleLabel.Update);

            // Inserted in the opposite order to the run order, so neither insertion order nor its reverse passes.
            schedule.Add(new TestSystem(run: (in SystemContext c) => c.Commands.Set(entity, new Health(3))), Options("Third", after: ["Second"]));
            schedule.Add(new TestSystem(run: (in SystemContext c) => c.Commands.Set(entity, new Health(2))), Options("Second", after: ["First"]));
            schedule.Add(new TestSystem(run: (in SystemContext c) => c.Commands.Set(entity, new Health(1))), Options("First"));

            schedule.Run(TimeSpan.Zero);

            Assert.Equal(3, world.Get<Health>(entity).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void PlaybackThrows_LaterBuffersCleared()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            Entity later = Entity.Null;

            // Huge alone is too wide for the test world's 16 KiB chunks, so placing it throws during playback.
            schedule.Add(new TestSystem(run: (in SystemContext c) => _ = c.Commands.Spawn(new Huge(1))), Options("Refused"));
            schedule.Add(new TestSystem(run: (in SystemContext c) => later = c.Commands.Spawn(new Health(2))), Options("Later", after: ["Refused"]));

            _ = Assert.Throws<InvalidOperationException>(() => schedule.Run(TimeSpan.Zero));

            Assert.False(world.IsPending(later));
            Assert.False(world.IsAlive(later));
            Assert.Equal(0, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }
}
