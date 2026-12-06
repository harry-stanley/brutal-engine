using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Systems;
using BrutalEngine.World.Transforms;
using Xunit;

namespace BrutalEngine.World.Tests.Transforms;

/// <summary>
/// The world's <see cref="TransformSystem"/> in <see cref="ScheduleLabel.PostUpdate"/>: pinned last behind its sync
/// point, so what earlier systems spawn through their buffers is written in the same frame (docs/design/world.md,
/// section 8, "Ordering: pinned last in <c>PostUpdate</c>").
/// </summary>
public sealed partial class TransformSystemTests
{
    [Fact]
    public void PinnedLast_WithNamedSyncPoint()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule post = world.Schedules[ScheduleLabel.PostUpdate];

            // A writer of WorldTransform2D would conflict with the system if nothing ordered them.
            post.Add(new TestSystem(builder => builder.Writes<WorldTransform2D>()), Options("Writer"));
            post.AddSyncPoint(Options("Sync"));
            post.Add(new TestSystem(), Options("Late") with { After = ["Writer"] });
            string[] expected = ["Writer", "Sync", "Late", Schedule.TransformSyncPointName, TransformSystem.SystemName];

            ScheduleReport report = post.Build();

            Assert.Equal(expected, report.Order);
            Assert.Empty(report.UnorderedConflicts);
            Assert.Equal(expected.Length, post.SystemCount);

            world.RunSchedule(ScheduleLabel.PostUpdate, TimeSpan.Zero);
            var timings = new SystemTiming[post.SystemCount];
            Assert.Equal(expected.Length, post.GetTimings(timings));
            Assert.Equal(expected, Array.ConvertAll(timings, timing => timing.Name));

            // Its name is taken in PostUpdate, and only there is anything installed.
            ArgumentException duplicate = Assert.Throws<ArgumentException>(() => post.Add(new TestSystem(), Options(TransformSystem.SystemName)));
            Assert.Contains("already has a system or sync point named 'TransformSystem'", duplicate.Message, StringComparison.Ordinal);
            Assert.Equal(0, world.Schedules[ScheduleLabel.Update].SystemCount);
            Assert.Equal(0, world.Schedules[ScheduleLabel.FixedUpdate].SystemCount);
            Assert.Equal(0, world.Schedules.Create(new ScheduleLabel("Custom")).SystemCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(TransformSystem.SystemName, false)]
    [InlineData(TransformSystem.SystemName, true)]
    [InlineData(Schedule.TransformSyncPointName, false)]
    [InlineData(Schedule.TransformSyncPointName, true)]
    public void OrderedAfter_Throws(string pinned, bool syncPoint)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule post = world.Schedules[ScheduleLabel.PostUpdate];
            TestSystem good = new();
            TestSystem bad = new();
            post.Add(good, Options("Good"));

            // The pinned name follows a valid one, in an entry added after a valid entry.
            SystemOptions options = Options("Bad") with { After = ["Good", pinned] };
            if (syncPoint)
            {
                post.AddSyncPoint(options);
            }
            else
            {
                post.Add(bad, options);
            }

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => post.Build());

            Assert.Contains($"'Bad' is ordered After '{pinned}'", exception.Message, StringComparison.Ordinal);
            Assert.Contains("TransformSystem runs last in PostUpdate", exception.Message, StringComparison.Ordinal);
            Assert.Equal(0, good.ConfigureCount);
            Assert.Equal(0, bad.ConfigureCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OrderedAfter_InAnotherSchedule_FollowsTheOrdinaryRules()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule fixedUpdate = world.Schedules[ScheduleLabel.FixedUpdate];
            fixedUpdate.Add(new TestSystem(), Options("After") with { After = [TransformSystem.SystemName] });
            fixedUpdate.Add(new TransformSystem(), Options(TransformSystem.SystemName));

            Assert.Equal([TransformSystem.SystemName, "After"], fixedUpdate.Build().Order);

            // That instance propagates in its own schedule.
            LocalTransform2D local = Local(2f, 3f, 0.5f, 2f, 1f);
            Entity root = world.Spawn(local, World(Sentinel));
            world.RunSchedule(ScheduleLabel.FixedUpdate, TimeSpan.Zero);
            Assert.Equal(local.ToMatrix(), WorldOf(world, root));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SpawnedInPostUpdate_WrittenSameFrame()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            LocalTransform2D a = Local(3f, -2f, 0.5f, 2f, 1f);
            LocalTransform2D b = Local(-1f, 4f, 1.25f, 1f, 3f);
            Entity parent = Entity.Null;
            Entity child = Entity.Null;
            world.Schedules[ScheduleLabel.PostUpdate].Add(
                new TestSystem(run: (in SystemContext context) =>
                {
                    if (context.IsFirstRun)
                    {
                        parent = context.Commands.Spawn(a, World(Sentinel));
                        child = context.Commands.Spawn(b, World(Sentinel));
                        context.Commands.SetParent(child, parent);
                    }
                }),
                Options("Spawner"));

            world.RunSchedule(ScheduleLabel.PostUpdate, TimeSpan.Zero);

            Assert.Equal(a.ToMatrix(), WorldOf(world, parent));
            Assert.Equal(b.ToMatrix() * a.ToMatrix(), WorldOf(world, child));
        }

        tracking.ThrowIfLeaks();
    }
}
