using System;
using System.Collections.Generic;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// Running a schedule (docs/design/world.md, sections 5 and 7, "Ticks" and "Exceptions"): order, ticks, the context,
/// system-owned query filters, building on demand, misuse while running, and allocation.
/// </summary>
public sealed class ScheduleRunTests
{
    [Fact]
    public void OrderAndTicks()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<(string Name, uint Tick, uint LastRunTick, bool IsFirstRun, TimeSpan Delta)> log = [];
            var delta = TimeSpan.FromMilliseconds(16);

            // Inserted second but ordered first, so build order differs from insertion order. A advances the tick
            // while it runs, so its last-run tick (the tick when Run returns) differs from the tick it started at.
            schedule.Add(new TestSystem(run: (in SystemContext c) => Log("B", c)), Options("B", after: ["A"]));
            schedule.Add(
                new TestSystem(run: (in SystemContext c) =>
                {
                    Log("A", c);
                    c.World.AdvanceChangeTick();
                }),
                Options("A"));

            schedule.Run(delta);
            uint afterFirst = world.ChangeTick;
            schedule.Run(delta);

            // Built at tick 1. Run 1: A at 2 (returns at 3), B at 4, two playbacks (5, 6). Run 2: A at 7, B at 9.
            Assert.Equal(
                [
                    ("A", 2u, 1u, true, delta),
                    ("B", 4u, 1u, true, delta),
                    ("A", 7u, 3u, false, delta),
                    ("B", 9u, 4u, false, delta),
                ],
                log);
            Assert.Equal(6u, afterFirst);
            Assert.Equal(11u, world.ChangeTick);

            void Log(string name, in SystemContext c)
            {
                Assert.Same(world, c.World);
                log.Add((name, world.ChangeTick, c.LastRunTick, c.IsFirstRun, c.Delta));
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OwnWritesUnseen_LaterSeen()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(0));
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<int> seen = [];
            bool laterWrites = false;
            Query? query = null;

            // The watcher writes every chunk it selects; the later system writes only when asked.
            schedule.Add(
                new TestSystem(
                    b => query = b.Query().Write<Health>().Changed<Health>().Build(),
                    (in SystemContext _) =>
                    {
                        int chunks = 0;
                        foreach (ChunkView chunk in query!)
                        {
                            chunks++;
                            chunk.Write<Health>()[0].Value++;
                        }

                        seen.Add(chunks);
                    }),
                Options("Watcher"));
            schedule.Add(
                new TestSystem(
                    b => b.Writes<Health>(),
                    (in SystemContext c) =>
                    {
                        if (laterWrites)
                        {
                            c.World.Write<Health>(entity).Value += 100;
                        }
                    }),
                Options("Later", after: ["Watcher"]));

            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);
            laterWrites = true;
            schedule.Run(TimeSpan.Zero);
            laterWrites = false;
            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);

            // First run: everything is new. Its own writes are never seen; the later system's write in run 3 is seen in
            // run 4, once.
            Assert.Equal([1, 0, 0, 1, 0], seen);
            Assert.Equal(102, world.Get<Health>(entity).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OwnWriteAfterLoop_Unseen()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(0));
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<int> seen = [];
            Query? query = null;

            // A direct write after the loop: a standalone query would see it, as its loop advanced the tick.
            schedule.Add(
                new TestSystem(
                    b => query = b.Writes<Health>().Query().Changed<Health>().Build(),
                    (in SystemContext c) =>
                    {
                        seen.Add(CountChunks(query!));
                        c.World.Write<Health>(entity).Value++;
                    }),
                Options("Watcher"));

            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);

            Assert.Equal([1, 0, 0], seen);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OwnSecondLoop_Unseen()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            _ = world.Spawn(new Health(0));
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<int> seen = [];
            Query? filter = null;
            Query? writer = null;

            // A second loop, over another of the system's queries, writes after the filtered loop.
            schedule.Add(
                new TestSystem(
                    b =>
                    {
                        filter = b.Query().Changed<Health>().Build();
                        writer = b.Query().Write<Health>().Build();
                    },
                    (in SystemContext _) =>
                    {
                        seen.Add(CountChunks(filter!));
                        foreach (ChunkView chunk in writer!)
                        {
                            chunk.Write<Health>()[0].Value++;
                        }
                    }),
                Options("Watcher"));

            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);

            Assert.Equal([1, 0, 0], seen);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SkippedFirstEnumeration_FiltersAgainstSystemRun()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            _ = world.Spawn(new Health(0));
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<int> seen = [];
            List<uint> contextTicks = [];
            Query? query = null;

            // The first run doesn't enumerate; the system has still run, so nothing older is new to it afterwards.
            schedule.Add(
                new TestSystem(
                    b => query = b.Query().Changed<Health>().Build(),
                    (in SystemContext c) =>
                    {
                        contextTicks.Add(c.LastRunTick);
                        if (!c.IsFirstRun)
                        {
                            Assert.Equal(c.LastRunTick, query!.LastRunTick);
                            seen.Add(CountChunks(query));
                        }
                    }),
                Options("Watcher"));
            _ = schedule.Build();
            bool hasRunBefore = query!.HasRun;

            schedule.Run(TimeSpan.Zero);
            bool hasRunAfter = query.HasRun;
            schedule.Run(TimeSpan.Zero);

            Assert.False(hasRunBefore);
            Assert.True(hasRunAfter);
            Assert.Equal([0], seen);
            Assert.Equal(2, contextTicks.Count);
            Assert.True(contextTicks[1] > contextTicks[0]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SystemQuery_EnumeratedOutsideRun_ChangesNoTick()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            _ = world.Spawn(new Health(0));
            Schedule schedule = new(world, ScheduleLabel.Update);
            Query? query = null;
            schedule.Add(new TestSystem(b => query = b.Query().Changed<Health>().Build()), Options("Watcher"));
            _ = schedule.Build();
            uint tick = world.ChangeTick;

            int chunks = CountChunks(query!);

            Assert.Equal(1, chunks);
            Assert.Equal(tick, world.ChangeTick);
            Assert.False(query!.HasRun);
            Assert.Equal(-1, query.TickSlot);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_AfterAdd_BuildsFirst()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<string> order = [];
            TestSystem first = new(run: (in SystemContext _) => order.Add("A"));
            TestSystem second = new(run: (in SystemContext _) => order.Add("B"));
            schedule.Add(first, Options("A"));
            _ = schedule.Build();

            schedule.Run(TimeSpan.Zero);
            schedule.Add(second, Options("B", before: ["A"]));
            schedule.Run(TimeSpan.Zero);

            Assert.Equal(["A", "B", "A"], order);
            Assert.Equal(1, first.ConfigureCount);
            Assert.Equal(1, second.ConfigureCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_BuildFails_ThrowsBeforeAnySystemRuns()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            TestSystem system = new();
            schedule.Add(system, Options("A"));
            schedule.Add(new TestSystem(), Options("B", after: ["Missing"]));
            uint tick = world.ChangeTick;

            ArgumentException exception = Assert.Throws<ArgumentException>(() => schedule.Run(TimeSpan.Zero));

            Assert.Contains("'B' is ordered After 'Missing'", exception.Message, StringComparison.Ordinal);
            Assert.Equal(0, system.RunCount);
            Assert.Equal(tick, world.ChangeTick);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_FromRunningSystem_ScheduleMembersThrow()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            Schedule other = new(world, ScheduleLabel.PostUpdate);
            List<string> messages = [];
            TestSystem system = new(run: (in SystemContext _) =>
            {
                messages.Add(Catch(() => schedule.Run(TimeSpan.Zero)));
                messages.Add(Catch(() => schedule.Build()));
                messages.Add(Catch(() => other.Add(new TestSystem(), Options("X"))));
                messages.Add(Catch(() => other.AddSyncPoint(Options("Y"))));
            });
            schedule.Add(system, Options("A"));

            schedule.Run(TimeSpan.Zero);

            Assert.Equal(4, messages.Count);
            Assert.Contains("Schedule.Run: a schedule of this world is running", messages[0], StringComparison.Ordinal);
            Assert.Contains("Schedule.Build: a schedule of this world is running", messages[1], StringComparison.Ordinal);
            Assert.Contains("Schedule.Add: a schedule of this world is running", messages[2], StringComparison.Ordinal);
            Assert.Contains("Schedule.AddSyncPoint: a schedule of this world is running", messages[3], StringComparison.Ordinal);
            Assert.Equal(0, other.SystemCount);

            // Usable again once the run has returned: the next run runs the system, and the other schedule takes additions.
            schedule.Run(TimeSpan.Zero);
            other.AddSyncPoint(Options("Y"));
            Assert.Equal(2, system.RunCount);
            Assert.Equal(1, other.SystemCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_SystemThrows_PropagatesAndStaysUsable()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            InvalidCastException failure = new("system failed");
            bool fail = true;
            List<bool> firstRuns = [];
            TestSystem after = new();
            schedule.Add(
                new TestSystem(run: (in SystemContext c) =>
                {
                    firstRuns.Add(c.IsFirstRun);
                    if (fail)
                    {
                        throw failure;
                    }
                }),
                Options("Thrower"));
            schedule.Add(after, Options("After", after: ["Thrower"]));

            Assert.Same(failure, Assert.Throws<InvalidCastException>(() => schedule.Run(TimeSpan.Zero)));
            int afterRuns = after.RunCount;
            fail = false;
            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);

            // The run stopped at the throw, and the thrower's run didn't complete, so its next run is still its first.
            Assert.Equal(0, afterRuns);
            Assert.Equal([true, true, false], firstRuns);
            Assert.Equal(2, after.RunCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_SystemDisposesWorld_ThrowsObjectDisposed()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        EcsWorld world = SystemTestSupport.NewWorld(tracking);
        Schedule schedule = new(world, ScheduleLabel.Update);
        TestSystem after = new();
        schedule.Add(
            new TestSystem(run: (in SystemContext c) =>
            {
                _ = c.Commands.Spawn(new Health(1));
                c.World.Dispose();
            }),
            Options("Disposer"));
        schedule.Add(after, Options("After", after: ["Disposer"]));

        ObjectDisposedException exception = Assert.Throws<ObjectDisposedException>(() => schedule.Run(TimeSpan.Zero));

        Assert.Equal(typeof(EcsWorld).FullName, exception.ObjectName);
        Assert.Equal(0, after.RunCount);
        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Steady_DoesNotAllocate()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            for (int i = 0; i < 64; i++)
            {
                _ = world.Spawn(new Health(i), new Position(i, i));
            }

            Schedule schedule = new(world, ScheduleLabel.Update);
            SteadyState state = new();
            var systems = new SteadySystem[10];
            for (int i = 0; i < systems.Length; i++)
            {
                systems[i] = new SteadySystem(i, state);
                schedule.Add(systems[i], Options("S" + i, after: i == 0 ? [] : ["S" + (i - 1)]));
            }

            schedule.AddSyncPoint(Options("Sync", after: ["S4"], before: ["S5"]));
            var delta = TimeSpan.FromMilliseconds(16);
            for (int i = 0; i < 16; i++)
            {
                schedule.Run(delta);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1_000; i++)
            {
                schedule.Run(delta);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, allocated);
            Assert.Equal(1_016, systems[9].Runs);
            Assert.Equal(65, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    private static int CountChunks(Query query)
    {
        int chunks = 0;
        foreach (ChunkView chunk in query)
        {
            chunks += chunk.Count > 0 ? 1 : 0;
        }

        return chunks;
    }

    private static string Catch(Action action)
    {
        try
        {
            action();
            return "no exception";
        }
        catch (InvalidOperationException exception)
        {
            return exception.Message;
        }
    }

    /// <summary>
    /// A frame-loop system: a query loop that reads and writes, random access, and a command each run. System 0 spawns
    /// an entity each run and system 1 despawns the one spawned the run before, so the world's size stays the same.
    /// System 7 is exclusive, so pending buffers play back at its start too.
    /// </summary>
    private sealed class SteadySystem(int index, SteadyState state) : ISystem
    {
        private Query? _query;
        private Entity _first;

        public int Runs { get; private set; }

        public void Configure(SystemBuilder builder)
        {
            _query = builder.Reads<Health>().Writes<Position>().Query().Read<Health>().Write<Position>().Changed<Health>().Build();
            if (index == 7)
            {
                _ = builder.Exclusive();
            }
        }

        public void Run(in SystemContext context)
        {
            Runs++;
            foreach (ChunkView chunk in _query!)
            {
                ReadOnlySpan<Health> health = chunk.Read<Health>();
                Span<Position> positions = chunk.Write<Position>();
                for (int row = 0; row < chunk.Count; row++)
                {
                    positions[row].X += health[row].Value * context.DeltaSeconds;
                }

                _first = chunk.Entities[0];
            }

            if (!_first.IsNull)
            {
                context.World.Write<Position>(_first).Y += 1;
                context.Commands.Set(_first, new Health(context.World.Get<Health>(_first).Value + 1));
            }

            if (index == 0)
            {
                state.Spawned = context.Commands.Spawn(new Health(index), new Position(0, 0));
            }
            else if (index == 1)
            {
                if (!state.Previous.IsNull)
                {
                    context.Commands.Despawn(state.Previous);
                }

                state.Previous = state.Spawned;
            }
        }
    }

    /// <summary>The entities the steady systems spawn and despawn.</summary>
    private sealed class SteadyState
    {
        public Entity Spawned { get; set; }

        public Entity Previous { get; set; }
    }
}
