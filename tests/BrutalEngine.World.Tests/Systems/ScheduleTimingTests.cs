using System;
using System.Collections.Generic;
using BrutalEngine.Core.Memory;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// Schedule timings (docs/design/world.md, section 7, "Timings"): one per system and sync point in run order, measured
/// with <see cref="WorldOptions.Clock"/>, and what <see cref="Schedule.GetTimings"/> returns around runs and failures.
/// </summary>
public sealed class ScheduleTimingTests
{
    [Fact]
    public void ExecutionOrder_IncludesSyncPoints()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        ManualClock clock = new();
        using (EcsWorld world = NewWorld(tracking, clock))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);

            // Inserted out of run order; each system takes a different time, and Late's buffer plays at the end, untimed.
            schedule.Add(Taking(clock, 30), Options("Late", after: ["Sync"]));
            schedule.AddSyncPoint(Options("Sync", after: ["Early"]));
            schedule.Add(Taking(clock, 10, spawn: true), Options("Early"));
            schedule.Add(Taking(clock, 20, exclusive: true), Options("Exclusive", after: ["Early"], before: ["Sync"]));
            var timings = new SystemTiming[4];

            schedule.Run(TimeSpan.Zero);
            int count = schedule.GetTimings(timings);

            Assert.Equal(4, count);
            Assert.Equal(
                [
                    new SystemTiming("Early", TimeSpan.FromMicroseconds(10)),
                    new SystemTiming("Exclusive", TimeSpan.FromMicroseconds(20)),
                    new SystemTiming("Sync", TimeSpan.Zero),
                    new SystemTiming("Late", TimeSpan.FromMicroseconds(30)),
                ],
                timings);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void GetTimings_EachRunReplacesTheLast()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        ManualClock clock = new();
        using (EcsWorld world = NewWorld(tracking, clock))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            long step = 5;
            schedule.Add(new TestSystem(run: (in SystemContext _) => clock.Now += step), Options("A"));
            var timings = new SystemTiming[3];
            int beforeRun = schedule.GetTimings(timings);

            schedule.Run(TimeSpan.Zero);
            step = 7;
            schedule.Run(TimeSpan.Zero);
            int count = schedule.GetTimings(timings);

            Assert.Equal(0, beforeRun);
            Assert.Equal(1, count);
            Assert.Equal(new SystemTiming("A", TimeSpan.FromMicroseconds(7)), timings[0]);
            Assert.Equal(default, timings[1]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void GetTimings_AfterThrowAndDuringRun_HoldsCompletedEntries()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        ManualClock clock = new();
        using (EcsWorld world = NewWorld(tracking, clock))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            Schedule other = new(world, ScheduleLabel.PostUpdate);
            List<int> duringRun = [];
            var timings = new SystemTiming[3];
            other.Add(new TestSystem(run: (in SystemContext _) => clock.Now += 4), Options("Other"));
            other.Run(TimeSpan.Zero);
            schedule.Add(new TestSystem(run: (in SystemContext _) => clock.Now += 2), Options("First"));
            schedule.Add(
                new TestSystem(run: (in SystemContext _) =>
                {
                    duringRun.Add(schedule.GetTimings(timings));
                    duringRun.Add(other.GetTimings(timings.AsSpan(1)));
                    throw new InvalidCastException("system failed");
                }),
                Options("Thrower", after: ["First"]));

            _ = Assert.Throws<InvalidCastException>(() => schedule.Run(TimeSpan.Zero));
            int afterThrow = schedule.GetTimings(timings);

            // During the run: this schedule's entries so far, and the other schedule's last run.
            Assert.Equal([1, 1], duringRun);
            Assert.Equal(1, afterThrow);
            Assert.Equal(new SystemTiming("First", TimeSpan.FromMicroseconds(2)), timings[0]);
            Assert.Equal(new SystemTiming("Other", TimeSpan.FromMicroseconds(4)), timings[1]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void GetTimings_DestinationTooShort_ThrowsAndCopiesNothing()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(), Options("A"));
            schedule.AddSyncPoint(Options("B", after: ["A"]));
            schedule.Run(TimeSpan.Zero);
            SystemTiming sentinel = new("untouched", TimeSpan.FromDays(1));
            SystemTiming[] shortDestination = [sentinel];
            var exact = new SystemTiming[2];

            ArgumentException exception = Assert.Throws<ArgumentException>(() => schedule.GetTimings(shortDestination));
            int copied = schedule.GetTimings(exact);

            Assert.Equal("destination", exception.ParamName);
            Assert.Contains("holds 1 timings; the last run has 2", exception.Message, StringComparison.Ordinal);
            Assert.Equal(sentinel, shortDestination[0]);
            Assert.Equal(2, copied);
            Assert.Equal(["A", "B"], [exact[0].Name, exact[1].Name]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void GetTimings_AfterBuild_ReturnsZero()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(), Options("A"));
            schedule.Run(TimeSpan.Zero);
            schedule.Add(new TestSystem(), Options("B"));

            _ = schedule.Build();
            int count = schedule.GetTimings([]);

            Assert.Equal(0, count);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void GetTimings_OtherThreadOrDisposed_Throws()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        EcsWorld world = SystemTestSupport.NewWorld(tracking);
        Schedule schedule = new(world, ScheduleLabel.Update);

        Exception? failure = Entities.EntityTestSupport.RunOnOtherThread(() => _ = schedule.GetTimings([]));
        world.Dispose();
        ObjectDisposedException disposed = Assert.Throws<ObjectDisposedException>(() => schedule.GetTimings([]));

        Assert.Equal("Schedule.GetTimings", Assert.IsType<Core.WrongThreadException>(failure).ApiName);
        Assert.Equal(typeof(EcsWorld).FullName, disposed.ObjectName);
        tracking.ThrowIfLeaks();
    }

    private static EcsWorld NewWorld(INativeAllocator allocator, TimeProvider clock) =>
        new(new WorldOptions { Allocator = allocator, ChunkBytes = WorldOptions.SmallestChunkBytes, Clock = clock });

    private static TestSystem Taking(ManualClock clock, long microseconds, bool spawn = false, bool exclusive = false) =>
        new(
            b =>
            {
                if (exclusive)
                {
                    _ = b.Exclusive();
                }
            },
            (in SystemContext c) =>
            {
                clock.Now += microseconds;
                if (spawn)
                {
                    _ = c.Commands.Spawn();
                }
            });

    /// <summary>A clock that moves only when a test moves it, in microseconds.</summary>
    private sealed class ManualClock : TimeProvider
    {
        public long Now { get; set; }

        public override long TimestampFrequency => 1_000_000;

        public override long GetTimestamp() => Now;
    }
}
