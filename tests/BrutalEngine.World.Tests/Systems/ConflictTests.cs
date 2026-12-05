using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// Unordered conflicts (docs/design/world.md, section 7, "Access and conflicts"): which access pairs conflict, which
/// orderings remove a conflict, and how the report lists them.
/// </summary>
public sealed class ConflictTests
{
    private const string Pos = "Position";
    private const string Excl = "exclusive";
    private const string NoConflict = "";

    /// <summary>
    /// Systems <c>First</c> and <c>Second</c>, added in that order, each with one declaration on <see cref="Position"/>
    /// (<c>Reads</c>, <c>Writes</c> or a <c>Q:</c> query term), <c>Exclusive</c> or <c>None</c>; the ordering between
    /// them; and the expected conflict: on Position, exclusive, or none.
    /// </summary>
    [Theory]
    [InlineData("Reads", "Writes", "none", Pos)]
    [InlineData("Writes", "Reads", "none", Pos)]
    [InlineData("Writes", "Writes", "none", Pos)]
    [InlineData("Reads", "Reads", "none", NoConflict)]
    [InlineData("Q:Write", "Q:Read", "none", Pos)]
    [InlineData("Q:Write", "Q:OptionalRead", "none", Pos)]
    [InlineData("Q:OptionalWrite", "Q:Read", "none", Pos)]
    [InlineData("Q:OptionalWrite", "Q:OptionalRead", "none", Pos)]
    [InlineData("Q:Write", "Q:Changed", "none", Pos)]
    [InlineData("Q:Added", "Q:Write", "none", Pos)]
    [InlineData("Q:Read", "Q:Changed", "none", NoConflict)]
    [InlineData("Q:Write", "Q:With", "none", NoConflict)]
    [InlineData("Q:Without", "Q:Write", "none", NoConflict)]
    [InlineData("Writes", "Q:With", "none", NoConflict)]
    [InlineData("Q:Write", "Writes", "none", Pos)]
    [InlineData("None", "None", "none", NoConflict)]
    [InlineData("Exclusive", "None", "none", Excl)]
    [InlineData("None", "Exclusive", "none", Excl)]
    [InlineData("Exclusive", "Exclusive", "none", Excl)]
    [InlineData("Writes", "Writes", "after", NoConflict)]
    [InlineData("Writes", "Writes", "before", NoConflict)]
    [InlineData("Writes", "Writes", "reverse", NoConflict)]
    [InlineData("Writes", "Writes", "via-sync", NoConflict)]
    [InlineData("Writes", "Writes", "unrelated-sync", Pos)]
    [InlineData("Exclusive", "None", "after", NoConflict)]
    [InlineData("None", "Exclusive", "via-sync", NoConflict)]
    public void Table(string first, string second, string ordering, string expected)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            (string[] firstAfter, string[] firstBefore, string[] secondAfter) = ordering switch
            {
                "after" => ([], [], ["First"]),
                "before" => ([], ["Second"], []),
                "reverse" => (["Second"], [], []),
                "via-sync" => ([], [], ["Sync"]),
                _ => (Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()),
            };
            schedule.Add(new TestSystem(b => Declare(b, first)), Options("First", firstAfter, firstBefore));
            if (ordering is "via-sync" or "unrelated-sync")
            {
                schedule.AddSyncPoint(Options("Sync", after: ordering == "via-sync" ? ["First"] : []));
            }

            schedule.Add(new TestSystem(b => Declare(b, second)), Options("Second", secondAfter));

            ScheduleReport report = schedule.Build();

            string runsFirst = ordering == "reverse" ? "Second" : "First";
            Assert.Equal(runsFirst, report.Order[0]);
            if (expected == NoConflict)
            {
                Assert.Empty(report.UnorderedConflicts);
            }
            else
            {
                string component = expected == Excl ? SystemConflict.ExclusiveAccess : typeof(Position).FullName!;
                Assert.Equal([new SystemConflict("First", "Second", component)], report.UnorderedConflicts);
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Conflicts_SeveralComponents_OnePerComponentInIdOrder()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            _ = world.Components.Register<Position>();
            _ = world.Components.Register<Payload>();
            _ = world.Components.Register<Health>();
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(b => b.Writes<Health>().Reads<Payload>().Writes<Position>()), Options("A"));
            schedule.Add(new TestSystem(b => b.Query().Read<Health>().Read<Position>().Read<Payload>()), Options("B"));

            ScheduleReport report = schedule.Build();

            Assert.Equal(
                [
                    new SystemConflict("A", "B", typeof(Position).FullName!),
                    new SystemConflict("A", "B", typeof(Health).FullName!),
                ],
                report.UnorderedConflicts);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Conflicts_PairsFollowRunOrder()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(b => b.Writes<Position>()), Options("A"));
            schedule.Add(new TestSystem(b => b.Writes<Position>()), Options("B"));
            schedule.Add(new TestSystem(b => b.Writes<Position>()), Options("C", before: ["A"]));

            ScheduleReport report = schedule.Build();

            // Run order B, C, A: C -> A is ordered, and A is second in its pair with B although it was added first.
            Assert.Equal(["B", "C", "A"], report.Order);
            string position = typeof(Position).FullName!;
            Assert.Equal([new SystemConflict("B", "C", position), new SystemConflict("B", "A", position)], report.UnorderedConflicts);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Conflicts_ExclusivePairWithSharedComponents_ReportedOnce()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.Add(new TestSystem(b => b.Writes<Position>().Writes<Health>()), Options("A"));
            schedule.Add(new TestSystem(b => b.Writes<Position>().Writes<Health>().Exclusive()), Options("B"));

            ScheduleReport report = schedule.Build();

            Assert.Equal([new SystemConflict("A", "B", SystemConflict.ExclusiveAccess)], report.UnorderedConflicts);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Conflicts_SyncPoints_NeverConflict()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            schedule.AddSyncPoint(Options("S1"));
            schedule.Add(new TestSystem(b => b.Exclusive()), Options("A"));
            schedule.AddSyncPoint(Options("S2"));

            ScheduleReport report = schedule.Build();

            Assert.Equal(["S1", "A", "S2"], report.Order);
            Assert.Empty(report.UnorderedConflicts);
        }

        tracking.ThrowIfLeaks();
    }

    private static void Declare(SystemBuilder builder, string declaration)
    {
        switch (declaration)
        {
            case "None":
                break;
            case "Exclusive":
                _ = builder.Exclusive();
                break;
            case "Reads":
                _ = builder.Reads<Position>();
                break;
            case "Writes":
                _ = builder.Writes<Position>();
                break;
            default:
                AddTerm(builder.Query(), declaration);
                break;
        }
    }

    private static void AddTerm(QueryBuilder query, string term) => _ = term switch
    {
        "Q:Read" => query.Read<Position>(),
        "Q:Write" => query.Write<Position>(),
        "Q:With" => query.With<Position>(),
        "Q:Without" => query.Without<Position>(),
        "Q:OptionalRead" => query.OptionalRead<Position>(),
        "Q:OptionalWrite" => query.OptionalWrite<Position>(),
        "Q:Changed" => query.Changed<Position>(),
        "Q:Added" => query.Added<Position>(),
        _ => throw new ArgumentOutOfRangeException(nameof(term), term, "Not a declaration."),
    };
}
