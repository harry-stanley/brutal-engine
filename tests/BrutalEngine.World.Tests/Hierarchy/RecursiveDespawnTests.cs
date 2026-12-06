using System;
using System.Linq;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Hierarchy.HierarchyTestSupport;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary>
/// Despawning an entity despawns its descendants (docs/design/world.md, section 8, "Recursive despawn"): children
/// before parents, in children order; the entity leaves its parent's list; children cleared first survive; a failure
/// changes nothing; and deep or wide despawns allocate no managed memory.
/// </summary>
public sealed partial class RecursiveDespawnTests
{
    /// <summary>
    /// The ways a despawn is made here: directly, or through a buffer played back record by record. A batched playback
    /// doesn't reach the hierarchy yet.
    /// </summary>
    public static TheoryData<string> Routes => new() { "direct", "record by record" };

    [Theory]
    [MemberData(nameof(Routes))]
    public void Direct_ChildrenBeforeParents(string route)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            // root: [b, a] (inserted out of index order); a: [a2, a1]; a1: [a11]. Children before parents, in children
            // order, frees b, a2, a11, a1, a, root; a survivor spawned before the tree stays.
            Entity survivor = world.Spawn(new Health(-1));
            Entity[] e = SpawnMany(world, 6);
            (Entity root, Entity a, Entity b, Entity a1, Entity a2, Entity a11) = (e[0], e[1], e[2], e[3], e[4], e[5]);
            world.SetParent(b, root);
            world.SetParent(a, root);
            world.SetParent(a2, a);
            world.SetParent(a1, a);
            world.SetParent(a11, a1);

            Despawn(world, root, route);

            Assert.All(e, entity => Assert.False(world.IsAlive(entity)));
            Assert.Equal(1, world.EntityCount);
            Assert.Equal(-1, world.Get<Health>(survivor).Value);
            Assert.Equal(RowTotal(world), world.EntityCount);

            // The free queue hands slots out in the order they were freed.
            Assert.Equal(new[] { b, a2, a11, a1, a, root }.Select(x => x.Index), ReuseOrder(world, 6));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void Child_LeavesParentList(string route)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 6);
            (Entity grand, Entity parent, Entity x, Entity y, Entity z, Entity y1) = (e[0], e[1], e[2], e[3], e[4], e[5]);
            world.SetParent(parent, grand);
            world.SetParent(x, parent);
            world.SetParent(y, parent);
            world.SetParent(z, parent);
            world.SetParent(y1, y);
            uint stamped = Tick<Children>(world, parent, added: false);
            world.AdvanceChangeTick();

            // The middle child goes with its own child; the rest keep their order, and the parent keeps Children,
            // stamped where it is with the current tick (a playback advances it first), and its own Parent.
            Despawn(world, y, route);
            Assert.False(world.IsAlive(y1));
            Assert.Equal([x, z], world.GetChildren(parent).ToArray());
            Assert.NotEqual(stamped, world.ChangeTick);
            Assert.Equal(world.ChangeTick, Tick<Children>(world, parent, added: false));
            Assert.Equal(grand, world.Get<Parent>(parent).Value);
            Assert.Equal([parent], world.GetChildren(grand).ToArray());

            // The first and then the only child go: the parent loses Children with its last.
            Despawn(world, x, route);
            Assert.Equal([z], world.GetChildren(parent).ToArray());
            Despawn(world, z, route);
            Assert.False(world.Has<Children>(parent));
            Assert.Empty(world.GetChildren(parent).ToArray());
            Assert.Equal((int)parent.Index, world.Get<Health>(parent).Value);
            Assert.Equal(RowTotal(world), world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void ClearParentFirst_KeepsChildren(string route)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 5);
            (Entity parent, Entity kept, Entity gone, Entity grandchild, Entity goneChild) = (e[0], e[1], e[2], e[3], e[4]);
            world.SetParent(kept, parent);
            world.SetParent(gone, parent);
            world.SetParent(grandchild, kept);
            world.SetParent(goneChild, gone);

            world.ClearParent(kept);
            Despawn(world, parent, route);

            Assert.False(world.IsAlive(parent));
            Assert.False(world.IsAlive(gone));
            Assert.False(world.IsAlive(goneChild));
            Assert.False(world.Has<Parent>(kept));
            Assert.Equal([grandchild], world.GetChildren(kept).ToArray());
            Assert.Equal(kept, world.Get<Parent>(grandchild).Value);
            Assert.Equal((int)grandchild.Index, world.Get<Health>(grandchild).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("parent's move", "direct")]
    [InlineData("parent's move", "record by record")]
    [InlineData("descendant's removal", "direct")]
    [InlineData("descendant's removal", "record by record")]
    [InlineData("descendant moved before it is yielded", "direct")]
    [InlineData("descendant moved before it is yielded", "record by record")]
    public void Despawn_RemovesEachRowWhereItIsNow(string fixture, string route)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 6);
            Entity[] survivors;
            if (fixture == "parent's move")
            {
                // g <- r <- k <- l: r and k share the archetype with Parent and Children, r in the earlier row. k is
                // r's only child, so r moves out first and k fills r's row before its own removal.
                (Entity g, Entity r, Entity k, Entity l) = (e[0], e[1], e[2], e[3]);
                world.SetParent(r, g);
                world.SetParent(k, r);
                world.SetParent(l, k);
                Despawn(world, k, route);
                Assert.False(world.Has<Children>(r));
                Assert.Equal([r], world.GetChildren(g).ToArray());
                survivors = [g, r, e[4], e[5]];
            }
            else if (fixture == "descendant's removal")
            {
                // k enters the archetype with Parent and Children before r, so removing k moves r into k's row.
                (Entity g, Entity r, Entity k, Entity l) = (e[0], e[1], e[2], e[3]);
                world.SetParent(l, k);
                world.SetParent(k, r);
                world.SetParent(r, g);
                Despawn(world, r, route);
                Assert.False(world.Has<Children>(g));
                survivors = [g, e[4], e[5]];
            }
            else
            {
                // r's children x and y sit in rows 0 and 2 of their archetype with q's child s between them: removing
                // x moves y into row 0 before the walk yields it, and removing y then moves s there.
                (Entity r, Entity x, Entity s, Entity y, Entity q) = (e[0], e[1], e[2], e[3], e[4]);
                world.SetParent(x, r);
                world.SetParent(s, q);
                world.SetParent(y, r);
                Despawn(world, r, route);
                Assert.Equal([s], world.GetChildren(q).ToArray());
                Assert.Equal(q, world.Get<Parent>(s).Value);
                Assert.Equal(0, world.Entities.Validate(s).Row);
                survivors = [s, q, e[5]];
            }

            Assert.Equal(survivors.Length, world.EntityCount);
            Assert.Equal(RowTotal(world), world.EntityCount);
            Assert.All(survivors, entity => Assert.Equal(Array.IndexOf(e, entity), world.Get<Health>(entity).Value));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Despawn_ReturnsEveryChildrenList_SlabReusesThem()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            // Two levels of lists under the root; once they are returned, the same tree is built again from the free
            // lists, so the slab doesn't carve anything more.
            int used = 0;
            for (int round = 0; round < 3; round++)
            {
                Entity[] e = SpawnMany(world, 7);
                for (int i = 1; i < 7; i++)
                {
                    world.SetParent(e[i], e[(i - 1) / 2]);
                }

                if (round == 0)
                {
                    used = world.ChildrenSlab.Used;
                }

                world.Despawn(e[0]);
                Assert.Equal(0, world.EntityCount);
                Assert.Equal(used, world.ChildrenSlab.Used);
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Despawn_SkipsAnEntryABatchedPlaybackLeft()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            // A batched buffer despawn removes only its target for now, leaving it in its parent's list; the parent's
            // despawn later skips that dead entry and frees each slot once.
            Entity[] e = SpawnMany(world, 4);
            (Entity parent, Entity a, Entity b, Entity c) = (e[0], e[1], e[2], e[3]);
            world.SetParent(a, parent);
            world.SetParent(b, parent);
            world.SetParent(c, parent);
            using (CommandBuffer buffer = new(world))
            {
                buffer.Despawn(b);
                buffer.Playback();
            }

            world.Despawn(parent);
            Assert.Equal(0, world.EntityCount);
            Assert.Equal(0, RowTotal(world));
            Assert.Equal(new[] { b, a, c, parent }.Select(x => x.Index).Append(4u), ReuseOrder(world, 5));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Despawn_OutOfMemoryGrowingTheWalk_ChangesNothing()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = NewWorld(failing))
        {
            // A chain 20 deep under a parent with another child: deeper than the walk stack has been, so measuring
            // it allocates, before the unlink or any removal.
            Entity top = world.Spawn(new Health(-1));
            Entity other = world.Spawn(new Health(-2));
            world.SetParent(other, top);
            Entity[] chain = SpawnMany(world, 21);
            world.SetParent(chain[0], top);
            for (int i = 1; i < chain.Length; i++)
            {
                world.SetParent(chain[i], chain[i - 1]);
            }

            string before = Snapshot(world, [top, other, .. chain]);
            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => world.Despawn(chain[0]));
            Assert.Equal(before, Snapshot(world, [top, other, .. chain]));

            world.Despawn(chain[0]);
            Assert.Equal([other], world.GetChildren(top).ToArray());
            Assert.Equal(2, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Despawn_OutOfMemoryForTheParentsMove_ChangesNothing()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = NewWorld(failing))
        {
            // The entity is its parent's only child, so the parent moves to its archetype without Children. A twin
            // creates that archetype and its edge; despawning the twin's family empties it, and trimming empties the
            // pool, so the parent's move needs the one allocation. The walk stack has grown already.
            Entity parent = world.Spawn(new Health(0), new Marker());
            Entity child = world.Spawn(new Health(1));
            Entity grandchild = world.Spawn(new Health(2));
            world.SetParent(child, parent);
            world.SetParent(grandchild, child);
            Entity twinParent = world.Spawn(new Health(3), new Marker());
            Entity twinChild = world.Spawn(new Health(4));
            Entity twinGrandchild = world.Spawn(new Health(5));
            world.SetParent(twinChild, twinParent);
            world.SetParent(twinGrandchild, twinChild);
            world.Despawn(twinChild);
            world.Despawn(twinParent);
            world.TrimMemory();

            Entity[] e = [parent, child, grandchild];
            string before = Snapshot(world, e);
            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => world.Despawn(child));
            Assert.Equal(before, Snapshot(world, e));

            world.Despawn(child);
            Assert.False(world.Has<Children>(parent));
            Assert.False(world.IsAlive(grandchild));
            Assert.Equal(0, world.Get<Health>(parent).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("deep", "direct")]
    [InlineData("wide", "direct")]
    [InlineData("deep", "record by record")]
    [InlineData("wide", "record by record")]
    public void DeepAndWide_DoNotAllocate(string shape, string route)
    {
        // Warm every path on another world first (JIT, the sort helper), then measure on a fresh one, whose walk
        // stack, scratch and slab grow inside the window.
        _ = DespawnTree(shape, route, out _, out _);
        long allocated = DespawnTree(shape, route, out long nativeAllocations, out int despawned);

        Assert.Equal(0, allocated);
        Assert.Equal(shape == "deep" ? new WorldOptions().MaxHierarchyDepth : 10_001, despawned);
        Assert.True(shape == "wide" || nativeAllocations > 0, $"the deep walk made {nativeAllocations} allocator calls");
    }

    // Builds a deep chain (its last entity at depth MaxHierarchyDepth) or a wide tree (10,000 children), with the root one
    // of two children of a top entity, and returns the managed bytes its despawn allocated.
    private static long DespawnTree(string shape, string route, out long nativeAllocations, out int despawned)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        long allocated;
        using (EcsWorld world = new(new WorldOptions { Allocator = tracking }))
        {
            Entity top = world.Spawn(new Health(-1));
            Entity other = world.Spawn(new Health(-2));
            Entity root = world.Spawn(new Health(0));
            world.SetParent(other, top);
            world.SetParent(root, top);
            int size = shape == "deep" ? new WorldOptions().MaxHierarchyDepth - 1 : 10_000;
            Entity previous = root;
            for (int i = 1; i <= size; i++)
            {
                Entity next = world.Spawn(new Health(i));
                world.SetParent(next, shape == "deep" ? previous : root);
                previous = next;
            }

            using CommandBuffer buffer = new(world);
            int before = world.EntityCount;
            long allocations = tracking.TotalAllocationCount;
            long start = GC.GetAllocatedBytesForCurrentThread();
            Despawn(world, root, route, buffer);
            allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            nativeAllocations = tracking.TotalAllocationCount - allocations;
            despawned = before - world.EntityCount;
            Assert.Equal([other], world.GetChildren(top).ToArray());
        }

        tracking.ThrowIfLeaks();
        return allocated;
    }

    // Despawns the entity by the route: directly, or recorded in a buffer and played back.
    private static void Despawn(EcsWorld world, Entity entity, string route, CommandBuffer? reuse = null)
    {
        if (route == "direct")
        {
            world.Despawn(entity);
            return;
        }

        CommandBuffer buffer = reuse ?? new CommandBuffer(world);
        try
        {
            buffer.BatchingEnabled = route == "batched";
            buffer.Despawn(entity);
            buffer.Playback();
        }
        finally
        {
            if (reuse is null)
            {
                buffer.Dispose();
            }
        }
    }

    // Spawns count entities and returns their slot indices, in the order the free queue gave them out.
    private static uint[] ReuseOrder(EcsWorld world, int count)
    {
        uint[] indices = new uint[count];
        for (int i = 0; i < count; i++)
        {
            indices[i] = world.Spawn().Index;
        }

        return indices;
    }

    // The rows every archetype holds: the world's entity count when no despawned row was left behind.
    private static int RowTotal(EcsWorld world)
    {
        int rows = 0;
        for (int i = 0; i < world.ArchetypeCount; i++)
        {
            rows += world.Archetypes[i].RowCount;
        }

        return rows;
    }
}
