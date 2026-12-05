using System;
using System.Collections.Generic;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// Schedule ordering (docs/design/world.md, section 7, "Ordering"): constraints with insertion-order ties, sync points,
/// unknown names, duplicates, cycles and the reserved sync-point name.
/// </summary>
public sealed class ScheduleOrderingTests
{
    [Fact]
    public void Constraints_TiesByInsertion()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(), Options("A"));
            schedule.Add(new TestSystem(), Options("B", after: ["C"]));
            schedule.Add(new TestSystem(), Options("C"));
            schedule.Add(new TestSystem(), Options("D", before: ["A"]));
            schedule.Add(new TestSystem(), Options("E"));

            ScheduleReport report = schedule.Build();

            // C, D and E are free at first; C is the earliest added. That frees B, the earliest left; then D, which
            // frees A, added before E.
            Assert.Equal(["C", "B", "D", "A", "E"], report.Order);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void NoConstraints_KeepsInsertionOrder()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(), Options("Z"));
            schedule.AddSyncPoint(Options("M"));
            schedule.Add(new TestSystem(), Options("A"));

            Assert.Equal(["Z", "M", "A"], schedule.Build().Order);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SyncPoints_AreOrderedLikeSystems()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(), Options("Late", after: ["Sync"]));
            schedule.AddSyncPoint(Options("Sync", after: ["Early"]));
            schedule.Add(new TestSystem(), Options("Early"));

            Assert.Equal(["Early", "Sync", "Late"], schedule.Build().Order);
            Assert.Equal(3, schedule.SystemCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Unknown_Duplicate_Cycle_Throw()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            // Unknown: thrown by Build, which has no parameter to name.
            Schedule unknown = new(world, ScheduleLabel.Update);
            TestSystem system = new();
            unknown.Add(system, Options("A", after: ["Missing"]));
            ArgumentException unknownError = Assert.Throws<ArgumentException>(unknown.Build);
            Assert.Contains("'A' is ordered After 'Missing'", unknownError.Message, StringComparison.Ordinal);
            Assert.Null(unknownError.ParamName);
            Assert.Equal(0, system.ConfigureCount);

            // Duplicate: thrown by Add, for a system or a sync point, and nothing is added.
            Schedule duplicate = new(world, ScheduleLabel.Update);
            duplicate.Add(new TestSystem(), Options("A"));
            ArgumentException systemError = Assert.Throws<ArgumentException>(() => duplicate.Add(new TestSystem(), Options("A")));
            ArgumentException syncError = Assert.Throws<ArgumentException>(() => duplicate.AddSyncPoint(Options("A")));
            Assert.Contains("already has a system or sync point named 'A'", systemError.Message, StringComparison.Ordinal);
            Assert.Contains("already has a system or sync point named 'A'", syncError.Message, StringComparison.Ordinal);
            Assert.Equal("options", systemError.ParamName);
            Assert.Equal("options", syncError.ParamName);
            Assert.Equal(1, duplicate.SystemCount);

            // Cycle: thrown by Build before any system is configured, listing the cycle in constraint order.
            Schedule cycle = new(world, ScheduleLabel.Update);
            TestSystem first = new();
            cycle.Add(first, Options("A", after: ["B"]));
            cycle.Add(new TestSystem(), Options("B", after: ["C"]));
            cycle.AddSyncPoint(Options("C", after: ["A"]));
            InvalidOperationException cycleError = Assert.Throws<InvalidOperationException>(cycle.Build);
            Assert.Contains("cycle: A -> C -> B -> A.", cycleError.Message, StringComparison.Ordinal);
            Assert.Equal(0, first.ConfigureCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Build_UnknownBeforeName_Throws()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.AddSyncPoint(Options("S", before: ["Missing"]));

            ArgumentException exception = Assert.Throws<ArgumentException>(schedule.Build);

            Assert.Contains("'S' is ordered Before 'Missing', which isn't a system or sync point", exception.Message, StringComparison.Ordinal);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Build_NamesCompareOrdinally()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(), Options("a"));
            schedule.Add(new TestSystem(), Options("A", before: ["b"]));
            schedule.Add(new TestSystem(), Options("B"));

            Assert.Contains("'A' is ordered Before 'b'", Assert.Throws<ArgumentException>(schedule.Build).Message, StringComparison.Ordinal);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("A", "A", "cycle: A -> A.")]
    [InlineData("B", "A", "cycle: A -> B -> A.")]
    public void Build_CycleAfterAPlacedEntry_ListsOnlyTheCycle(string firstBefore, string secondBefore, string expected)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(), Options("X"));
            schedule.Add(new TestSystem(), Options("A", before: [firstBefore]));
            schedule.Add(new TestSystem(), Options("B", before: [secondBefore]));

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(schedule.Build);

            Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("X", exception.Message, StringComparison.Ordinal);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReservedName_Throws(bool syncPoint)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.PostUpdate);
            SystemOptions options = Options("TransformSystem.SyncPoint");

            ArgumentException exception = syncPoint
                ? Assert.Throws<ArgumentException>(() => schedule.AddSyncPoint(options))
                : Assert.Throws<ArgumentException>(() => schedule.Add(new TestSystem(), options));

            Assert.Equal("TransformSystem.SyncPoint", Schedule.TransformSyncPointName);
            Assert.Contains("'TransformSystem.SyncPoint' is reserved", exception.Message, StringComparison.Ordinal);
            Assert.Equal("options", exception.ParamName);
            Assert.Equal(0, schedule.SystemCount);

            // Only the exact name is reserved.
            schedule.AddSyncPoint(Options("transformsystem.syncpoint"));
            Assert.Equal(1, schedule.SystemCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Build_CycleReachedThroughAnEarlierEntry_ListsOnlyTheCycle()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            // The walk that finds the cycle starts at D, the earliest unplaced entry, which only leads into the cycle.
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(), Options("D", after: ["A"]));
            schedule.Add(new TestSystem(), Options("A", after: ["B"]));
            schedule.Add(new TestSystem(), Options("B", after: ["A"]));

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(schedule.Build);

            Assert.Equal(
                "The schedule's order constraints form a cycle: A -> B -> A. Remove one of its After or Before constraints.",
                exception.Message);
            Assert.DoesNotContain("D", exception.Message, StringComparison.Ordinal);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("B", "A")]
    [InlineData("B,B", "")]
    public void Build_RedundantConstraints_OrderOnce(string after, string before)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            // The same constraint twice: once from each side, or twice in one list.
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(), Options("A", after: after.Split(',')));
            schedule.Add(new TestSystem(), Options("B", before: before.Length == 0 ? [] : [before]));
            schedule.Add(new TestSystem(), Options("C"));

            Assert.Equal(["B", "A", "C"], schedule.Build().Order);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Add_CopiesTheConstraintLists()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            List<string> after = ["B"];
            schedule.Add(new TestSystem(), Options("A", after: after));
            schedule.Add(new TestSystem(), Options("B"));

            after[0] = "Missing";

            Assert.Equal(["B", "A"], schedule.Build().Order);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Build_EmptySchedule_ReportsNothing()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.FixedUpdate);

            ScheduleReport report = schedule.Build();

            Assert.Empty(report.Order);
            Assert.Empty(report.UnorderedConflicts);
            Assert.Equal(ScheduleLabel.FixedUpdate, schedule.Label);
            Assert.Equal(0, schedule.SystemCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Build_SameAdditions_SameReport()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld first = SystemTestSupport.NewWorld(tracking))
        using (EcsWorld second = SystemTestSupport.NewWorld(tracking))
        {
            Schedule one = Populate(first);
            Schedule two = Populate(second);

            ScheduleReport report = one.Build();

            Assert.Equal(report.Order, two.Build().Order);
            Assert.Equal(report.UnorderedConflicts, two.Build().UnorderedConflicts);
            Assert.Equal(report.Order, one.Build().Order);
            Assert.Equal(report.UnorderedConflicts, one.Build().UnorderedConflicts);
            // B -> S -> D is a path, and so is C -> A; every other pair of systems is unordered.
            Assert.Equal(["B", "C", "A", "S", "D"], report.Order);
            Assert.Equal(
                [
                    new SystemConflict("B", "C", typeof(Health).FullName!),
                    new SystemConflict("B", "A", typeof(Position).FullName!),
                    new SystemConflict("C", "D", SystemConflict.ExclusiveAccess),
                    new SystemConflict("A", "D", SystemConflict.ExclusiveAccess),
                ],
                report.UnorderedConflicts);
        }

        tracking.ThrowIfLeaks();

        static Schedule Populate(EcsWorld world)
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(b => b.Writes<Position>()), Options("A"));
            schedule.Add(new TestSystem(b => b.Reads<Position>().Writes<Health>()), Options("B"));
            schedule.Add(new TestSystem(b => b.Query().Read<Health>()), Options("C", before: ["A"]));
            schedule.AddSyncPoint(Options("S", after: ["B"]));
            schedule.Add(new TestSystem(b => b.Exclusive()), Options("D", after: ["S"]));
            return schedule;
        }
    }

    internal static SystemOptions Options(string name, IReadOnlyList<string>? after = null, IReadOnlyList<string>? before = null) =>
        new() { Name = name, After = after ?? [], Before = before ?? [] };
}
