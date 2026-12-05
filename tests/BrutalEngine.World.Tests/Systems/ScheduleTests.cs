using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// Schedule misuse and configuration (docs/design/world.md, sections 7 and 11): option validation, configuring each
/// system once, a throwing or re-entrant <see cref="ISystem.Configure"/>, and the owner-thread and disposal checks.
/// </summary>
public sealed class ScheduleTests
{
    /// <summary>The members with the owner-thread and disposal checks.</summary>
    public static TheoryData<string> Members => new() { "Add", "AddSyncPoint", "Build", "Run" };

    /// <summary>Invalid options: a name, an After list and a Before list, with the message each gives.</summary>
    public static TheoryData<string?, string[]?, string[]?, string> InvalidOptions => new()
    {
        { null, [], [], "Name must not be null, empty or white space" },
        { string.Empty, [], [], "Name must not be null, empty or white space" },
        { " \t", [], [], "Name must not be null, empty or white space" },
        { "A", null, [], "SystemOptions.After of 'A' is null" },
        { "A", [], null, "SystemOptions.Before of 'A' is null" },
        { "A", ["B", null!], [], "SystemOptions.After of 'A' has a null, empty or white-space name at 1" },
        { "A", [], [string.Empty], "SystemOptions.Before of 'A' has a null, empty or white-space name at 0" },
        { "A", [], [" "], "SystemOptions.Before of 'A' has a null, empty or white-space name at 0" },
    };

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void Add_InvalidOptions_ThrowsAndAddsNothing(string? name, string[]? after, string[]? before, string message)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            SystemOptions options = new() { Name = name!, After = after!, Before = before! };

            ArgumentException system = Assert.Throws<ArgumentException>(() => schedule.Add(new TestSystem(), options));
            ArgumentException syncPoint = Assert.Throws<ArgumentException>(() => schedule.AddSyncPoint(options));

            Assert.Contains(message, system.Message, StringComparison.Ordinal);
            Assert.Contains(message, syncPoint.Message, StringComparison.Ordinal);
            Assert.Equal("options", system.ParamName);
            Assert.Equal("options", syncPoint.ParamName);
            Assert.Equal(0, schedule.SystemCount);

            // The rejected name wasn't taken.
            schedule.Add(new TestSystem(), Options("A"));
            Assert.Equal(["A"], schedule.Build().Order);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Add_NullArguments_Throw()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);

            Assert.Equal("system", Assert.Throws<ArgumentNullException>(() => schedule.Add(null!, Options("A"))).ParamName);
            Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => schedule.Add(new TestSystem(), null!)).ParamName);
            Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => schedule.AddSyncPoint(null!)).ParamName);
            Assert.Equal(0, schedule.SystemCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Build_ConfiguresEachAdditionOnce_InInsertionOrder()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<string> configured = [];
            TestSystem shared = new(_ => configured.Add("shared"));
            TestSystem later = new(_ => configured.Add("later"));
            schedule.Add(shared, Options("A", after: ["B"]));
            schedule.Add(shared, Options("B"));

            Assert.Equal(["B", "A"], schedule.Build().Order);
            schedule.Add(later, Options("C"));
            _ = schedule.Build();

            Assert.Equal(["shared", "shared", "later"], configured);
            Assert.Equal(2, shared.ConfigureCount);
            Assert.Equal(1, later.ConfigureCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Build_ConfigureThrows_PropagatesAndRetriesNextBuild()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            InvalidCastException failure = new("configure failed");
            bool fail = true;
            TestSystem good = new(b => b.Writes<Position>());
            TestSystem flaky = new(b =>
            {
                _ = b.Reads<Position>();
                if (fail)
                {
                    throw failure;
                }
            });
            schedule.Add(good, Options("Good"));
            schedule.Add(flaky, Options("Flaky"));
            int slots = world.TickConsumers.Count;

            Assert.Same(failure, Assert.Throws<InvalidCastException>(schedule.Build));
            int afterFailure = world.TickConsumers.Count - slots;
            fail = false;
            ScheduleReport report = schedule.Build();

            Assert.Equal(1, good.ConfigureCount);
            Assert.Equal(2, flaky.ConfigureCount);

            // The failed system's tick slot was released: only Good's is left, until the retry adds Flaky's.
            Assert.Equal(1, afterFailure);
            Assert.Equal(2, world.TickConsumers.Count - slots);
            Assert.Equal([new SystemConflict("Good", "Flaky", typeof(Position).FullName!)], report.UnorderedConflicts);

            // The retried call's builder was completed when Configure returned.
            Assert.Throws<InvalidOperationException>(() => flaky.LastBuilder!.Exclusive());
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Build_BufferAllocationFails_SystemStaysUnconfigured()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = SystemTestSupport.NewWorld(failing))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            TestSystem system = new();
            schedule.Add(system, Options("A"));
            int slots = world.TickConsumers.Count;
            failing.FailNext = true;

            _ = Assert.ThrowsAny<OutOfMemoryException>(schedule.Build);
            Assert.Equal(0, system.ConfigureCount);
            Assert.Equal(slots, world.TickConsumers.Count);

            // The next build (here, the run's) configures the system.
            schedule.Run(TimeSpan.Zero);
            Assert.Equal(1, system.ConfigureCount);
            Assert.Equal(1, system.RunCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Build_ConfigureThrows_LeavesItsBuilderCompleted()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            InvalidCastException failure = new("configure failed");
            SystemBuilder? stored = null;
            schedule.Add(
                new TestSystem(b =>
                {
                    stored = b;
                    throw failure;
                }),
                Options("A"));

            Assert.Same(failure, Assert.Throws<InvalidCastException>(schedule.Build));
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => stored!.Reads<Position>());

            Assert.Contains("SystemBuilder.Reads: the system's Configure has returned or thrown", exception.Message, StringComparison.Ordinal);
            Assert.False(world.Components.TryGetId<Position>(out _));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Member_FromConfigure_Throws(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            Exception? failure = null;
            schedule.Add(new TestSystem(_ => failure = Record(() => Call(schedule, member, "Inner"))), Options("Outer"));

            ScheduleReport report = schedule.Build();

            InvalidOperationException exception = Assert.IsType<InvalidOperationException>(failure);
            Assert.Contains($"Schedule.{member}: the schedule is building", exception.Message, StringComparison.Ordinal);
            Assert.Equal(["Outer"], report.Order);
            Assert.Equal(1, schedule.SystemCount);

            // The schedule is usable again after the build.
            Call(schedule, member, "Inner");
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Member_OtherThread_Throws(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            TestSystem system = new();
            schedule.Add(system, Options("A"));

            Exception? failure = EntityTestSupport.RunOnOtherThread(() => Call(schedule, member, "B"));

            Assert.Equal("Schedule." + member, Assert.IsType<WrongThreadException>(failure).ApiName);
            Assert.Equal(1, schedule.SystemCount);
            Assert.Equal(0, system.ConfigureCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("Add")]
    [InlineData("AddSyncPoint")]
    public void Member_OtherThreadWithNullArguments_ThreadCheckWins(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            Action call = member == "Add" ? () => schedule.Add(null!, null!) : () => schedule.AddSyncPoint(null!);

            Exception? failure = EntityTestSupport.RunOnOtherThread(call);

            Assert.Equal("Schedule." + member, Assert.IsType<WrongThreadException>(failure).ApiName);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Member_WorldDisposed_Throws(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        EcsWorld world = SystemTestSupport.NewWorld(tracking);
        Schedule schedule = new(world, ScheduleLabel.Update);
        world.Dispose();

        ObjectDisposedException exception = Assert.Throws<ObjectDisposedException>(() => Call(schedule, member, "A"));

        Assert.Equal(typeof(EcsWorld).FullName, exception.ObjectName);
        tracking.ThrowIfLeaks();
    }

    private static void Call(Schedule schedule, string member, string name)
    {
        switch (member)
        {
            case "Add":
                schedule.Add(new TestSystem(), Options(name));
                break;
            case "AddSyncPoint":
                schedule.AddSyncPoint(Options(name));
                break;
            case "Build":
                _ = schedule.Build();
                break;
            case "Run":
                schedule.Run(TimeSpan.Zero);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a Schedule member.");
        }
    }

    private static InvalidOperationException? Record(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex;
        }
    }
}
