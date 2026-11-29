using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Structural;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// Playing a command buffer back: recording order, record-time values, reservations becoming alive, dead targets,
/// set and remove semantics, the tick advance, and misuse rolled forward (docs/design/world.md, section 6).
/// </summary>
public sealed partial class CommandBufferTests
{
    [Fact]
    public void Playback_AppliesInOrder_WithRecordTimeValues()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity first = world.Spawn(new Health(1));
            Entity second = world.Spawn(new Health(2), new Position(0, 0));
            using CommandBuffer buffer = new(world);
            Health health = new(10);
            Position position = new(1, 2);

            // Values change after each command: the buffer must apply what they were when recorded.
            buffer.Set(first, health);
            health.Value = 20;
            buffer.Set(first, health);
            health.Value = 30;
            Entity spawned = buffer.Spawn(position, health);
            position.X = 99;
            health.Value = 99;
            buffer.Set(spawned, new Payload(5));
            buffer.Remove<Position>(spawned);

            // Order matters: remove then set leaves the component, set then remove doesn't.
            buffer.Remove<Health>(second);
            buffer.Set(second, new Health(40));
            buffer.Set(first, position);
            buffer.Remove<Position>(first);
            Entity transient = buffer.Spawn(new Health(50));
            buffer.Despawn(transient);

            buffer.Playback();

            Assert.Equal(20, world.Get<Health>(first).Value);
            Assert.False(world.Has<Position>(first));
            Assert.Equal(30, world.Get<Health>(spawned).Value);
            Assert.True(EntityComponents.Same(new Payload(5), world.Get<Payload>(spawned)));
            Assert.False(world.Has<Position>(spawned));
            Assert.Equal(40, world.Get<Health>(second).Value);
            Assert.True(EntityComponents.Same(new Position(0, 0), world.Get<Position>(second)));
            Assert.False(world.IsAlive(transient));
            Assert.False(world.IsPending(transient));
            Assert.Equal(3, world.EntityCount);
            Assert.Equal(0, buffer.CommandCount);
            Assert.Equal(0, buffer.ByteCount);
            Assert.Equal(0, buffer.LastPlaybackSkippedCount);
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Spawn0)]
    [InlineData(CommandMember.Spawn1)]
    [InlineData(CommandMember.Spawn2)]
    [InlineData(CommandMember.Spawn3)]
    [InlineData(CommandMember.Spawn4)]
    public void Spawn_ReservedAndTargetable(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            // A world that already has rows in the archetype, so the spawned row isn't row 0 of chunk 0.
            for (int i = 0; i < 40; i++)
            {
                _ = world.Spawn(new Position(-1, -1), new Health(-1), default(Marker), new Payload(-1));
            }

            using CommandBuffer buffer = new(world);
            CommandTestSupport.Invoke(buffer, world, member, Entity.Null);
            Entity reserved = Assert.Single(CommandTestSupport.ReadRecords(buffer)).Target;

            // Targetable before it exists: stored in a component, and targeted by later commands of this buffer.
            Entity holder = world.Spawn(new Link(reserved));
            buffer.Set(reserved, new Unused(7));
            buffer.Set(reserved, default(UnusedTag));

            buffer.Playback();

            Assert.True(world.IsAlive(reserved));
            Assert.False(world.IsPending(reserved));
            Assert.Equal(reserved, world.Get<Link>(holder).Target);
            Assert.Equal(7, world.Get<Unused>(reserved).Value);
            Assert.True(world.Has<UnusedTag>(reserved));
            int arity = member - CommandMember.Spawn0;
            Assert.Equal(arity >= 1, world.Has<Position>(reserved));
            Assert.Equal(arity >= 2, world.Has<Health>(reserved));
            Assert.Equal(arity >= 3, world.Has<Marker>(reserved));
            Assert.Equal(arity >= 4, world.Has<Payload>(reserved));
            if (arity >= 1)
            {
                Assert.True(EntityComponents.Same(new Position(1, 2), world.Get<Position>(reserved)));
            }

            if (arity >= 2)
            {
                Assert.Equal(3, world.Get<Health>(reserved).Value);
            }

            if (arity >= 4)
            {
                Assert.True(EntityComponents.Same(new Payload(4), world.Get<Payload>(reserved)));
            }

            Assert.Equal(42, world.EntityCount);
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Spawn_TargetedByALaterPlayedBuffer()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using CommandBuffer spawner = new(world);
            using CommandBuffer setter = new(world);
            Entity reserved = spawner.Spawn(new Health(1));
            setter.Set(reserved, new Health(2));
            setter.Set(reserved, new Position(3, 4));

            spawner.Playback();
            setter.Playback();

            Assert.Equal(2, world.Get<Health>(reserved).Value);
            Assert.True(EntityComponents.Same(new Position(3, 4), world.Get<Position>(reserved)));
            Assert.Equal(0, setter.LastPlaybackSkippedCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void DeadTargets_SkippedAndCounted()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity live = world.Spawn(new Health(1));
            Entity despawned = world.Spawn(new Health(2));
            world.Despawn(despawned);
            Entity retired = world.Spawn();
            world.Entities.SetGenerationForTesting((int)retired.Index, uint.MaxValue);
            retired = new Entity(retired.Index, uint.MaxValue);
            world.Despawn(retired);
            Entity outOfRange = new(9999, 1);
            using CommandBuffer buffer = new(world);
            Assert.Equal(0, buffer.LastPlaybackSkippedCount);
            Entity spawned = buffer.Spawn(new Health(3));
            buffer.Despawn(spawned);
            Entity[] dead = [despawned, retired, outOfRange, spawned];
            foreach (Entity target in dead)
            {
                buffer.Despawn(target);
                buffer.Set(target, new Health(9));
                buffer.Remove<Health>(target);
            }

            buffer.Set(live, new Health(5));

            buffer.Playback();

            Assert.Equal(dead.Length * 3, buffer.LastPlaybackSkippedCount);
            Assert.Equal(5, world.Get<Health>(live).Value);
            Assert.Equal(1, world.EntityCount);
            foreach (Entity target in dead)
            {
                Assert.False(world.IsAlive(target));
            }

            // Each playback counts afresh; a clear leaves the count of the last playback.
            buffer.Despawn(despawned);
            buffer.Clear();
            Assert.Equal(dead.Length * 3, buffer.LastPlaybackSkippedCount);
            buffer.Set(live, new Health(6));
            buffer.Playback();
            Assert.Equal(0, buffer.LastPlaybackSkippedCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Set_AddsOrReplaces()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            StructuralSupport.RegisterInOrder(world);
            Entity lacking = world.Spawn(new Payload(1));
            Entity having = world.Spawn(new Position(2, 2), new Health(2));
            Entity tagged = world.Spawn(new Position(3, 3), default(Marker));
            world.SetChangeTickForTesting(100);
            EntityRecord havingBefore = StructuralSupport.Location(world, having);
            uint[] taggedTicks = TicksOf(world, tagged);
            using CommandBuffer buffer = new(world);
            buffer.Set(lacking, new Health(10));
            buffer.Set(having, new Health(20));
            buffer.Set(lacking, default(Marker));
            buffer.Set(tagged, default(Marker));

            buffer.Playback();

            // The playback tick: advanced once, at the start.
            Assert.Equal(101u, world.ChangeTick);

            // Added: moved to the archetype with it, the value written and its Added tick stamped.
            Archetype added = StructuralSupport.ArchetypeOf(world, lacking);
            Assert.Equal(10, world.Get<Health>(lacking).Value);
            Assert.True(world.Has<Marker>(lacking));
            Assert.True(EntityComponents.Same(new Payload(1), world.Get<Payload>(lacking)));
            int chunk = StructuralSupport.Location(world, lacking).Chunk;
            Assert.Equal(101u, added.Chunks.GetAdded(chunk)[added.Layout.ColumnOf(added.Signature.Ids.IndexOf(1))]);

            // Replaced: the entity didn't move, the value changed, and only Health's Changed tick was stamped.
            EntityRecord havingAfter = StructuralSupport.Location(world, having);
            Assert.Equal(havingBefore, havingAfter);
            Assert.Equal(20, world.Get<Health>(having).Value);
            Archetype replaced = world.Archetypes[havingAfter.Archetype];
            Assert.Equal(101u, replaced.Chunks.GetChanged(havingAfter.Chunk)[replaced.Layout.ColumnOf(1)]);
            Assert.NotEqual(101u, replaced.Chunks.GetChanged(havingAfter.Chunk)[replaced.Layout.ColumnOf(0)]);
            Assert.NotEqual(101u, replaced.Chunks.GetAdded(havingAfter.Chunk)[replaced.Layout.ColumnOf(1)]);

            // A present tag: nothing to replace, so nothing moved or was stamped.
            Assert.Equal(taggedTicks, TicksOf(world, tagged));
            Assert.True(world.Has<Marker>(tagged));
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Remove_AbsentNoOp()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            StructuralSupport.RegisterInOrder(world);

            // Two rows in the archetype, so a wrongful move of the first would change the second's row too.
            Entity target = world.Spawn(new Position(1, 1), new Health(1));
            Entity other = world.Spawn(new Position(2, 2), new Health(2));
            Entity present = world.Spawn(new Position(3, 3), default(Marker));
            using CommandBuffer buffer = new(world);
            buffer.Remove<Payload>(target);
            buffer.Remove<Marker>(target);
            buffer.Remove<Unused>(target);
            buffer.Remove<Marker>(present);
            buffer.Remove<Position>(present);
            world.SetChangeTickForTesting(100);
            EntityRecord targetBefore = StructuralSupport.Location(world, target);
            EntityRecord otherBefore = StructuralSupport.Location(world, other);

            buffer.Playback();

            Assert.Equal(targetBefore, StructuralSupport.Location(world, target));
            Assert.Equal(otherBefore, StructuralSupport.Location(world, other));
            Assert.Equal(1, world.Get<Health>(target).Value);
            Assert.Equal(2, world.Get<Health>(other).Value);
            Assert.False(world.Has<Marker>(present));
            Assert.False(world.Has<Position>(present));
            Assert.Equal(0, buffer.LastPlaybackSkippedCount);

            // The absent removals stamped nothing: the target's chunk keeps the spawn tick, 1, in every column.
            Archetype archetype = world.Archetypes[targetBefore.Archetype];
            Assert.True(archetype.Chunks.GetChanged(targetBefore.Chunk).IndexOfAnyExcept(1u) < 0, "An absent removal stamped Changed.");
            Assert.True(archetype.Chunks.GetAdded(targetBefore.Chunk).IndexOfAnyExcept(1u) < 0, "An absent removal stamped Added.");
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Playback_AdvancesTheChangeTickFirst()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            using Query added = world.Query().Added<Health>().Build();
            Assert.Equal(0, Enumerate(added));
            uint seen = added.LastRunTick;
            using CommandBuffer buffer = new(world);

            Entity spawned = buffer.Spawn(new Health(1));
            buffer.Playback();

            uint tick = world.ChangeTick;
            Assert.Equal(seen + 2, tick);
            Archetype archetype = StructuralSupport.ArchetypeOf(world, spawned);
            Assert.Equal(tick, archetype.Chunks.GetAdded(0)[0]);
            Assert.Equal(tick, archetype.Chunks.GetChanged(0)[0]);
            Assert.Equal(1, Enumerate(added));

            // An empty playback advances the tick too.
            uint beforeEmpty = world.ChangeTick;
            buffer.Playback();
            Assert.Equal(beforeEmpty + 1, world.ChangeTick);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Playback_DuringEnumeration_ThrowsBeforeAnyEffect()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            using Query query = world.Query().Read<Health>().Build();
            using CommandBuffer buffer = new(world);

            // A playback that skips a dead target first, so the refused playback below has a count to keep.
            Entity dead = world.Spawn();
            world.Despawn(dead);
            buffer.Despawn(dead);
            buffer.Playback();
            Assert.Equal(1, buffer.LastPlaybackSkippedCount);
            Entity reserved = buffer.Spawn();
            buffer.Set(target, new Health(2));
            uint tick = world.ChangeTick;

            ChunkEnumerator enumerator = query.GetEnumerator();
            try
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(buffer.Playback);
                Assert.Contains("CommandBuffer.Playback", error.Message, StringComparison.Ordinal);
            }
            finally
            {
                enumerator.Dispose();
            }

            Assert.Equal(tick, world.ChangeTick);
            Assert.Equal(2, buffer.CommandCount);
            Assert.Equal(1, buffer.LastPlaybackSkippedCount);
            Assert.True(world.IsPending(reserved));
            Assert.Equal(1, world.Get<Health>(target).Value);
            buffer.Playback();
            Assert.True(world.IsAlive(reserved));
            Assert.Equal(2, world.Get<Health>(target).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    public void PendingElsewhere_ThrowsAndRollsForward(CommandMember failing)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity live = world.Spawn(new Health(1));
            Entity kept = world.Spawn(new Health(2));
            using CommandBuffer other = new(world);
            Entity elsewhere = other.Spawn(new Health(3));
            using CommandBuffer buffer = new(world);
            Entity before = buffer.Spawn(new Position(1, 2));
            buffer.Set(live, new Health(10));
            buffer.Despawn(world.Spawn());
            CommandTestSupport.Invoke(buffer, world, failing, elsewhere);
            Entity after = buffer.Spawn(new Health(4));
            Entity afterBare = buffer.Spawn();
            buffer.Despawn(kept);
            buffer.Set(live, new Health(20));
            world.SetChangeTickForTesting(100);

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(buffer.Playback);

            Assert.Contains(elsewhere.ToString(), error.Message, StringComparison.Ordinal);
            Assert.Contains("is pending: another command buffer reserved it", error.Message, StringComparison.Ordinal);

            // The commands before the failing one stay applied.
            Assert.True(world.IsAlive(before));
            Assert.True(EntityComponents.Same(new Position(1, 2), world.Get<Position>(before)));
            Assert.Equal(10, world.Get<Health>(live).Value);
            Assert.Equal(101u, world.ChangeTick);

            // The failing one and the rest are discarded: their reservations are stale, with advanced generations.
            Assert.False(world.IsPending(after));
            Assert.Equal(after.Generation + 1, CommandTestSupport.SlotGeneration(world, after));
            Assert.False(world.IsPending(afterBare));
            Assert.Equal(afterBare.Generation + 1, CommandTestSupport.SlotGeneration(world, afterBare));
            _ = Assert.Throws<StaleHandleException>(() => world.Has<Health>(after));
            Assert.True(world.IsAlive(kept));
            Assert.Equal(2, world.Get<Health>(kept).Value);

            // The other buffer's reservation is untouched, and the emptied buffer works again.
            Assert.True(world.IsPending(elsewhere));
            Assert.Equal(0, buffer.CommandCount);
            Assert.Equal(0, buffer.ByteCount);
            Assert.Equal(1, CommandTestSupport.PendingCount(world));
            other.Playback();
            Assert.Equal(3, world.Get<Health>(elsewhere).Value);
            CommandTestSupport.Invoke(buffer, world, failing, elsewhere);
            buffer.Playback();
            Assert.Equal(0, buffer.LastPlaybackSkippedCount);
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void PendingElsewhere_CountsTheSkipsBeforeIt()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity dead = world.Spawn();
            world.Despawn(dead);
            using CommandBuffer other = new(world);
            Entity elsewhere = other.Spawn();
            using CommandBuffer buffer = new(world);
            buffer.Despawn(dead);
            buffer.Despawn(dead);
            buffer.Despawn(elsewhere);
            buffer.Despawn(dead);

            _ = Assert.Throws<InvalidOperationException>(buffer.Playback);

            Assert.Equal(2, buffer.LastPlaybackSkippedCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Playback_WorldRefusesASpawn_ReleasesItsReservationAndRollsForward()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world);
            buffer.Set(target, new Health(2));
            Entity tooWide = buffer.Spawn(new Huge(1));
            Entity after = buffer.Spawn();
            buffer.Set(target, new Health(3));

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(buffer.Playback);

            Assert.Contains(Huge.Info.FullName, error.Message, StringComparison.Ordinal);
            Assert.Equal(2, world.Get<Health>(target).Value);
            Assert.Equal(tooWide.Generation + 1, CommandTestSupport.SlotGeneration(world, tooWide));
            Assert.Equal(after.Generation + 1, CommandTestSupport.SlotGeneration(world, after));
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
            Assert.Equal(0, buffer.CommandCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Playback_WorldRefusesASet_RollsForward()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world);
            Entity before = buffer.Spawn();
            buffer.Set(target, new Huge(1));
            Entity after = buffer.Spawn();

            _ = Assert.Throws<InvalidOperationException>(buffer.Playback);

            Assert.True(world.IsAlive(before));
            Assert.False(world.Has<Huge>(target));
            Assert.Equal(1, world.Get<Health>(target).Value);
            Assert.Equal(after.Generation + 1, CommandTestSupport.SlotGeneration(world, after));
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Playback_OutOfMemory_ReleasesEachReservationOnceAndRollsForward()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (EcsWorld world = EntityTestSupport.NewWorld(failing))
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world);
            buffer.Set(target, new Health(2));

            // The first Position row needs a new chunk, which the allocator refuses.
            Entity failed = buffer.Spawn(new Position(1, 2));
            Entity after = buffer.Spawn(new Health(3));
            failing.FailNext = true;

            _ = Assert.ThrowsAny<OutOfMemoryException>(buffer.Playback);

            Assert.Equal(2, world.Get<Health>(target).Value);
            Assert.Equal(failed.Generation + 1, CommandTestSupport.SlotGeneration(world, failed));
            Assert.Equal(after.Generation + 1, CommandTestSupport.SlotGeneration(world, after));
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
            Assert.Equal(1, world.EntityCount);
            Assert.Equal(0, buffer.CommandCount);
            StructuralSupport.AssertDense(world);
        }

        tracking.ThrowIfLeaks();
    }

    private static int Enumerate(Query query)
    {
        int chunks = 0;
        foreach (ChunkView chunk in query)
        {
            chunks += chunk.Count > 0 ? 1 : 0;
        }

        return chunks;
    }

    private static uint[] TicksOf(EcsWorld world, Entity entity)
    {
        EntityRecord record = StructuralSupport.Location(world, entity);
        Archetype archetype = world.Archetypes[record.Archetype];
        return [.. archetype.Chunks.GetChanged(record.Chunk), .. archetype.Chunks.GetAdded(record.Chunk)];
    }
}

/// <summary>A component that stores an entity, as games store references to other entities.</summary>
internal struct Link(Entity target) : IComponent
{
    public Entity Target = target;

    public static ComponentInfo Info { get; } = EntityComponents.InfoFor(typeof(Link).FullName!);
}
