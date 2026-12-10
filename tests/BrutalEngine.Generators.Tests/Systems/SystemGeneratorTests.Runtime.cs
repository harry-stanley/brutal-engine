using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core.Memory;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.Generators.Tests.Systems;

// The generated systems at run time: SystemSnippet's classes, compiled with the generator, run in real worlds.
public sealed partial class SystemGeneratorTests
{
    private static readonly TimeSpan _delta = TimeSpan.FromMilliseconds(16);

    [Fact]
    public void Access_ConflictsFollowTerms()
    {
        // VisitSystem writes Position and reads Velocity; With and Without declare nothing, so OnConfigureSystem's writes
        // of Marker and Frozen don't conflict with it. Reads of the same type never conflict.
        TrackingAllocator tracking = NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Schedule schedule = world.Schedules[ScheduleLabel.Update];
            foreach (string name in (string[])["VisitSystem", "ReadVelocitySystem", "ChangedSystem", "ContextSystem", "OnConfigureSystem"])
            {
                _ = SystemSnippet.Add(schedule, name);
            }

            Assert.Equal(
                [
                    new SystemConflict("VisitSystem", "ChangedSystem", typeof(Position).FullName!),
                    new SystemConflict("ChangedSystem", "OnConfigureSystem", typeof(Health).FullName!),
                    new SystemConflict("ContextSystem", "OnConfigureSystem", typeof(Health).FullName!),
                ],
                schedule.Build().UnorderedConflicts);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void RunsEveryMatch_Once()
    {
        TrackingAllocator tracking = NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            var visit = (IRecordingSystem)SystemSnippet.Add(world.Schedules[ScheduleLabel.Update], "VisitSystem");
            (List<Entity> matching, List<Entity> others) = SpawnVisitWorld(world);
            var before = matching.Concat(others).Where(world.Has<Position>).ToDictionary(e => e, e => world.Get<Position>(e));

            world.RunSchedule(ScheduleLabel.Update, _delta);

            // Each match once (the main archetype spans three chunks, its last one partly full), nothing else.
            Assert.Equal(matching.OrderBy(e => e.RawValue), visit.Log.Entities.OrderBy(e => e.RawValue));
            foreach (Entity entity in matching)
            {
                Velocity velocity = world.Get<Velocity>(entity);
                Assert.Equal(before[entity].X + velocity.X, world.Get<Position>(entity).X);
                Assert.Equal(before[entity].Y + velocity.Y, world.Get<Position>(entity).Y);
            }

            Assert.All(others.Where(world.Has<Position>), e => Assert.Equal(before[e], world.Get<Position>(e)));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_StampsWrittenColumnsPerChunk()
    {
        TrackingAllocator tracking = NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            _ = SystemSnippet.Add(world.Schedules[ScheduleLabel.Update], "VisitSystem");
            (List<Entity> matching, List<Entity> others) = SpawnVisitWorld(world);
            using Query changedPositions = world.Query().Changed<Position>().Build();
            using Query changedVelocities = world.Query().Changed<Velocity>().Build();
            Assert.Equal(matching.Count + others.Count(world.Has<Position>), CountRows(changedPositions));
            Assert.Equal(matching.Count + others.Count(world.Has<Velocity>), CountRows(changedVelocities));

            world.RunSchedule(ScheduleLabel.Update, _delta);

            // Every chunk of the two matching archetypes, which hold only matches, has a newer Position tick; no other
            // chunk does, and the in parameter stamped no Velocity column.
            Assert.Equal(matching.Count, CountRows(changedPositions));
            Assert.Equal(0, CountRows(changedVelocities));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ChangedAndAdded_FilterChunks()
    {
        TrackingAllocator tracking = NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Schedule schedule = world.Schedules[ScheduleLabel.Update];
            var changed = (IRecordingSystem)SystemSnippet.Add(schedule, "ChangedSystem");
            var added = (IRecordingSystem)SystemSnippet.Add(schedule, "AddedSystem");
            Entity[] plain = [.. Enumerable.Range(0, 1500).Select(i => world.Spawn(new Health(i), new Position(i, i)))];
            Entity[] moving = [.. Enumerable.Range(0, 100).Select(i => world.Spawn(new Health(i), new Position(i, i), new Velocity(1, 1)))];

            // First run: every chunk; then, with nothing changed, none.
            world.RunSchedule(ScheduleLabel.Update, _delta);
            Assert.Equal(plain.Length + moving.Length, changed.Log.Entities.Count);
            Assert.Equal(moving.OrderBy(e => e.RawValue), added.Log.Entities.OrderBy(e => e.RawValue));
            changed.Log.Entities.Clear();
            added.Log.Entities.Clear();
            world.RunSchedule(ScheduleLabel.Update, _delta);
            Assert.Empty(changed.Log.Entities);
            Assert.Empty(added.Log.Entities);

            // A write to the last plain entity: exactly its chunk, the second of its archetype.
            world.Write<Position>(plain[^1]).X = -1;
            world.RunSchedule(ScheduleLabel.Update, _delta);
            Assert.Equal(ChunkOf(world, plain[^1]).OrderBy(e => e.RawValue), changed.Log.Entities.OrderBy(e => e.RawValue));
            Assert.DoesNotContain(plain[0], changed.Log.Entities);
            Assert.Empty(added.Log.Entities);

            // Velocity added to the first plain entity: the chunk it moves into.
            world.Add(plain[0], new Velocity(2, 2));
            world.RunSchedule(ScheduleLabel.Update, _delta);
            Assert.Equal(moving.Append(plain[0]).OrderBy(e => e.RawValue), added.Log.Entities.OrderBy(e => e.RawValue));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ContextAndEntityParameters()
    {
        TrackingAllocator tracking = NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            var system = (IRecordingSystem)SystemSnippet.Add(world.Schedules[ScheduleLabel.Update], "ContextSystem");
            List<Entity> spawned = [];
            for (int i = 0; i < 2000; i++)
            {
                spawned.Add(world.Spawn(new Health((7 * i) + 3)));
                if (i % 5 == 0)
                {
                    spawned.Add(world.Spawn(new Health((7 * i) + 4), new Position(i, i)));
                }
            }

            TimeSpan[] deltas = [TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(40)];
            world.RunSchedule(ScheduleLabel.Update, deltas[0]);
            world.RunSchedule(ScheduleLabel.Update, deltas[1]);

            // Each run passes each entity once, with its own row's Health, and the run's own context to every call.
            VisitLog log = system.Log;
            Assert.Equal(2 * spawned.Count, log.Entities.Count);
            for (int run = 0; run < 2; run++)
            {
                List<Entity> visited = log.Entities.GetRange(run * spawned.Count, spawned.Count);
                Assert.Equal(spawned.OrderBy(e => e.RawValue), visited.OrderBy(e => e.RawValue));
            }

            SystemContext first = log.Contexts[0];
            Assert.NotNull(first.Commands);
            Assert.Same(world, first.Commands.World);
            for (int k = 0; k < log.Entities.Count; k++)
            {
                SystemContext context = log.Contexts[k];
                int run = k / spawned.Count;
                Assert.Equal(world.Get<Health>(log.Entities[k]).Value, log.Values[k]);
                Assert.Same(world, context.World);
                Assert.Same(first.Commands, context.Commands);
                Assert.Equal(deltas[run], context.Delta);
                Assert.Equal(run == 0, context.IsFirstRun);
                Assert.Equal(log.Contexts[run * spawned.Count].LastRunTick, context.LastRunTick);
            }

            Assert.True(log.Contexts[^1].LastRunTick > first.LastRunTick);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void EightComponents_EachColumnInPlace()
    {
        TrackingAllocator tracking = NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            _ = SystemSnippet.Add(world.Schedules[ScheduleLabel.Update], "EightSystem");
            var entities = new Entity[900];
            for (int i = 0; i < entities.Length; i++)
            {
                entities[i] = world.Spawn(new Slot<S1>(1000 + i), new Slot<S2>(2000 + i), new Slot<S3>(3000 + i), new Slot<S4>(4000 + i));
                world.Add(entities[i], new Slot<S5>(5000 + i));
                world.Add(entities[i], new Slot<S6>(6000 + i));
                world.Add(entities[i], new Slot<S7>(7000 + i));
                world.Add(entities[i], new Slot<S8>(8000 + i));
            }

            world.RunSchedule(ScheduleLabel.Update, _delta);

            for (int i = 0; i < entities.Length; i++)
            {
                Entity e = entities[i];
                int[] actual =
                [
                    world.Get<Slot<S1>>(e).Value, world.Get<Slot<S2>>(e).Value, world.Get<Slot<S3>>(e).Value, world.Get<Slot<S4>>(e).Value,
                    world.Get<Slot<S5>>(e).Value, world.Get<Slot<S6>>(e).Value, world.Get<Slot<S7>>(e).Value, world.Get<Slot<S8>>(e).Value,
                ];
                int[] expected =
                [
                    3000 + (2 * i), 2000 + i, 3000 + i + (3 * (4000 + i)), 4000 + i,
                    5000 + i + (5 * (6000 + i)), 6000 + i, 7000 + i + (7 * (8000 + i)), 8000 + i,
                ];
                Assert.Equal(expected, actual);
            }
        }

        tracking.ThrowIfLeaks();
    }

    internal static TrackingAllocator NewTracking() => new(new HeapAllocator(), "Systems");

    /// <summary>A world with the smallest chunks (16 KiB), so a few thousand entities span several.</summary>
    internal static EcsWorld NewWorld(INativeAllocator allocator) => new(new WorldOptions { Allocator = allocator, ChunkBytes = 16 * 1024 });

    internal static int CountRows(Query query)
    {
        int rows = 0;
        foreach (ChunkView chunk in query)
        {
            rows += chunk.Count;
        }

        return rows;
    }

    /// <summary>
    /// VisitSystem's world: matches in two archetypes (1,500 rows over three chunks, and 700 with Health), and 40
    /// entities each that are Frozen, lack Marker, lack Velocity, or lack Position.
    /// </summary>
    private static (List<Entity> Matching, List<Entity> Others) SpawnVisitWorld(EcsWorld world)
    {
        List<Entity> matching = [];
        List<Entity> others = [];
        for (int i = 0; i < 1500; i++)
        {
            matching.Add(world.Spawn(new Position(i, -i), new Velocity(1, 2), default(Marker)));
            if (i < 700)
            {
                matching.Add(world.Spawn(new Position(-i, i), new Velocity(3, 4), default(Marker), new Health(i)));
            }

            if (i < 40)
            {
                others.Add(world.Spawn(new Position(i, 1), new Velocity(5, 6), default(Marker), default(Frozen)));
                others.Add(world.Spawn(new Position(i, 2), new Velocity(5, 6)));
                others.Add(world.Spawn(new Position(i, 3), default(Marker)));
                others.Add(world.Spawn(new Velocity(5, 6), default(Marker)));
            }
        }

        return (matching, others);
    }

    /// <summary>The entities in the chunk that holds <paramref name="target"/>, a Health and Position entity without Velocity.</summary>
    private static Entity[] ChunkOf(EcsWorld world, Entity target)
    {
        using Query query = world.Query().Read<Health>().Read<Position>().Without<Velocity>().Build();
        foreach (ChunkView chunk in query)
        {
            if (chunk.Entities.Contains(target))
            {
                return chunk.Entities.ToArray();
            }
        }

        throw new InvalidOperationException("No chunk holds the entity.");
    }
}
