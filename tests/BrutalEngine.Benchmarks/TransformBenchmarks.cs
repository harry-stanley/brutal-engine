using System;
using BenchmarkDotNet.Attributes;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;

namespace BrutalEngine.Benchmarks;

/// <summary>
/// Transform propagation (docs/design/world.md, sections 8 and 12): the world's <see cref="TransformSystem"/>, run
/// through the <c>PostUpdate</c> schedule, over flat roots whose local transforms all changed, and over a 10,000-node
/// hierarchy, whose descendants M1 recomputes on every run.
/// </summary>
[MemoryDiagnoser]
public class TransformBenchmarks : WorldBenchmark
{
    /// <summary>The roots in the smaller flat world (the issue's case).</summary>
    public const int SmallRootCount = 10_000;

    /// <summary>The roots in the larger flat world (the design note's case).</summary>
    public const int LargeRootCount = 100_000;

    /// <summary>The hierarchy's roots; each has <see cref="ChildrenPerRoot"/> children with <see cref="GrandchildrenPerChild"/> children each.</summary>
    public const int HierarchyRootCount = 100;

    /// <summary>The children of each hierarchy root.</summary>
    public const int ChildrenPerRoot = 9;

    /// <summary>The children of each child: 100 + 900 + 9,000 = 10,000 nodes.</summary>
    public const int GrandchildrenPerChild = 10;

    private static readonly TimeSpan _delta = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);

    private EcsWorld? _smallRoots;
    private EcsWorld? _largeRoots;
    private EcsWorld? _hierarchy;
    private Query? _smallRootWrites;
    private Query? _largeRootWrites;

    /// <summary>Builds the three worlds and the queries that mark the roots changed.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _smallRoots = CreateRoots(SmallRootCount);
        _largeRoots = CreateRoots(LargeRootCount);
        _smallRootWrites = _smallRoots.Query().Write<LocalTransform2D>().Build();
        _largeRootWrites = _largeRoots.Query().Write<LocalTransform2D>().Build();

        _hierarchy = CreateWorld(HierarchyRootCount * (1 + (ChildrenPerRoot * (1 + GrandchildrenPerChild))));
        for (int r = 0; r < HierarchyRootCount; r++)
        {
            Entity root = Spawn(_hierarchy, r);
            for (int c = 0; c < ChildrenPerRoot; c++)
            {
                Entity child = Spawn(_hierarchy, c);
                _hierarchy.SetParent(child, root);
                for (int g = 0; g < GrandchildrenPerChild; g++)
                {
                    _hierarchy.SetParent(Spawn(_hierarchy, g), child);
                }
            }
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _smallRootWrites?.Dispose();
            _largeRootWrites?.Dispose();
            _smallRoots?.Dispose();
            _largeRoots?.Dispose();
            _hierarchy?.Dispose();
        }
    }

    /// <summary>Marks every root's local transform changed, then propagates 10,000 roots.</summary>
    [Benchmark(Baseline = true)]
    public void PropagateSmallRoots() => Propagate(_smallRoots!, _smallRootWrites!);

    /// <summary>Marks every root's local transform changed, then propagates 100,000 roots.</summary>
    [Benchmark]
    public void PropagateLargeRoots() => Propagate(_largeRoots!, _largeRootWrites!);

    /// <summary>Propagates the 10,000-node hierarchy.</summary>
    [Benchmark]
    public void PropagateHierarchy() => _hierarchy!.RunSchedule(ScheduleLabel.PostUpdate, _delta);

    private static void Propagate(EcsWorld world, Query rootWrites)
    {
        // ChunkView.Write stamps the column's Changed tick whether or not rows are written: a few chunks of work, so
        // the timing is the propagation of every root.
        foreach (ChunkView chunk in rootWrites)
        {
            _ = chunk.Write<LocalTransform2D>();
        }

        world.RunSchedule(ScheduleLabel.PostUpdate, _delta);
    }

    private static Entity Spawn(EcsWorld world, int index)
    {
        LocalTransform2D local = LocalTransform2D.Identity;
        local.Position = new(index, -index);
        local.Rotation = index * 0.01f;
        return world.Spawn(local, default(WorldTransform2D));
    }

    private EcsWorld CreateRoots(int count)
    {
        EcsWorld world = CreateWorld(count);
        for (int i = 0; i < count; i++)
        {
            _ = Spawn(world, i);
        }

        return world;
    }
}
