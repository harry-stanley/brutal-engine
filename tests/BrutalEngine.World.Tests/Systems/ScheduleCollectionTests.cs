using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// The world's schedules (docs/design/world.md, section 7): the three built-in ones, creating and looking up others,
/// <see cref="EcsWorld.RunSchedule"/>, and the owner-thread and disposal checks.
/// </summary>
public sealed class ScheduleCollectionTests
{
    /// <summary>The members with the owner-thread and disposal checks, by the name their exception gives.</summary>
    public static TheoryData<string> Members => new()
    {
        "EcsWorld.Schedules", "EcsWorld.RunSchedule", "ScheduleCollection.this[]", "ScheduleCollection.Create", "ScheduleCollection.TryGet",
    };

    [Fact]
    public void Defaults_AndMisuse()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            ScheduleCollection schedules = world.Schedules;
            ScheduleLabel custom = new("Custom");

            // The three built-in schedules, each under its own label: FixedUpdate and Update empty, PostUpdate holding
            // only the transform system behind its sync point.
            foreach (ScheduleLabel label in new[] { ScheduleLabel.FixedUpdate, ScheduleLabel.Update, ScheduleLabel.PostUpdate })
            {
                Assert.Equal(label, schedules[label].Label);
                Assert.Equal(label == ScheduleLabel.PostUpdate ? 2 : 0, schedules[label].SystemCount);
                Assert.True(schedules.TryGet(label, out Schedule? found));
                Assert.Same(schedules[label], found);
            }

            Assert.Equal(["TransformSystem.SyncPoint", "TransformSystem"], schedules[ScheduleLabel.PostUpdate].Build().Order);

            Assert.False(schedules.TryGet(custom, out Schedule? missing));
            Assert.Null(missing);
            ArgumentException absent = Assert.Throws<ArgumentException>(() => schedules[custom]);
            ArgumentException runAbsent = Assert.Throws<ArgumentException>(() => world.RunSchedule(custom, TimeSpan.Zero));
            ArgumentException existing = Assert.Throws<ArgumentException>(() => schedules.Create(ScheduleLabel.Update));

            Schedule created = schedules.Create(custom);
            ArgumentException again = Assert.Throws<ArgumentException>(() => schedules.Create(custom));

            Assert.Equal("label", absent.ParamName);
            Assert.Contains("no schedule labelled 'Custom'", absent.Message, StringComparison.Ordinal);
            Assert.Equal("label", runAbsent.ParamName);
            Assert.Contains("no schedule labelled 'Custom'", runAbsent.Message, StringComparison.Ordinal);
            Assert.Equal("label", existing.ParamName);
            Assert.Contains("already has a schedule labelled 'Update'", existing.Message, StringComparison.Ordinal);
            Assert.Contains("already has a schedule labelled 'Custom'", again.Message, StringComparison.Ordinal);
            Assert.Equal(custom, created.Label);
            Assert.Same(created, schedules[custom]);
            Assert.Same(schedules, world.Schedules);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Create_DefaultLabel_ThrowsAndCreatesNothing()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => world.Schedules.Create(default));

            Assert.Equal("label", exception.ParamName);
            Assert.Contains("default(ScheduleLabel) has no name", exception.Message, StringComparison.Ordinal);
            Assert.False(world.Schedules.TryGet(default, out _));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void RunSchedule_RunsTheLabelledSchedule()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            List<(string, TimeSpan)> runs = [];
            foreach (ScheduleLabel label in new[] { ScheduleLabel.FixedUpdate, ScheduleLabel.Update, ScheduleLabel.PostUpdate })
            {
                string name = label.Name;
                world.Schedules[label].Add(new TestSystem(run: (in SystemContext c) => runs.Add((name, c.Delta))), Options("S"));
            }

            world.RunSchedule(ScheduleLabel.Update, TimeSpan.FromMilliseconds(16));
            world.RunSchedule(ScheduleLabel.PostUpdate, TimeSpan.FromMilliseconds(8));

            Assert.Equal([("Update", TimeSpan.FromMilliseconds(16)), ("PostUpdate", TimeSpan.FromMilliseconds(8))], runs);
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
            ScheduleCollection schedules = world.Schedules;
            TestSystem system = new();
            schedules[ScheduleLabel.Update].Add(system, Options("A"));

            Exception? failure = EntityTestSupport.RunOnOtherThread(() => Call(world, schedules, member));

            Assert.Equal(member, Assert.IsType<WrongThreadException>(failure).ApiName);
            Assert.Equal(0, system.RunCount);
            Assert.False(schedules.TryGet(new ScheduleLabel("Custom"), out _));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Member_WorldDisposed_Throws(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        EcsWorld world = SystemTestSupport.NewWorld(tracking);
        ScheduleCollection schedules = world.Schedules;
        world.Dispose();

        ObjectDisposedException exception = Assert.Throws<ObjectDisposedException>(() => Call(world, schedules, member));

        Assert.Equal(typeof(EcsWorld).FullName, exception.ObjectName);
        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Dispose_FreesTheSchedulesBuffers()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        EcsWorld world = SystemTestSupport.NewWorld(tracking);
        world.Schedules[ScheduleLabel.Update].Add(new TestSystem(run: (in SystemContext c) => _ = c.Commands.Spawn()), Options("A"));
        world.Schedules.Create(new ScheduleLabel("Custom")).Add(new TestSystem(), Options("B"));
        _ = world.Schedules[new ScheduleLabel("Custom")].Build();
        world.RunSchedule(ScheduleLabel.Update, TimeSpan.Zero);

        world.Dispose();

        tracking.ThrowIfLeaks();
    }

    private static void Call(EcsWorld world, ScheduleCollection schedules, string member)
    {
        switch (member)
        {
            case "EcsWorld.Schedules":
                _ = world.Schedules;
                break;
            case "EcsWorld.RunSchedule":
                world.RunSchedule(ScheduleLabel.Update, TimeSpan.Zero);
                break;
            case "ScheduleCollection.this[]":
                _ = schedules[ScheduleLabel.Update];
                break;
            case "ScheduleCollection.Create":
                _ = schedules.Create(new ScheduleLabel("Custom"));
                break;
            case "ScheduleCollection.TryGet":
                _ = schedules.TryGet(ScheduleLabel.Update, out _);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a member.");
        }
    }
}
