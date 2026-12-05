using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Hierarchy.HierarchyTestSupport;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary><see cref="EcsWorld.ClearParent"/>, and the depth rule's walk over the child's descendants.</summary>
public sealed partial class HierarchyTests
{
    [Fact]
    public void SetParent_ClearParent_BothSides()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 4);
            (Entity first, Entity second, Entity child, Entity sibling) = (e[0], e[1], e[2], e[3]);
            world.SetParent(child, first);
            world.SetParent(sibling, first);
            world.SetParent(child, second);
            Assert.Equal([sibling], world.GetChildren(first).ToArray());
            Assert.Equal([child], world.GetChildren(second).ToArray());

            world.ClearParent(child);
            Assert.False(world.Has<Parent>(child));
            Assert.True(world.GetChildren(second).IsEmpty);
            Assert.False(world.Has<Children>(second));
            Assert.Equal(first, world.Get<Parent>(sibling).Value);
            Assert.Equal(2, world.Get<Health>(child).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ClearParent_KeepsOrder_LastChildTakesChildren_ChildKeepsItsOwn()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 6);
            Entity parent = e[0];
            for (int i = 1; i <= 4; i++)
            {
                world.SetParent(e[i], parent);
            }

            world.SetParent(e[5], e[3]);

            // A middle, the first and the last child leave; the list shrinks in place, stamping Changed.
            world.AdvanceChangeTick();
            world.ClearParent(e[2]);
            Assert.Equal([e[1], e[3], e[4]], world.GetChildren(parent).ToArray());
            Assert.Equal(world.ChangeTick, Tick<Children>(world, parent, added: false));
            world.ClearParent(e[1]);
            Assert.Equal([e[3], e[4]], world.GetChildren(parent).ToArray());
            world.ClearParent(e[4]);
            Assert.Equal([e[3]], world.GetChildren(parent).ToArray());

            // The last child takes Children with it, and keeps its own child.
            world.ClearParent(e[3]);
            Assert.False(world.Has<Children>(parent));
            Assert.False(world.Has<Parent>(e[3]));
            Assert.Equal([e[5]], world.GetChildren(e[3]).ToArray());
            Assert.Equal(e[3], world.Get<Parent>(e[5]).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ClearParent_WithoutParent_DoesNothing()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 3);

            // Before any hierarchy exists, nothing gets registered.
            int types = world.Components.Count;
            world.ClearParent(e[0]);
            Assert.Equal(types, world.Components.Count);

            // A parent without a parent of its own, next to a parented entity in the same archetype.
            world.SetParent(e[1], e[0]);
            world.SetParent(e[2], e[0]);
            world.AdvanceChangeTick();
            uint changed = Tick<Children>(world, e[0], added: false);
            string before = Snapshot(world, e);
            world.ClearParent(e[0]);
            Assert.Equal(before, Snapshot(world, e));
            Assert.Equal(changed, Tick<Children>(world, e[0], added: false));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ClearParent_ParentDespawned_DropsOnlyTheParent()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 4);
            (Entity parent, Entity child, Entity gone, Entity other) = (e[0], e[1], e[2], e[3]);
            world.SetParent(child, parent);
            world.SetParent(gone, child);
            world.SetParent(other, child);

            // A despawned entry stays in the list a ClearParent shrinks.
            world.Despawn(gone);
            world.ClearParent(other);
            Assert.Equal([gone], world.GetChildren(child).ToArray());

            world.Despawn(parent);
            world.ClearParent(child);
            Assert.False(world.Has<Parent>(child));
            Assert.True(world.Has<Children>(child));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("child's move")]
    [InlineData("previous parent's move")]
    public void ClearParent_OutOfMemory_ChangesNothing(string move)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = NewWorld(failing))
        {
            Entity child = world.Spawn(new Health(1), new Position(1, 1));
            Entity previous = world.Spawn(new Health(2), new Marker());
            world.SetParent(child, previous);
            Entity[] e = [child, previous];

            // Twins make the same changes first, creating every archetype and edge; despawning the twin in the move's
            // target empties it, and trimming empties the pool, so that target's chunk is the one allocation. The
            // previous parent's move comes first, so a missing reservation shows in the child's move only.
            Entity twinChild = world.Spawn(new Health(3), new Position(3, 3));
            Entity twinPrevious = world.Spawn(new Health(4), new Marker());
            world.SetParent(twinChild, twinPrevious);
            world.ClearParent(twinChild);
            world.Despawn(move == "child's move" ? twinChild : twinPrevious);
            world.TrimMemory();
            string before = Snapshot(world, e);

            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => world.ClearParent(child));
            Assert.Equal(before, Snapshot(world, e));
            world.ClearParent(child);
            Assert.False(world.Has<Parent>(child));
            Assert.False(world.Has<Children>(previous));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ClearParent_OutOfMemoryAfterAnEarlierReservation_RemovesItsChunk()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = NewWorld(failing))
        {
            Entity child = world.Spawn(new Health(1), new Position(1, 1));
            Entity previous = world.Spawn(new Health(2), new Marker());
            world.SetParent(child, previous);
            Entity[] e = [child, previous];

            // Twins create both targets and their edges. The child's target is reserved first: emptied after the trim,
            // it takes its chunk back from the pool, and the previous parent's target needs the one allocation.
            Entity twinChild = world.Spawn(new Health(3), new Position(3, 3));
            Entity twinPrevious = world.Spawn(new Health(4), new Marker());
            world.SetParent(twinChild, twinPrevious);
            world.ClearParent(twinChild);
            world.Despawn(twinPrevious);
            world.TrimMemory();
            world.Despawn(twinChild);
            int chunks = world.ChunkCount;
            string before = Snapshot(world, e);

            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => world.ClearParent(child));
            Assert.Equal(before, Snapshot(world, e));
            Assert.Equal(chunks, world.ChunkCount);

            world.ClearParent(child);
            Assert.False(world.Has<Parent>(child));
            Assert.False(world.Has<Children>(previous));
            Assert.Equal(chunks, world.ChunkCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ClearParent_Churn_DoesNotAllocate()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 7);
            _ = ParentAndClear(world, e);
            long allocations = tracking.TotalAllocationCount;

            long before = GC.GetAllocatedBytesForCurrentThread();
            long checksum = 0;
            for (int cycle = 0; cycle < 1000; cycle++)
            {
                checksum += ParentAndClear(world, e);
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal(allocations, tracking.TotalAllocationCount);
            Assert.Equal(1000, checksum);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Depth_Descendants_CountTowardsTheLimit()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking, maxHierarchyDepth: 3))
        {
            Entity[] e = SpawnMany(world, 6);
            world.SetParent(e[1], e[0]);
            world.SetParent(e[2], e[1]);

            // A two-level tree whose leaf lands exactly at depth 3, then one level deeper.
            world.SetParent(e[5], e[4]);
            world.SetParent(e[4], e[1]);
            Assert.Equal([e[2], e[4]], world.GetChildren(e[1]).ToArray());
            Assert.Throws<InvalidOperationException>(() => world.SetParent(e[4], e[2]));
            Assert.Equal(e[1], world.Get<Parent>(e[4]).Value);
        }

        using (EcsWorld world = NewWorld(tracking, maxHierarchyDepth: 1))
        {
            // With a limit of 1, an entity with a child can't become a child.
            Entity[] e = SpawnMany(world, 3);
            world.SetParent(e[2], e[1]);
            Assert.Contains("MaxHierarchyDepth (1)", Assert.Throws<InvalidOperationException>(() => world.SetParent(e[1], e[0])).Message, StringComparison.Ordinal);
            Assert.False(world.Has<Parent>(e[1]));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SubtreeWalk_DeepAndWideTrees_FindTheDeepestBranch()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking, maxHierarchyDepth: 40))
        {
            // A root with 3 shallow children, then a chain of 30 under its last child: the deepest branch comes last.
            Entity[] e = SpawnMany(world, 44);
            Entity root = e[0];
            for (int i = 1; i <= 3; i++)
            {
                world.SetParent(e[i], root);
            }

            for (int i = 4; i <= 33; i++)
            {
                world.SetParent(e[i], e[i - 1]);
            }

            // The tree's height is 31 below the root. A chain e34 to e43 puts e43 at depth 9: under it, the deepest leaf
            // would be at 10 + 31 = 41, one too deep; under e42 it lands exactly at 40.
            for (int i = 35; i <= 43; i++)
            {
                world.SetParent(e[i], e[i - 1]);
            }

            Assert.Contains("MaxHierarchyDepth (40)", Assert.Throws<InvalidOperationException>(() => world.SetParent(root, e[43])).Message, StringComparison.Ordinal);
            Assert.False(world.Has<Parent>(root));
            world.SetParent(root, e[42]);
            Assert.Equal(e[42], world.Get<Parent>(root).Value);

            // 31 frames of 3 ints (a list's start, count and next entry), one per level below the root.
            Assert.True(world.ChildrenSlab.WalkCapacity >= 31 * 3);
        }

        tracking.ThrowIfLeaks();
    }

    // Parents e1-e4 to e0, e5 to e1 and e6 to e5, re-parents e1 (its subtree two levels deep, so the depth walk
    // descends) to e2, reads e2's children and those of the leaf e6, then clears them all, children first. Returns the
    // number of children read: 1.
    private static long ParentAndClear(EcsWorld world, Entity[] e)
    {
        for (int i = 1; i < 5; i++)
        {
            world.SetParent(e[i], e[0]);
        }

        world.SetParent(e[5], e[1]);
        world.SetParent(e[6], e[5]);
        world.SetParent(e[1], e[2]);
        long children = world.GetChildren(e[2]).Length + world.GetChildren(e[6]).Length;
        for (int i = 6; i > 0; i--)
        {
            world.ClearParent(e[i]);
        }

        return children;
    }
}
