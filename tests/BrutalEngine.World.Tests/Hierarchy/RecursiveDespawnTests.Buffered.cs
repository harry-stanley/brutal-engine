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
/// Despawns through command buffers: descendants join the sorted despawn run, duplicates go once, and the run removes
/// what it gathered before a parent's move or a scratch growth, and before a failure.
/// </summary>
public sealed partial class RecursiveDespawnTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Buffered_IncludesDescendants_DedupesOnce(bool batching)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity survivor = world.Spawn(new Health(-1));
            Entity[] e = SpawnMany(world, 6);
            (Entity root, Entity a, Entity b, Entity a1, Entity a2, Entity a11) = (e[0], e[1], e[2], e[3], e[4], e[5]);
            world.SetParent(b, root);
            world.SetParent(a, root);
            world.SetParent(a2, a);
            world.SetParent(a1, a);
            world.SetParent(a11, a1);
            using CommandBuffer buffer = new(world) { BatchingEnabled = batching };

            // a1 goes first, with a11, leaving a's list; root then takes the rest; a11 and a are duplicates by then.
            buffer.Despawn(a1);
            buffer.Despawn(root);
            buffer.Despawn(a11);
            buffer.Despawn(a);
            buffer.Playback();

            Assert.Equal(2, buffer.LastPlaybackSkippedCount);
            Assert.Equal(batching ? 1 : 0, buffer.DespawnRun.RunCount);
            Assert.Equal(1, world.EntityCount);
            Assert.Equal(RowTotal(world), world.EntityCount);
            Assert.Equal(-1, world.Get<Health>(survivor).Value);

            // Each slot was freed once, in the order record-by-record playback frees them; the seventh spawn is new.
            Assert.Equal(new[] { a11, a1, b, a2, a, root }.Select(x => x.Index).Append(7u), ReuseOrder(world, 7));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Buffered_DescendantsJoinTheSortedRun()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            // The root's five children fill rows 0 to 4 of their archetype and a survivor row 5. The run removes them
            // from row 4 down, so each removal moves the survivor into the hole: five moves the run counts. Removed
            // outside the run, the run would count none.
            Entity root = world.Spawn(new Health(0));
            for (int i = 1; i <= 5; i++)
            {
                world.SetParent(world.Spawn(new Health(i), new Marker()), root);
            }

            Entity keep = world.Spawn(new Health(-1), new Marker());
            Entity survivor = world.Spawn(new Health(-2), new Marker());
            world.SetParent(survivor, keep);
            using CommandBuffer buffer = new(world);
            buffer.Despawn(root);
            buffer.Playback();

            Assert.Equal(1, buffer.DespawnRun.RunCount);
            Assert.Equal(5, buffer.DespawnRun.MovedRowCount);
            Assert.Equal(2, world.EntityCount);
            Assert.Equal(-2, world.Get<Health>(survivor).Value);
            Assert.Equal(0, world.Entities.Validate(survivor).Row);
            Assert.Equal([survivor], world.GetChildren(keep).ToArray());
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Buffered_ParentMoves_RowsGatheredBeforeItGoFirst()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            // p and x share the archetype with Children, x in its last row. x goes first, then p's only child, so p
            // moves out of that archetype: the move mustn't find x's gathered row still there.
            Entity p = world.Spawn(new Health(100));
            Entity x = world.Spawn(new Health(101));
            Entity kidP = world.Spawn(new Health(102), new Marker());
            Entity kidX = world.Spawn(new Health(103), new Marker());
            Entity other = world.Spawn(new Health(104));
            world.SetParent(kidP, p);
            world.SetParent(kidX, x);
            using CommandBuffer buffer = new(world);
            WarmScratch(world, buffer, 8);

            buffer.Despawn(x);
            buffer.Despawn(kidP);
            buffer.Playback();

            Assert.False(world.IsAlive(x));
            Assert.False(world.IsAlive(kidX));
            Assert.False(world.IsAlive(kidP));
            Assert.False(world.Has<Children>(p));
            Assert.Equal(100, world.Get<Health>(p).Value);
            Assert.Equal(104, world.Get<Health>(other).Value);
            Assert.Equal(2, world.EntityCount);
            Assert.Equal(RowTotal(world), world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Buffered_FamilyOutgrowsScratch_RowsGatheredBeforeItGoFirst()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            // The run's scratch starts at two entries; the root's family needs four more after the first target.
            Entity first = world.Spawn(new Health(50));
            Entity root = world.Spawn(new Health(0));
            for (int i = 1; i <= 3; i++)
            {
                world.SetParent(world.Spawn(new Health(i)), root);
            }

            Entity keep = world.Spawn(new Health(60));
            using CommandBuffer buffer = new(world);
            buffer.Despawn(first);
            buffer.Despawn(root);
            buffer.Playback();

            Assert.Equal(1, world.EntityCount);
            Assert.Equal(RowTotal(world), world.EntityCount);
            Assert.Equal(60, world.Get<Health>(keep).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("scratch")]
    [InlineData("walk stack")]
    [InlineData("parent's move")]
    public void Buffered_OutOfMemory_KeepsEarlierDespawns_ChangesNothingAfter(string failing)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator allocator = new(tracking);
        using (EcsWorld world = NewWorld(allocator))
        {
            // first's archetype keeps a row, so removing first returns no chunk to the pool.
            Entity first = world.Spawn(new Health(50));
            Entity spare = world.Spawn(new Health(51));
            Entity top = world.Spawn(new Health(-1), new Marker());
            Entity target = world.Spawn(new Health(0));
            world.SetParent(target, top);
            int depth = failing == "walk stack" ? 20 : 3;
            Entity previous = target;
            for (int i = 1; i <= depth; i++)
            {
                Entity next = world.Spawn(new Health(i));
                world.SetParent(next, failing == "walk stack" ? previous : target);
                previous = next;
            }

            // The scratch holds two entries, or eight; a small tree grows the walk stack, but for the walk-stack row,
            // so the failing allocation is the one the row names.
            using CommandBuffer buffer = new(world);
            WarmScratch(world, buffer, failing == "scratch" ? 2 : 8);
            if (failing != "walk stack")
            {
                Entity small = world.Spawn(new Health(7));
                world.SetParent(world.Spawn(new Health(8)), small);
                world.Despawn(small);
            }

            if (failing == "parent's move")
            {
                // A twin top loses its only child first, creating the archetype and edge; trimming empties the pool.
                Entity twin = world.Spawn(new Health(9), new Marker());
                Entity twinChild = world.Spawn(new Health(10));
                world.SetParent(twinChild, twin);
                world.Despawn(twinChild);
                world.Despawn(twin);
                world.TrimMemory();
            }

            Entity[] tree = [top, target, .. Descendants(world, target)];
            string before = Snapshot(world, tree);
            buffer.Despawn(first);
            buffer.Despawn(target);
            Entity discarded = buffer.Spawn();
            allocator.FailNext = true;

            Assert.Throws<InsufficientMemoryException>(buffer.Playback);
            Assert.False(world.IsAlive(first));
            Assert.Equal(before, Snapshot(world, tree));
            Assert.False(world.IsPending(discarded));
            Assert.Equal(0, buffer.CommandCount);
            Assert.Equal(RowTotal(world), world.EntityCount);

            buffer.Despawn(target);
            buffer.Playback();
            Assert.Equal(2, world.EntityCount);
            Assert.False(world.Has<Children>(top));
            Assert.Equal(51, world.Get<Health>(spare).Value);
        }

        tracking.ThrowIfLeaks();
    }

    // Grows the buffer's despawn scratch to `entries` with a run of that many spare despawns.
    private static void WarmScratch(EcsWorld world, CommandBuffer buffer, int entries)
    {
        for (int i = 0; i < entries; i++)
        {
            buffer.Despawn(world.Spawn());
        }

        buffer.Playback();
    }

    // The entity's descendants, depth first, parents before children.
    private static Entity[] Descendants(EcsWorld world, Entity entity) =>
        [.. world.GetChildren(entity).ToArray().SelectMany(child => (Entity[])[child, .. Descendants(world, child)])];
}
