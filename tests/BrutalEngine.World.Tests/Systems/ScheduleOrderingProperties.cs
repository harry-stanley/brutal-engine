using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using CsCheck;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// Random acyclic constraint graphs against the ordering rules (docs/design/world.md, section 7, "Ordering"), checked
/// by a model written from the rules rather than the code.
/// </summary>
public sealed class ScheduleOrderingProperties
{
    private const int MaxEntries = 12;

    [Fact]
    public void OrderRespectsConstraints()
    {
        // Per entry: a rank (edges only run from a lower (rank, index) to a higher one, so the graph is acyclic, but
        // in any direction relative to insertion), whether it is a sync point, and per ordered pair an edge code
        // (0 or 1: none, 2: After, 3: Before).
        Gen<(int, int[], bool[], int[])> genGraph = Gen.Int[1, MaxEntries].SelectMany(n => Gen.Select(Gen.Const(n), Gen.Int[0, 4].Array[n], Gen.Bool.Array[n], Gen.Int[0, 3].Array[n * n]));
        genGraph.Sample((n, ranks, syncPoints, edges) => Check(n, ranks, syncPoints, edges), iter: 300, threads: 1);
    }

    private static void Check(int n, int[] ranks, bool[] syncPoints, int[] edges)
    {
        // successors[u, v]: a constraint u -> v.
        bool[,] successors = new bool[n, n];
        var after = new List<string>[n];
        var before = new List<string>[n];
        for (int i = 0; i < n; i++)
        {
            after[i] = [];
            before[i] = [];
        }

        for (int u = 0; u < n; u++)
        {
            for (int v = 0; v < n; v++)
            {
                bool lower = ranks[u] < ranks[v] || (ranks[u] == ranks[v] && u < v);
                if (lower && edges[(u * n) + v] >= 2)
                {
                    successors[u, v] = true;
                    if (edges[(u * n) + v] == 2)
                    {
                        after[v].Add(Name(u));
                    }
                    else
                    {
                        before[u].Add(Name(v));
                    }
                }
            }
        }

        ScheduleReport report = Build(n, syncPoints, after, before);
        ScheduleReport again = Build(n, syncPoints, after, before);

        Assert.Equal(ExpectedOrder(n, successors), report.Order);
        Assert.Equal(report.Order, again.Order);
        Assert.Equal(report.UnorderedConflicts, again.UnorderedConflicts);
    }

    private static ScheduleReport Build(int n, bool[] syncPoints, List<string>[] after, List<string>[] before)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        ScheduleReport report;
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Schedule schedule = new(world, ScheduleLabel.Update);
            for (int i = 0; i < n; i++)
            {
                SystemOptions options = Options(Name(i), after[i], before[i]);
                if (syncPoints[i])
                {
                    schedule.AddSyncPoint(options);
                }
                else
                {
                    schedule.Add(new TestSystem(b => b.Writes<Position>()), options);
                }
            }

            report = schedule.Build();
        }

        tracking.ThrowIfLeaks();
        return report;
    }

    // The rule: each position takes the earliest added entry whose predecessors are all placed.
    private static List<string> ExpectedOrder(int n, bool[,] successors)
    {
        List<string> order = [];
        bool[] placed = new bool[n];
        for (int position = 0; position < n; position++)
        {
            for (int candidate = 0; candidate < n; candidate++)
            {
                bool ready = !placed[candidate];
                for (int p = 0; p < n && ready; p++)
                {
                    ready = placed[p] || !successors[p, candidate];
                }

                if (ready)
                {
                    placed[candidate] = true;
                    order.Add(Name(candidate));
                    break;
                }
            }
        }

        return order;
    }

    private static string Name(int index) => "S" + index.ToString(CultureInfo.InvariantCulture);

}
