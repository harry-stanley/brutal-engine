using System;
using System.Collections.Generic;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// The schedule binds each system's <see cref="ISystem.Run"/> when it configures the system and runs that binding
/// (docs/design/world.md, section 7, "Running a system"): every entry runs its own system object, once per schedule
/// run, in build order, after a rebuild, for a system added later and for a system configured again after its
/// Configure threw.
/// </summary>
public sealed class ScheduleRunBindingTests
{
    [Fact]
    public void Run_SeveralRuns_EachSystemRunsItsOwnObjectOncePerRunInOrder()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<string> log = [];

            // Three objects of one type, inserted out of build order: a binding to the wrong object or entry shows as
            // a wrong name in the log, a missed or repeated run as a wrong count.
            TestSystem c = new(run: (in SystemContext _) => log.Add("C"));
            TestSystem a = new(run: (in SystemContext _) => log.Add("A"));
            TestSystem b = new(run: (in SystemContext _) => log.Add("B"));
            schedule.Add(c, Options("C", after: ["B"]));
            schedule.Add(a, Options("A"));
            schedule.Add(b, Options("B", after: ["A"]));

            for (int run = 0; run < 3; run++)
            {
                schedule.Run(TimeSpan.Zero);
            }

            Assert.Equal(["A", "B", "C", "A", "B", "C", "A", "B", "C"], log);
            Assert.Equal([3, 3, 3], [a.RunCount, b.RunCount, c.RunCount]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_OneObjectUnderTwoNames_RunsOncePerEntryWithEachEntrysBuffer()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<CommandBuffer> buffers = [];
            TestSystem shared = new(run: (in SystemContext context) => buffers.Add(context.Commands));
            schedule.Add(shared, Options("First"));
            schedule.Add(shared, Options("Second", after: ["First"]));

            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);

            Assert.Equal(4, shared.RunCount);
            Assert.Equal(2, shared.ConfigureCount);
            Assert.Equal(4, buffers.Count);
            Assert.NotSame(buffers[0], buffers[1]);
            Assert.Same(buffers[0], buffers[2]);
            Assert.Same(buffers[1], buffers[3]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_AfterRebuild_RunsEachSystemOnceWithoutConfiguringItAgain()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<string> log = [];
            TestSystem a = new(run: (in SystemContext _) => log.Add("A"));
            TestSystem b = new(run: (in SystemContext _) => log.Add("B"));
            schedule.Add(a, Options("A"));
            schedule.Add(b, Options("B", after: ["A"]));
            schedule.Run(TimeSpan.Zero);

            _ = schedule.Build();
            schedule.Run(TimeSpan.Zero);
            _ = schedule.Build();
            _ = schedule.Build();
            schedule.Run(TimeSpan.Zero);

            Assert.Equal(["A", "B", "A", "B", "A", "B"], log);
            Assert.Equal([3, 3], [a.RunCount, b.RunCount]);
            Assert.Equal([1, 1], [a.ConfigureCount, b.ConfigureCount]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_SystemAddedAfterRuns_RunsInItsPlaceFromTheNextRun()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<string> log = [];
            TestSystem a = new(run: (in SystemContext _) => log.Add("A"));
            TestSystem b = new(run: (in SystemContext _) => log.Add("B"));
            TestSystem later = new(run: (in SystemContext _) => log.Add("Later"));
            schedule.Add(a, Options("A"));
            schedule.Add(b, Options("B", after: ["A"]));
            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);

            // Ordered between the two systems configured before it, so it isn't simply appended to the run order.
            schedule.Add(later, Options("Later", after: ["A"], before: ["B"]));
            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);

            Assert.Equal(["A", "B", "A", "B", "A", "Later", "B", "A", "Later", "B"], log);
            Assert.Equal([4, 2, 4], [a.RunCount, later.RunCount, b.RunCount]);
            Assert.Equal([1, 1, 1], [a.ConfigureCount, later.ConfigureCount, b.ConfigureCount]);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_ConfigureThrewOnce_RunsOncePerRunAfterTheNextBuildConfiguresIt()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<string> log = [];
            bool fail = true;
            TestSystem a = new(run: (in SystemContext _) => log.Add("A"));
            TestSystem flaky = new(
                configure: _ =>
                {
                    if (fail)
                    {
                        fail = false;
                        throw new InvalidOperationException("configure failed");
                    }
                },
                run: (in SystemContext _) => log.Add("Flaky"));
            schedule.Add(a, Options("A"));
            schedule.Add(flaky, Options("Flaky", after: ["A"]));

            _ = Assert.Throws<InvalidOperationException>(() => schedule.Run(TimeSpan.Zero));
            schedule.Run(TimeSpan.Zero);
            schedule.Run(TimeSpan.Zero);

            Assert.Equal(["A", "Flaky", "A", "Flaky"], log);
            Assert.Equal([2, 2], [a.RunCount, flaky.RunCount]);
            Assert.Equal([1, 2], [a.ConfigureCount, flaky.ConfigureCount]);
        }

        tracking.ThrowIfLeaks();
    }
}
