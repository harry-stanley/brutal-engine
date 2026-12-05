using System;
using System.Collections.Generic;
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
    public void SyncPoint_PlaysBackOnlyTheBuffersBeforeIt()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(0));
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<int> seen = [];
            schedule.Add(new TestSystem(run: (in SystemContext c) => c.Commands.Set(entity, new Health(1))), Options("Early"));
            schedule.Add(
                new TestSystem(
                    b => b.Reads<Health>(),
                    (in SystemContext c) =>
                    {
                        seen.Add(c.World.Get<Health>(entity).Value);
                        c.Commands.Set(entity, new Health(2));
                    }),
                Options("Before", after: ["Early"]));
            schedule.AddSyncPoint(Options("Sync", after: ["Before"]));
            schedule.Add(
                new TestSystem(
                    b => b.Reads<Health>(),
                    (in SystemContext c) =>
                    {
                        seen.Add(c.World.Get<Health>(entity).Value);
                        c.Commands.Set(entity, new Health(3));
                    }),
                Options("After", after: ["Sync"]));
            schedule.Add(new TestSystem(b => b.Reads<Health>(), (in SystemContext c) => seen.Add(c.World.Get<Health>(entity).Value)), Options("Last", after: ["After"]));

            schedule.Run(TimeSpan.Zero);

            // Before the sync point nothing is played; it plays Early then Before; After's command waits for the end.
            Assert.Equal([0, 2, 2], seen);
            Assert.Equal(3, world.Get<Health>(entity).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SpawnBeforeSyncPoint_AddedAfter()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            _ = world.Spawn(new Health(0));
            Schedule schedule = new(world, ScheduleLabel.Update);
            Entity spawned = Entity.Null;
            bool spawn = false;
            List<string> sightings = [];
            schedule.Add(
                new TestSystem(run: (in SystemContext c) =>
                {
                    if (spawn)
                    {
                        spawned = c.Commands.Spawn(new Health(7));
                    }
                }),
                Options("Spawner"));
            schedule.Add(Watcher("Early"), Options("Early", after: ["Spawner"]));
            schedule.AddSyncPoint(Options("Sync", after: ["Early"]));
            schedule.Add(Watcher("Late"), Options("Late", after: ["Sync"]));

            schedule.Run(TimeSpan.Zero);
            sightings.Clear();
            spawn = true;
            schedule.Run(TimeSpan.Zero);
            spawn = false;
            sightings.Add("|");
            schedule.Run(TimeSpan.Zero);

            // Same run: only the system after the sync point sees it as Added. Next run: the one before it does.
            Assert.Equal(["Late", "|", "Early"], sightings);
            Assert.True(world.IsAlive(spawned));

            TestSystem Watcher(string name)
            {
                Query? query = null;
                return new TestSystem(
                    b => query = b.Query().Added<Health>().Build(),
                    (in SystemContext _) =>
                    {
                        foreach (ChunkView chunk in query!)
                        {
                            if (!spawned.IsNull && chunk.Entities.Contains(spawned))
                            {
                                sightings.Add(name);
                            }
                        }
                    });
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ExclusiveSystem_PlaysBackPendingBuffersFirst()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            Entity spawned = Entity.Null;
            Entity own = Entity.Null;
            List<string> states = [];
            schedule.Add(new TestSystem(run: (in SystemContext c) => spawned = c.Commands.Spawn(new Health(1))), Options("Spawner"));
            schedule.Add(new TestSystem(run: (in SystemContext c) => states.Add(State(c.World))), Options("Shared", after: ["Spawner"]));
            schedule.Add(
                new TestSystem(
                    b => b.Exclusive(),
                    (in SystemContext c) =>
                    {
                        states.Add(State(c.World));
                        own = c.Commands.Spawn();
                    }),
                Options("Exclusive", after: ["Shared"]));

            schedule.Run(TimeSpan.Zero);

            // The exclusive system's own commands play back at the end of the run, like every other buffer.
            Assert.Equal(["pending", "alive"], states);
            Assert.True(world.IsAlive(own));

            string State(EcsWorld w) => w.IsAlive(spawned) ? "alive" : w.IsPending(spawned) ? "pending" : "neither";
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SystemThrows_UnplayedBuffersCleared_PlayedStay()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            Entity played = Entity.Null;
            Entity unplayed = Entity.Null;
            InvalidCastException failure = new("system failed");
            schedule.Add(new TestSystem(run: (in SystemContext c) => played = c.Commands.Spawn(new Health(1))), Options("Early"));
            schedule.AddSyncPoint(Options("Sync", after: ["Early"]));
            schedule.Add(
                new TestSystem(run: (in SystemContext c) =>
                {
                    unplayed = c.Commands.Spawn(new Health(2));
                    throw failure;
                }),
                Options("Thrower", after: ["Sync"]));

            Assert.Same(failure, Assert.Throws<InvalidCastException>(() => schedule.Run(TimeSpan.Zero)));

            // The sync point's playback stays applied; the thrower's reservation is released, so its entity is stale.
            Assert.True(world.IsAlive(played));
            Assert.False(world.IsAlive(unplayed));
            Assert.False(world.IsPending(unplayed));
            Assert.Equal(1, world.EntityCount);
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
