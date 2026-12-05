using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Hierarchy.HierarchyTestSupport;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary>
/// <see cref="EcsWorld.SetParent"/>, <see cref="EcsWorld.ClearParent"/> and <see cref="EcsWorld.GetChildren"/>
/// (docs/design/world.md, section 8): both sides change together, <see cref="Children"/> comes and goes with the first
/// and last child, insertion order survives removals, and misuse throws before anything changes.
/// </summary>
public sealed partial class HierarchyTests
{
    /// <summary>The misuse cases: what is parented to what, and the message's distinguishing text.</summary>
    public static TheoryData<string, string> Misuse => new()
    {
        { "self", "can't be its own parent" },
        { "child", "is a descendant of" },
        { "grandchild", "is a descendant of" },
        { "parent at the limit", "deeper than WorldOptions.MaxHierarchyDepth (3)" },
        { "subtree past the limit", "deeper than WorldOptions.MaxHierarchyDepth (3)" },
        { "cycle at the limit", "is a descendant of" },
    };

    [Fact]
    public void SetParent_BothSides()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 4);
            (Entity first, Entity second, Entity child, Entity sibling) = (e[0], e[1], e[2], e[3]);
            world.SetParent(child, first);
            world.SetParent(sibling, first);
            Assert.Equal(first, world.Get<Parent>(child).Value);
            Assert.Equal([child, sibling], world.GetChildren(first).ToArray());

            // Re-parenting: the old parent keeps its other child, the new one gains this one.
            world.SetParent(child, second);
            Assert.Equal(second, world.Get<Parent>(child).Value);
            Assert.Equal([sibling], world.GetChildren(first).ToArray());
            Assert.Equal([child], world.GetChildren(second).ToArray());
            Assert.Equal(first, world.Get<Parent>(sibling).Value);
            Assert.Equal(2, world.Get<Health>(child).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ChildrenComponent_Lifecycle()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 4);
            (Entity parent, Entity a, Entity b, Entity other) = (e[0], e[1], e[2], e[3]);
            Assert.False(world.Has<Children>(parent));
            world.AdvanceChangeTick();
            world.SetParent(a, parent);
            Assert.True(world.Has<Children>(parent));
            Assert.Equal(world.ChangeTick, Tick<Children>(world, parent, added: true));
            Assert.Equal(world.ChangeTick, Tick<Parent>(world, a, added: true));

            // A second child grows the list in place: Children stays and its Changed tick moves, not its Added tick.
            uint added = world.ChangeTick;
            world.AdvanceChangeTick();
            world.SetParent(b, parent);
            uint parentAdded = Tick<Parent>(world, b, added: true);
            Assert.Equal(added, Tick<Children>(world, parent, added: true));
            Assert.Equal(world.ChangeTick, Tick<Children>(world, parent, added: false));

            // Re-parenting keeps the child's Parent where it is (its chunk's Added tick stays) and stamps its Changed tick.
            world.AdvanceChangeTick();
            world.SetParent(b, other);
            Assert.Equal(parentAdded, Tick<Parent>(world, b, added: true));
            Assert.Equal(world.ChangeTick, Tick<Parent>(world, b, added: false));
            Assert.Equal(world.ChangeTick, Tick<Children>(world, parent, added: false));
            Assert.True(world.Has<Children>(parent));

            // The last child leaving takes Children with it.
            world.SetParent(a, other);
            Assert.False(world.Has<Children>(parent));
            Assert.Equal([b, a], world.GetChildren(other).ToArray());
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Order_Preserved()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 8);
            (Entity parent, Entity other, Entity bin) = (e[0], e[6], e[7]);
            for (int i = 1; i <= 5; i++)
            {
                world.SetParent(e[i], parent);
            }

            Assert.Equal(e[1..6], world.GetChildren(parent).ToArray());

            // A middle, the first and the last child leave; the rest keep their order, and the new parent's list is
            // in the order they arrived.
            world.SetParent(e[2], bin);
            Assert.Equal([e[1], e[3], e[4], e[5]], world.GetChildren(parent).ToArray());
            world.SetParent(e[1], bin);
            Assert.Equal([e[3], e[4], e[5]], world.GetChildren(parent).ToArray());
            world.SetParent(e[5], bin);
            Assert.Equal([e[3], e[4]], world.GetChildren(parent).ToArray());
            Assert.Equal([e[2], e[1], e[5]], world.GetChildren(bin).ToArray());

            // Re-parented away, then back: a returning child goes to the end.
            world.SetParent(e[3], other);
            Assert.Equal([e[4]], world.GetChildren(parent).ToArray());
            world.SetParent(e[1], parent);
            world.SetParent(e[3], parent);
            Assert.Equal([e[4], e[1], e[3]], world.GetChildren(parent).ToArray());
            Assert.Equal([e[2], e[5]], world.GetChildren(bin).ToArray());
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ManyChildren_GrowThroughClasses_KeepOrder_ReturnRanges()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 43);
            (Entity first, Entity second) = (e[0], e[42]);
            for (int i = 1; i <= 40; i++)
            {
                world.SetParent(e[i], first);
                Assert.Equal(e[1..(i + 1)], world.GetChildren(first).ToArray());
            }

            // 40 children live in a class-6 range; the smaller classes it outgrew are free, so a new list reuses one.
            int used = world.ChildrenSlab.Used;
            world.SetParent(e[41], second);
            Assert.Equal(used, world.ChildrenSlab.Used);

            // Moving them over one at a time shrinks one list from the front and grows the other.
            for (int i = 1; i <= 40; i++)
            {
                world.SetParent(e[i], second);
                Assert.Equal(e[(i + 1)..41], world.GetChildren(first).ToArray());
            }

            Assert.False(world.Has<Children>(first));
            Assert.Equal([e[41], .. e[1..41]], world.GetChildren(second).ToArray());

            // Every range a list returned is reused: moving them back carves nothing.
            used = world.ChildrenSlab.Used;
            for (int i = 1; i <= 40; i++)
            {
                world.SetParent(e[i], first);
            }

            Assert.Equal(used, world.ChildrenSlab.Used);
            Assert.Equal(e[1..41], world.GetChildren(first).ToArray());
            Assert.Equal([e[41]], world.GetChildren(second).ToArray());
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SetParent_CurrentParent_ChangesNothing()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 3);
            world.SetParent(e[1], e[0]);
            world.SetParent(e[2], e[0]);
            world.AdvanceChangeTick();
            string before = Snapshot(world, e);
            uint parentChanged = Tick<Parent>(world, e[1], added: false);
            uint childrenChanged = Tick<Children>(world, e[0], added: false);

            world.SetParent(e[1], e[0]);

            Assert.Equal(before, Snapshot(world, e));
            Assert.Equal(parentChanged, Tick<Parent>(world, e[1], added: false));
            Assert.Equal(childrenChanged, Tick<Children>(world, e[0], added: false));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Misuse))]
    public void Misuse_Throws_NoChange(string misuse, string message)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking, maxHierarchyDepth: 3))
        {
            // r -> a -> b -> c is at the limit; x -> y is a separate tree; the child keeps its parent through each case.
            Entity[] e = SpawnMany(world, 7);
            (Entity r, Entity a, Entity b, Entity c, Entity x, Entity y, Entity other) = (e[0], e[1], e[2], e[3], e[4], e[5], e[6]);
            world.SetParent(a, r);
            world.SetParent(b, a);
            world.SetParent(c, b);
            world.SetParent(y, x);
            world.SetParent(x, other);
            string before = Snapshot(world, e);

            (Entity child, Entity parent) = misuse switch
            {
                "self" => (a, a),
                "child" => (a, b),
                "grandchild" => (a, c),
                "parent at the limit" => (y, c),
                "subtree past the limit" => (x, b),
                _ => (r, c),
            };

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => world.SetParent(child, parent));
            Assert.Contains(message, exception.Message, StringComparison.Ordinal);
            Assert.StartsWith("EcsWorld.SetParent: ", exception.Message, StringComparison.Ordinal);
            Assert.Equal(before, Snapshot(world, e));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Misuse_OnAFreshWorld_RegistersNothing()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(1));
            int types = world.Components.Count;
            Assert.Throws<InvalidOperationException>(() => world.SetParent(entity, entity));
            Assert.Equal(types, world.Components.Count);
            Assert.Equal(0, world.ChildrenSlab.Capacity);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Depth_ExactlyAtTheLimit_IsAllowed()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking, maxHierarchyDepth: 3))
        {
            Entity[] e = SpawnMany(world, 5);
            world.SetParent(e[1], e[0]);
            world.SetParent(e[2], e[1]);
            world.SetParent(e[3], e[2]);
            Assert.Equal(e[2], world.Get<Parent>(e[3]).Value);
            Assert.Throws<InvalidOperationException>(() => world.SetParent(e[4], e[3]));
            Assert.False(world.Has<Parent>(e[4]));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Depth_LimitOfOne_AllowsOneLevel()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking, maxHierarchyDepth: 1))
        {
            Entity[] e = SpawnMany(world, 3);
            world.SetParent(e[1], e[0]);
            Assert.Contains("MaxHierarchyDepth (1)", Assert.Throws<InvalidOperationException>(() => world.SetParent(e[2], e[1])).Message, StringComparison.Ordinal);
            Assert.False(world.Has<Parent>(e[2]));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Arguments_NullStaleOrPending_ThrowNamingTheArgument()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 3);
            world.SetParent(e[1], e[0]);
            Entity stale = world.Spawn();
            world.Despawn(stale);
            using CommandBuffer buffer = new(world);
            Entity pending = buffer.Spawn();
            string before = Snapshot(world, e);

            Assert.Equal("child", Assert.Throws<ArgumentException>(() => world.SetParent(Entity.Null, e[0])).ParamName);
            Assert.Equal("parent", Assert.Throws<ArgumentException>(() => world.SetParent(e[2], Entity.Null)).ParamName);
            Assert.Equal("child", Assert.Throws<ArgumentException>(() => world.SetParent(Entity.Null, Entity.Null)).ParamName);
            Assert.Equal("child", Assert.Throws<ArgumentException>(() => world.ClearParent(Entity.Null)).ParamName);
            Assert.Equal("parent", Assert.Throws<ArgumentException>(() => world.GetChildren(Entity.Null)).ParamName);
            Assert.Equal(stale.Index, Assert.Throws<StaleHandleException>(() => world.SetParent(stale, e[0])).Handle.Index);
            Assert.Equal(stale.Index, Assert.Throws<StaleHandleException>(() => world.SetParent(e[2], stale)).Handle.Index);
            Assert.Throws<StaleHandleException>(() => world.GetChildren(stale));
            Assert.Throws<StaleHandleException>(() => world.ClearParent(stale));
            Assert.Contains("pending", Assert.Throws<InvalidOperationException>(() => world.SetParent(pending, e[0])).Message, StringComparison.Ordinal);
            Assert.Contains("pending", Assert.Throws<InvalidOperationException>(() => world.SetParent(e[2], pending)).Message, StringComparison.Ordinal);
            Assert.Contains("pending", Assert.Throws<InvalidOperationException>(() => world.GetChildren(pending)).Message, StringComparison.Ordinal);
            Assert.Contains("pending", Assert.Throws<InvalidOperationException>(() => world.ClearParent(pending)).Message, StringComparison.Ordinal);

            // The child is checked before the parent: a stale child with a null parent reports the child.
            Assert.Throws<StaleHandleException>(() => world.SetParent(stale, Entity.Null));
            Assert.Equal(before, Snapshot(world, e));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void GuardOrder_ThreadThenDisposal()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        EcsWorld world = NewWorld(tracking);
        Entity[] e = SpawnMany(world, 2);
        world.Dispose();
        tracking.ThrowIfLeaks();

        Assert.IsType<WrongThreadException>(EntityTestSupport.RunOnOtherThread(() => world.SetParent(Entity.Null, e[0])));
        Assert.IsType<WrongThreadException>(EntityTestSupport.RunOnOtherThread(() => world.GetChildren(Entity.Null)));
        Assert.IsType<WrongThreadException>(EntityTestSupport.RunOnOtherThread(() => world.ClearParent(Entity.Null)));
        Assert.Throws<ObjectDisposedException>(() => world.SetParent(Entity.Null, e[0]));
        Assert.Throws<ObjectDisposedException>(() => world.GetChildren(Entity.Null));
        Assert.Throws<ObjectDisposedException>(() => world.ClearParent(Entity.Null));
    }

    [Fact]
    public void LiveEnumeration_RefusesChanges_AllowsGetChildren()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 3);
            world.SetParent(e[1], e[0]);
            string before = Snapshot(world, e);
            using Query query = world.Query().Read<Health>().Build();
            foreach (ChunkView chunk in query)
            {
                Assert.Contains("EcsWorld.SetParent", Assert.Throws<InvalidOperationException>(() => world.SetParent(Entity.Null, e[0])).Message, StringComparison.Ordinal);
                Assert.Equal([e[1]], world.GetChildren(e[0]).ToArray());
                Assert.Contains("EcsWorld.ClearParent", Assert.Throws<InvalidOperationException>(() => world.ClearParent(e[1])).Message, StringComparison.Ordinal);
            }

            Assert.Equal(before, Snapshot(world, e));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void InASystem_ChangesNeedExclusive_GetChildrenNeedsReadAccess()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 3);
            world.SetParent(e[1], e[0]);
            string before = Snapshot(world, e);

            // Each check comes before the entity's: Entity.Null would otherwise throw ArgumentException.
            Exception? set = RunInSystem(world, b => b.Writes<Health>(), w => w.SetParent(Entity.Null, e[0]));
            Exception? read = RunInSystem(world, b => b.Reads<Parent>().Exclusive(), w => w.GetChildren(Entity.Null));
            Exception? clear = RunInSystem(world, b => b.Writes<Health>(), w => w.ClearParent(Entity.Null));
            Assert.Contains("EcsWorld.ClearParent: the running system 'S' isn't exclusive", Assert.IsType<InvalidOperationException>(clear).Message, StringComparison.Ordinal);
            Assert.Contains("EcsWorld.SetParent: the running system 'S' isn't exclusive", Assert.IsType<InvalidOperationException>(set).Message, StringComparison.Ordinal);
            Assert.Contains(
                $"EcsWorld.GetChildren<{typeof(Children).FullName}>: the running system 'S' didn't declare read access",
                Assert.IsType<InvalidOperationException>(read).Message,
                StringComparison.Ordinal);
            Assert.Equal(before, Snapshot(world, e));

            // Declared: an exclusive system changes the hierarchy; Reads or a query term reading Children allows the read.
            Assert.Null(RunInSystem(world, b => b.Exclusive(), w => w.SetParent(e[2], e[0])));
            Entity[] seen = [];
            Assert.Null(RunInSystem(world, b => b.Reads<Children>(), w => seen = w.GetChildren(e[0]).ToArray()));
            Assert.Equal([e[1], e[2]], seen);
            Assert.Null(RunInSystem(world, b => b.Query().Read<Children>().Build(), w => seen = w.GetChildren(e[1]).ToArray()));
            Assert.Empty(seen);
            Assert.Null(RunInSystem(world, b => b.Exclusive(), w => w.ClearParent(e[2])));
            Assert.Equal([e[1]], world.GetChildren(e[0]).ToArray());
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OutOfMemory_SlabGrowth_ChangesNothing()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = NewWorld(failing))
        {
            // 8 children carve classes 0 to 3 (15 of the 16 slots); the 9th needs a class-4 range, so the slab grows.
            // Every archetype exists and the children's chunk has room, so that growth is the only allocation.
            Entity[] e = SpawnMany(world, 10);
            for (int i = 1; i <= 8; i++)
            {
                world.SetParent(e[i], e[0]);
            }

            Assert.Equal(16, world.ChildrenSlab.Capacity);
            string before = Snapshot(world, e);
            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => world.SetParent(e[9], e[0]));
            Assert.Equal(before, Snapshot(world, e));
            Assert.Equal(16, world.ChildrenSlab.Capacity);

            world.SetParent(e[9], e[0]);
            Assert.Equal(e[1..10], world.GetChildren(e[0]).ToArray());
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("parent's move")]
    [InlineData("child's move")]
    [InlineData("previous parent's move")]
    public void OutOfMemory_ChunkForAMove_ChangesNothing(string move)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = NewWorld(failing))
        {
            // The parent and the child start in different archetypes, so each move lands in its own target.
            Entity parent = world.Spawn(new Health(0));
            Entity child = world.Spawn(new Health(1), new Position(1, 1));
            Entity previous = world.Spawn(new Health(2), new Marker());
            Entity[] e = [parent, child, previous];
            if (move == "previous parent's move")
            {
                world.SetParent(child, previous);
            }

            // Twins make the same changes first, creating every archetype and edge; despawning the twin in the move's
            // target empties it, and trimming empties the pool, so that target's chunk is the one allocation.
            Entity twinParent = world.Spawn(new Health(3));
            Entity twinChild = world.Spawn(new Health(4), new Position(4, 4));
            Entity twinPrevious = world.Spawn(new Health(5), new Marker());
            world.SetParent(twinChild, twinPrevious);
            world.SetParent(twinChild, twinParent);
            world.Despawn(move switch
            {
                "parent's move" => twinParent,
                "child's move" => twinChild,
                _ => twinPrevious,
            });
            world.TrimMemory();
            string before = Snapshot(world, e);
            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => world.SetParent(child, parent));
            Assert.Equal(before, Snapshot(world, e));
            Assert.Equal(move == "previous parent's move", world.Has<Parent>(child));

            world.SetParent(child, parent);
            Assert.Equal([child], world.GetChildren(parent).ToArray());
            Assert.False(world.Has<Children>(previous));
            Assert.Equal(1, world.Get<Health>(child).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OutOfMemory_TwoMovesIntoOneArchetype_ReservesBothRows()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = NewWorld(failing))
        {
            // Middle entities (a parent and a child each) fill one chunk of the Parent-and-Children archetype to one
            // row short. The twin's moves cache the edge from Children-only into it.
            Entity root = world.Spawn(new Health(0));
            Entity twin = world.Spawn(new Health(1));
            world.SetParent(world.Spawn(new Health(2)), twin);
            world.SetParent(twin, root);
            Archetype target = world.Archetypes[world.Entities.Validate(twin).Archetype];
            while (target.RowCount < target.Layout.Capacity - 1)
            {
                Entity middle = world.Spawn(new Health(3));
                world.SetParent(middle, root);
                world.SetParent(world.Spawn(new Health(4)), middle);
            }

            // The parent has a Parent and the child has Children: both move into that archetype, needing two rows.
            Entity parent = world.Spawn(new Health(5));
            world.SetParent(parent, root);
            Entity child = world.Spawn(new Health(6));
            Entity grandchild = world.Spawn(new Health(7));
            world.SetParent(grandchild, child);
            world.TrimMemory();
            Entity[] e = [parent, child, grandchild];
            string before = Snapshot(world, e);
            Assert.Equal(1, target.Chunks.ChunkCount);

            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => world.SetParent(child, parent));
            Assert.Equal(before, Snapshot(world, e));

            // The range rented for the parent's list went back: the retry reuses it rather than carving another.
            int used = world.ChildrenSlab.Used;
            world.SetParent(child, parent);
            Assert.Equal(used, world.ChildrenSlab.Used);
            Assert.Equal(2, target.Chunks.ChunkCount);
            Assert.Equal(target.Index, world.Entities.Validate(parent).Archetype);
            Assert.Equal(target.Index, world.Entities.Validate(child).Archetype);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SetParent_OutOfMemoryAfterAnEarlierReservation_RemovesItsChunk()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = NewWorld(failing))
        {
            Entity parent = world.Spawn(new Health(0));
            Entity child = world.Spawn(new Health(1), new Position(1, 1));
            Entity[] e = [parent, child];

            // Twins create both targets and their edges. The parent's target is reserved first: emptied after the trim,
            // it takes its chunk back from the pool, and the child's target needs the one allocation, which fails.
            Entity twinParent = world.Spawn(new Health(2));
            Entity twinChild = world.Spawn(new Health(3), new Position(3, 3));
            world.SetParent(twinChild, twinParent);
            Archetype parentTarget = world.Archetypes[world.Entities.Validate(twinParent).Archetype];
            Archetype childTarget = world.Archetypes[world.Entities.Validate(twinChild).Archetype];
            world.Despawn(twinChild);
            world.TrimMemory();
            world.Despawn(twinParent);
            Assert.Equal(0, parentTarget.Chunks.ChunkCount);
            Assert.Equal(0, childTarget.Chunks.ChunkCount);
            string before = Snapshot(world, e);

            failing.FailNext = true;
            Assert.Throws<InsufficientMemoryException>(() => world.SetParent(child, parent));
            Assert.Equal(before, Snapshot(world, e));
            Assert.Equal(0, parentTarget.Chunks.ChunkCount);
            Assert.Equal(0, childTarget.Chunks.ChunkCount);

            world.SetParent(child, parent);
            Assert.Equal([child], world.GetChildren(parent).ToArray());
            Assert.Equal(1, parentTarget.Chunks.ChunkCount);
            Assert.Equal(1, childTarget.Chunks.ChunkCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Despawn_LeavesTheHierarchy_WhichTheMembersTolerate()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking, maxHierarchyDepth: 2))
        {
            Entity[] e = SpawnMany(world, 6);
            (Entity root, Entity mid, Entity leaf, Entity gone, Entity other, Entity spare) = (e[0], e[1], e[2], e[3], e[4], e[5]);
            world.SetParent(mid, root);
            world.SetParent(leaf, mid);
            world.SetParent(gone, mid);

            // A despawned child stays listed; a despawned ancestor ends the walk up, as a root would.
            world.Despawn(gone);
            Assert.Equal([leaf, gone], world.GetChildren(mid).ToArray());
            world.Despawn(root);
            Assert.Equal(root, world.Get<Parent>(mid).Value);
            world.SetParent(spare, leaf);
            Assert.Equal(leaf, world.Get<Parent>(spare).Value);

            // Leaving a despawned parent only replaces the Parent; leaving a list with a despawned entry keeps it.
            world.SetParent(spare, other);
            world.SetParent(mid, other);
            Assert.Equal([spare, mid], world.GetChildren(other).ToArray());
            world.SetParent(leaf, spare);
            Assert.Equal([gone], world.GetChildren(mid).ToArray());
            Assert.Equal(spare, world.Get<Parent>(leaf).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void StableHierarchy_SlabDoesNotGrow_OpsDoNotAllocate()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 13);
            for (int i = 1; i <= 11; i++)
            {
                world.SetParent(e[i], e[12]);
            }

            Churn(world, e);
            int capacity = world.ChildrenSlab.Capacity;
            long allocations = tracking.TotalAllocationCount;

            long before = GC.GetAllocatedBytesForCurrentThread();
            long checksum = 0;
            for (int cycle = 0; cycle < 1000; cycle++)
            {
                checksum += Churn(world, e);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.NotEqual(0, checksum);
            Assert.Equal(capacity, world.ChildrenSlab.Capacity);
            Assert.Equal(allocations, tracking.TotalAllocationCount);
        }

        tracking.ThrowIfLeaks();
    }

    // From e1-e11 all under e12: builds a three-level tree under e0 with a re-parenting and growing lists, reads it,
    // and moves everything back under e12 in the same order.
    private static long Churn(EcsWorld world, Entity[] e)
    {
        for (int i = 1; i < 6; i++)
        {
            world.SetParent(e[i], e[0]);
        }

        for (int i = 6; i < 12; i++)
        {
            world.SetParent(e[i], e[(i % 5) + 1]);
        }

        world.SetParent(e[1], e[2]);
        long checksum = world.GetChildren(e[0]).Length + world.GetChildren(e[2]).Length;
        for (int i = 1; i < 12; i++)
        {
            world.SetParent(e[i], e[12]);
        }

        return checksum;
    }
}
