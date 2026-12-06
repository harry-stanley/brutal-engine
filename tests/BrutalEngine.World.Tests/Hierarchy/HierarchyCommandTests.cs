using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Tests.Commands;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Hierarchy.HierarchyTestSupport;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary>
/// <see cref="CommandBuffer.SetParent"/> and <see cref="CommandBuffer.ClearParent"/> (docs/design/world.md, section 6):
/// applied at playback as the world's members apply them, with dead entities skipped, pending ones and cycles thrown
/// with the commands before them kept; and the hierarchy components refused when a spawn, set or remove is recorded.
/// </summary>
public sealed class HierarchyCommandTests
{
    /// <summary>Every recording member and argument position that takes a component type, for both hierarchy types.</summary>
    public static TheoryData<string, int, string> RecordRefusals
    {
        get
        {
            TheoryData<string, int, string> data = [];
            foreach (string type in new[] { nameof(Parent), nameof(Children) })
            {
                for (int arity = 1; arity <= 4; arity++)
                {
                    for (int position = 1; position <= arity; position++)
                    {
                        data.Add($"Spawn{arity}", position, type);
                        data.Add($"SpawnBatch{arity}", position, type);
                    }
                }

                data.Add("Set", 1, type);
                data.Add("Remove", 1, type);
            }

            return data;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetParentClearParent_AtPlayback(bool batching)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 4);
            (Entity parent, Entity child, Entity other, Entity grandchild) = (e[0], e[1], e[2], e[3]);
            using CommandBuffer buffer = new(world) { BatchingEnabled = batching };

            // Recording registers Parent and changes nothing else; a pending child placed earlier in the buffer works.
            buffer.SetParent(child, parent);
            buffer.SetParent(grandchild, child);
            Assert.True(world.Components.TryGetId<Parent>(out _));
            Assert.Equal(64, buffer.ByteCount);
            Assert.False(world.Has<Parent>(child));
            Entity reserved = buffer.Spawn(new Health(9));
            buffer.SetParent(reserved, parent);
            buffer.Playback();
            Assert.Equal([child, reserved], world.GetChildren(parent).ToArray());
            Assert.Equal([grandchild], world.GetChildren(child).ToArray());
            Assert.Equal(parent, world.Get<Parent>(reserved).Value);
            Assert.Equal(0, buffer.LastPlaybackSkippedCount);

            // Reparenting moves the child with its subtree; clearing a child without a parent does nothing.
            buffer.SetParent(child, other);
            buffer.ClearParent(reserved);
            buffer.ClearParent(other);
            Assert.Equal(32 + 24 + 24, buffer.ByteCount);
            buffer.Playback();
            Assert.Equal(other, world.Get<Parent>(child).Value);
            Assert.Equal([child], world.GetChildren(other).ToArray());
            Assert.False(world.Has<Children>(parent));
            Assert.False(world.Has<Parent>(reserved));
            Assert.False(world.Has<Parent>(other));
            Assert.Equal(child, world.Get<Parent>(grandchild).Value);
            Assert.Equal(0, buffer.LastPlaybackSkippedCount);
            Assert.Equal(9, world.Get<Health>(reserved).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void DeadEntities_AreSkipped_PendingParentThrows()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 3);
            (Entity parent, Entity child, Entity dead) = (e[0], e[1], e[2]);
            world.Despawn(dead);
            using CommandBuffer buffer = new(world);
            using CommandBuffer holder = new(world);
            Entity heldElsewhere = holder.Spawn();

            buffer.SetParent(dead, parent);
            buffer.SetParent(child, dead);
            buffer.ClearParent(dead);
            buffer.SetParent(child, parent);
            buffer.Playback();
            Assert.Equal(3, buffer.LastPlaybackSkippedCount);
            Assert.Equal([child], world.GetChildren(parent).ToArray());

            // A parent another buffer holds is misuse: the commands before it stay, the rest go with their reservations.
            buffer.ClearParent(child);
            buffer.SetParent(child, heldElsewhere);
            Entity discarded = buffer.Spawn();
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(buffer.Playback);
            Assert.Contains($"{heldElsewhere} is pending", error.Message, StringComparison.Ordinal);
            Assert.False(world.Has<Parent>(child));
            Assert.False(world.IsPending(discarded));
            Assert.False(world.IsAlive(discarded));
            Assert.True(world.IsPending(heldElsewhere));
            Assert.Equal(0, buffer.CommandCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("self", "can't be its own parent")]
    [InlineData("descendant", "is a descendant of")]
    [InlineData("too deep", "deeper than WorldOptions.MaxHierarchyDepth (3)")]
    public void Cycle_Throws_RollsForward(string kind, string message)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking, maxHierarchyDepth: 3))
        {
            // a <- b <- c is two levels deep; d <- dd is one, so d under c would put dd at depth 4.
            Entity[] e = SpawnMany(world, 7);
            (Entity a, Entity b, Entity c, Entity d, Entity dd, Entity x, Entity y) = (e[0], e[1], e[2], e[3], e[4], e[5], e[6]);
            world.SetParent(b, a);
            world.SetParent(c, b);
            world.SetParent(dd, d);
            Entity[] tree = [a, b, c, d, dd];
            string before = Snapshot(world, tree);
            using CommandBuffer buffer = new(world);

            buffer.Set(x, new Health(50));
            (Entity child, Entity parent) = kind switch
            {
                "self" => (b, b),
                "descendant" => (a, c),
                _ => (d, c),
            };
            buffer.SetParent(child, parent);
            Entity reserved = buffer.Spawn();
            buffer.Set(y, new Health(60));

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(buffer.Playback);
            Assert.Contains("CommandBuffer.Playback: ", error.Message, StringComparison.Ordinal);
            Assert.Contains(message, error.Message, StringComparison.Ordinal);
            Assert.Equal(50, world.Get<Health>(x).Value);
            Assert.Equal(6, world.Get<Health>(y).Value);
            Assert.False(world.IsPending(reserved));
            Assert.False(world.IsAlive(reserved));
            Assert.Equal(before, Snapshot(world, tree));
            Assert.Equal(0, buffer.CommandCount);

            // The buffer is empty and usable: the same change made legal applies.
            buffer.SetParent(d, b);
            buffer.Playback();
            Assert.Equal([c, d], world.GetChildren(b).ToArray());
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(RecordRefusals))]
    public void HierarchyComponents_RejectedAtRecord(string member, int position, string type)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world);
            int types = world.Components.Count;

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            {
                if (type == nameof(Parent))
                {
                    Record<Parent>(buffer, member, position, target);
                }
                else
                {
                    Record<Children>(buffer, member, position, target);
                }
            });

            string api = member.StartsWith("SpawnBatch", StringComparison.Ordinal) ? "SpawnBatch"
                : member.StartsWith("Spawn", StringComparison.Ordinal) ? "Spawn"
                : member;
            Assert.Contains($"CommandBuffer.{api}<BrutalEngine.World.Hierarchy.{type}>: ", error.Message, StringComparison.Ordinal);
            Assert.EndsWith("change them with CommandBuffer.SetParent and CommandBuffer.ClearParent.", error.Message, StringComparison.Ordinal);
            Assert.Equal(0, buffer.CommandCount);
            Assert.Equal(0, buffer.ByteCount);
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
            Assert.Equal(types, world.Components.Count);
            buffer.Playback();
            Assert.Equal(1, world.EntityCount);
            Assert.False(world.Has<Parent>(target));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void HierarchyCheck_ComesBeforeArgumentChecks()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            using CommandBuffer buffer = new(world);
            var two = new Entity[2];

            // The same type twice, a length mismatch, an empty batch and a null entity all lose to the hierarchy check.
            _ = Assert.Throws<InvalidOperationException>(() => buffer.Spawn(default(Parent), default(Parent)));
            _ = Assert.Throws<InvalidOperationException>(() => buffer.SpawnBatch<Health, Children>([new Health(1)], [default], two));
            _ = Assert.Throws<InvalidOperationException>(() => buffer.SpawnBatch<Parent>([], []));
            _ = Assert.Throws<InvalidOperationException>(() => buffer.Set(Entity.Null, default(Parent)));
            _ = Assert.Throws<InvalidOperationException>(() => buffer.Remove<Children>(Entity.Null));
            Assert.Equal(0, buffer.ByteCount);
            Assert.Equal(0, CommandTestSupport.PendingCount(world));

            // Disposal comes first.
            buffer.Dispose();
            _ = Assert.Throws<ObjectDisposedException>(() => buffer.Spawn(default(Parent)));
            _ = Assert.Throws<ObjectDisposedException>(() => buffer.SpawnBatch<Children>([], []));
            _ = Assert.Throws<ObjectDisposedException>(() => buffer.Set(Entity.Null, default(Parent)));
            _ = Assert.Throws<ObjectDisposedException>(() => buffer.Remove<Parent>(Entity.Null));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("SetParent")]
    [InlineData("ClearParent")]
    public void HierarchyRecords_Misuse_ThrowsInOrderAndRecordsNothing(string member)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity alive = world.Spawn(new Health(1));
            CommandBuffer buffer = new(world);
            try
            {
                // Null arguments, named, child first; nothing is recorded or registered.
                Assert.Equal("child", Assert.Throws<ArgumentException>(() => Record(buffer, member, Entity.Null, Entity.Null)).ParamName);
                Assert.Equal("child", Assert.Throws<ArgumentException>(() => Record(buffer, member, Entity.Null, alive)).ParamName);
                if (member == "SetParent")
                {
                    Assert.Equal("parent", Assert.Throws<ArgumentException>(() => Record(buffer, member, alive, Entity.Null)).ParamName);
                }

                Assert.Equal(0, buffer.ByteCount);
                Assert.False(world.Components.TryGetId<Parent>(out _));

                // The owner thread first, with the arguments null.
                WrongThreadException wrongThread = Assert.IsType<WrongThreadException>(
                    EntityTestSupport.RunOnOtherThread(() => Record(buffer, member, Entity.Null, Entity.Null)));
                Assert.Equal($"CommandBuffer.{member}", wrongThread.ApiName);

                // Then disposal, of the buffer and of its world, before the arguments.
                buffer.Dispose();
                Assert.Equal(typeof(CommandBuffer).FullName, Assert.Throws<ObjectDisposedException>(() => Record(buffer, member, Entity.Null, Entity.Null)).ObjectName);
            }
            finally
            {
                buffer.Dispose();
            }

            CommandBuffer orphan = new(world);
            world.Dispose();
            Assert.Equal(typeof(EcsWorld).FullName, Assert.Throws<ObjectDisposedException>(() => Record(orphan, member, Entity.Null, Entity.Null)).ObjectName);
            orphan.Dispose();
        }

        tracking.ThrowIfLeaks();
    }

    private static void Record(CommandBuffer buffer, string member, Entity child, Entity parent)
    {
        if (member == "SetParent")
        {
            buffer.SetParent(child, parent);
        }
        else
        {
            buffer.ClearParent(child);
        }
    }

    // Records the member with TH at the given position, the other positions filled with distinct ordinary types.
    private static void Record<TH>(CommandBuffer b, string member, int position, Entity target)
        where TH : unmanaged, IComponent
    {
        TH h = default;
        Health a = new(1);
        Position p = new(2, 3);
        Marker m = default;
        var es = new Entity[1];
        switch ((member, position))
        {
            case ("Spawn1", 1):
                _ = b.Spawn(h);
                break;
            case ("Spawn2", 1):
                _ = b.Spawn(h, a);
                break;
            case ("Spawn2", 2):
                _ = b.Spawn(a, h);
                break;
            case ("Spawn3", 1):
                _ = b.Spawn(h, a, p);
                break;
            case ("Spawn3", 2):
                _ = b.Spawn(a, h, p);
                break;
            case ("Spawn3", 3):
                _ = b.Spawn(a, p, h);
                break;
            case ("Spawn4", 1):
                _ = b.Spawn(h, a, p, m);
                break;
            case ("Spawn4", 2):
                _ = b.Spawn(a, h, p, m);
                break;
            case ("Spawn4", 3):
                _ = b.Spawn(a, p, h, m);
                break;
            case ("Spawn4", 4):
                _ = b.Spawn(a, p, m, h);
                break;
            case ("SpawnBatch1", 1):
                b.SpawnBatch<TH>([h], es);
                break;
            case ("SpawnBatch2", 1):
                b.SpawnBatch<TH, Health>([h], [a], es);
                break;
            case ("SpawnBatch2", 2):
                b.SpawnBatch<Health, TH>([a], [h], es);
                break;
            case ("SpawnBatch3", 1):
                b.SpawnBatch<TH, Health, Position>([h], [a], [p], es);
                break;
            case ("SpawnBatch3", 2):
                b.SpawnBatch<Health, TH, Position>([a], [h], [p], es);
                break;
            case ("SpawnBatch3", 3):
                b.SpawnBatch<Health, Position, TH>([a], [p], [h], es);
                break;
            case ("SpawnBatch4", 1):
                b.SpawnBatch<TH, Health, Position, Marker>([h], [a], [p], [m], es);
                break;
            case ("SpawnBatch4", 2):
                b.SpawnBatch<Health, TH, Position, Marker>([a], [h], [p], [m], es);
                break;
            case ("SpawnBatch4", 3):
                b.SpawnBatch<Health, Position, TH, Marker>([a], [p], [h], [m], es);
                break;
            case ("SpawnBatch4", 4):
                b.SpawnBatch<Health, Position, Marker, TH>([a], [p], [m], [h], es);
                break;
            case ("Set", 1):
                b.Set(target, h);
                break;
            case ("Remove", 1):
                b.Remove<TH>(target);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), $"{member} {position}", null);
        }
    }
}
