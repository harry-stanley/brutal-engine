using System;
using System.Collections.Generic;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Ticks;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// Change detection across systems and sync points (docs/design/world.md, section 5, "System-owned queries", section
/// 7, "Sync points" and "Ticks", and section 12, "Change detection"): which run of an observing system first sees a
/// write, for every placement of the writer, the observer and the sync points, every kind of write, both filters, and
/// start ticks that put the runs past 2³¹ and across the wrap to 0. A clamp row drives a schedule across a 2³⁰
/// boundary through the tick seam.
/// </summary>
public sealed class ChangeDetectionMatrixTests
{
    private const uint Interval = TickTestSupport.Interval;

    // A row is: the layout in run order ("W" writer, "O" observer, "X" an observer that is also the writer, "|" a sync
    // point; "!" marks an exclusive system), what the writer does in run 2 only, the observer's filter, and the runs
    // (1 to 4) in which the observer's filter yields the chunk holding the subject: the written entity for Write and
    // Set, the spawned one for spawns. Run 1 is every system's first run, which matches every chunk that exists.
    private static readonly (string Layout, string Write, string Filter, int[] Runs)[] _rows =
    [
        // Direct writes: seen in the same run by a later system, in the next run by an earlier one, never by the writer.
        ("W O", "Write", "Changed", [1, 2]),
        ("O W", "Write", "Changed", [1, 3]),
        ("X", "Write", "Changed", [1]),
        ("W | O", "Write", "Changed", [1, 2]),

        // Buffered sets: placed at the first sync point after the writer, so seen in the same run only past it.
        ("W O", "Set", "Changed", [1, 3]),
        ("W | O", "Set", "Changed", [1, 2]),
        ("| W O", "Set", "Changed", [1, 3]),
        ("W O |", "Set", "Changed", [1, 3]),
        ("O W", "Set", "Changed", [1, 3]),
        ("O | W", "Set", "Changed", [1, 3]),
        ("W | O |", "Set", "Changed", [1, 2]),
        ("W O!", "Set", "Changed", [1, 2]),
        ("O! W", "Set", "Changed", [1, 3]),

        // A system sees what the end-of-run sync point placed from its own buffer, on its next run.
        ("X", "Set", "Changed", [1, 3]),
        ("X", "Spawn", "Added", [3]),

        // Replacing a value isn't an addition.
        ("W | O", "Set", "Added", [1]),

        // Buffered spawns, seen as Added (and as Changed: placing a row stamps every column).
        ("W O", "Spawn", "Added", [3]),
        ("W | O", "Spawn", "Added", [2]),
        ("W O |", "Spawn", "Added", [3]),
        ("O W", "Spawn", "Added", [3]),
        ("W O!", "Spawn", "Added", [2]),
        ("W | O", "Spawn", "Changed", [2]),

        // An exclusive system's direct structural calls stamp its own run's tick.
        ("W! O", "WorldSpawn", "Added", [2]),
        ("O W!", "WorldSpawn", "Added", [3]),
    ];

    // Ticks the world starts at: the default, past 2³¹ (so no plain comparison holds), and 5 below the wrap to 0, so the
    // runs cross it and the clamp at 0.
    private static readonly uint[] _startTicks = [1, (2 * Interval) + 5, uint.MaxValue - 5];

    /// <summary>Every row at every start tick.</summary>
    public static TheoryData<string, string, string, int[], uint> Matrix()
    {
        TheoryData<string, string, string, int[], uint> data = [];
        foreach (uint start in _startTicks)
        {
            foreach ((string layout, string write, string filter, int[] runs) in _rows)
            {
                data.Add(layout, write, filter, runs, start);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Run_WriteInLayout_ObserverSeesItInExpectedRuns(string layout, string write, string filter, int[] runs, uint startTick)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            // The tick is set before anything is stamped, so no stored tick is ever 2³¹ or more behind it.
            world.SetChangeTickForTesting(startTick);
            var scenario = new Scenario(world, write, filter);
            Schedule schedule = new(world, ScheduleLabel.Update);
            string? previous = null;
            int syncPoints = 0;
            foreach (string token in layout.Split(' '))
            {
                string name = token == "|" ? $"Sync{++syncPoints}" : token;
                SystemOptions options = Options(name, after: previous is null ? [] : [previous]);
                if (token == "|")
                {
                    schedule.AddSyncPoint(options);
                }
                else
                {
                    schedule.Add(scenario.System(token), options);
                }

                previous = name;
            }

            for (scenario.Run = 1; scenario.Run <= 4; scenario.Run++)
            {
                schedule.Run(TimeSpan.Zero);
            }

            Assert.Equal(runs, scenario.Sightings);
            if (write is "Write" or "Set")
            {
                Assert.Equal(write == "Write" ? 1 : 42, world.Get<Health>(scenario.Target).Value);
            }
            else
            {
                Assert.True(world.IsAlive(scenario.Spawned));
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void AcrossClamp_SystemSeesPendingChange()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            var scenario = new Scenario(world, "Write", "Changed");
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(scenario.System("O"), Options("O"));
            schedule.Add(scenario.System("W"), Options("W", after: ["O"]));

            // Run 2's write comes after the observer: pending against it when run 2 ends.
            scenario.Run = 1;
            schedule.Run(TimeSpan.Zero);
            scenario.Run = 2;
            schedule.Run(TimeSpan.Zero);
            uint written = TickTestSupport.ChangedOf<Health>(world, scenario.Target);

            // Run 3 starts one tick before 2³¹, so the advance before the observer reaches it and clamps.
            const uint Boundary = 2 * Interval;
            world.SetChangeTickForTesting(Boundary - 1);
            scenario.Run = 3;
            schedule.Run(TimeSpan.Zero);
            scenario.Run = 4;
            schedule.Run(TimeSpan.Zero);

            // Seen once, in run 3: the clamp put the observer's last-run tick one below the clamped stamp.
            Assert.Equal([1, 3], scenario.Sightings);
            Assert.True(written < Interval);
            Assert.Equal(Boundary - Interval, scenario.LastRunTicks[2]);
            Assert.Equal(Boundary - Interval + 1, TickTestSupport.ChangedOf<Health>(world, scenario.Target));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void AcrossClamp_IdleSystemSeesPendingChange()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            var scenario = new Scenario(world, "Set", "Changed");
            Schedule observing = new(world, ScheduleLabel.Update);
            observing.Add(scenario.System("O"), Options("O"));
            Schedule writing = new(world, ScheduleLabel.PostUpdate);
            writing.Add(scenario.System("W"), Options("W"));

            scenario.Run = 1;
            observing.Run(TimeSpan.Zero);

            // The other schedule writes (its run 2), then crosses 2³¹ while the observer is idle (a run numbered 1, so
            // the writer, which acts only in run 2, writes nothing at the crossing). The write was played back before it.
            scenario.Run = 2;
            writing.Run(TimeSpan.Zero);
            world.SetChangeTickForTesting((2 * Interval) - 1);
            scenario.Run = 1;
            writing.Run(TimeSpan.Zero);
            Assert.True(world.ChangeTick > 2 * Interval);

            scenario.Run = 3;
            observing.Run(TimeSpan.Zero);
            scenario.Run = 4;
            observing.Run(TimeSpan.Zero);

            Assert.Equal([1, 3], scenario.Sightings);
        }

        tracking.ThrowIfLeaks();
    }

    /// <summary>
    /// The world's subject entities and the systems of a row: a writer that acts in run 2 only and an observer that
    /// records each run in which its filter yields the subject's chunk.
    /// </summary>
    private sealed class Scenario
    {
        private readonly string _write;
        private readonly string _filter;

        public Scenario(EcsWorld world, string write, string filter)
        {
            _write = write;
            _filter = filter;
            Target = world.Spawn(new Health(0));
        }

        /// <summary>Gets or sets the run the schedule is in, 1 to 4: the writer acts in run 2.</summary>
        public int Run { get; set; }

        /// <summary>Gets the entity that Write and Set change.</summary>
        public Entity Target { get; }

        /// <summary>Gets the entity a spawn made, or <see cref="Entity.Null"/>.</summary>
        public Entity Spawned { get; private set; } = Entity.Null;

        /// <summary>Gets the runs in which the observer saw the subject, each once.</summary>
        public List<int> Sightings { get; } = [];

        /// <summary>Gets the observer's <see cref="SystemContext.LastRunTick"/> per run.</summary>
        public List<uint> LastRunTicks { get; } = [];

        /// <summary>The system a layout token stands for.</summary>
        public TestSystem System(string token)
        {
            bool observes = token[0] is 'O' or 'X';
            bool writes = token[0] is 'W' or 'X';
            Query? query = null;
            return new TestSystem(
                b =>
                {
                    if (token.EndsWith('!'))
                    {
                        _ = b.Exclusive();
                    }

                    if (writes && _write == "Write")
                    {
                        _ = b.Writes<Health>();
                    }

                    if (observes)
                    {
                        query = _filter == "Changed" ? b.Query().Changed<Health>().Build() : b.Query().Added<Health>().Build();
                    }
                },
                (in SystemContext c) =>
                {
                    if (observes)
                    {
                        Observe(query!, c.LastRunTick);
                    }

                    if (writes && Run == 2)
                    {
                        Act(c);
                    }
                });
        }

        private void Observe(Query query, uint lastRunTick)
        {
            LastRunTicks.Add(lastRunTick);
            Entity subject = _write is "Write" or "Set" ? Target : Spawned;
            foreach (ChunkView chunk in query)
            {
                if (!subject.IsNull && chunk.Entities.Contains(subject))
                {
                    Sightings.Add(Run);
                }
            }
        }

        private void Act(in SystemContext c)
        {
            switch (_write)
            {
                case "Write":
                    c.World.Write<Health>(Target).Value++;
                    break;
                case "Set":
                    c.Commands.Set(Target, new Health(42));
                    break;
                case "Spawn":
                    Spawned = c.Commands.Spawn(new Health(7));
                    break;
                default:
                    Spawned = c.World.Spawn(new Health(7));
                    break;
            }
        }
    }
}
