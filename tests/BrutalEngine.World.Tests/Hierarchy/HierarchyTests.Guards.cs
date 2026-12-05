using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Hierarchy.HierarchyTestSupport;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary>
/// Direct writes of the hierarchy components, and declared write access to them, are refused (docs/design/world.md,
/// section 8, "Both sides change together").
/// </summary>
public sealed partial class HierarchyTests
{
    /// <summary>A direct member, the hierarchy component it names, and the member name the message starts with.</summary>
    public static TheoryData<string, string, string> DirectWrites => new()
    {
        { "Add", nameof(Parent), "EcsWorld.Add" },
        { "Add", nameof(Children), "EcsWorld.Add" },
        { "Set", nameof(Parent), "EcsWorld.Set" },
        { "Set", nameof(Children), "EcsWorld.Set" },
        { "Remove", nameof(Parent), "EcsWorld.Remove" },
        { "Remove", nameof(Children), "EcsWorld.Remove" },
        { "Write", nameof(Parent), "EcsWorld.Write" },
        { "Write", nameof(Children), "EcsWorld.Write" },
        { "Ref.Set", nameof(Parent), "EcsWorld.Set" },
        { "Spawn1", nameof(Parent), "EcsWorld.Spawn" },
        { "Spawn2 second", nameof(Children), "EcsWorld.Spawn" },
        { "Spawn2 first", nameof(Parent), "EcsWorld.Spawn" },
        { "Spawn3 third", nameof(Parent), "EcsWorld.Spawn" },
        { "Spawn3 second", nameof(Children), "EcsWorld.Spawn" },
        { "Spawn3 first", nameof(Parent), "EcsWorld.Spawn" },
        { "Spawn4 fourth", nameof(Children), "EcsWorld.Spawn" },
        { "Spawn4 third", nameof(Parent), "EcsWorld.Spawn" },
        { "Spawn4 second", nameof(Children), "EcsWorld.Spawn" },
        { "Spawn4 first", nameof(Parent), "EcsWorld.Spawn" },
    };

    /// <summary>A query term on a hierarchy component that <c>Build</c> refuses, and the term's name in the message.</summary>
    public static TheoryData<string, string> WriteTerms => new()
    {
        { "Write", nameof(Parent) },
        { "Write", nameof(Children) },
        { "OptionalWrite", nameof(Parent) },
        { "OptionalWrite", nameof(Children) },
    };

    [Theory]
    [MemberData(nameof(DirectWrites))]
    public void DirectWrites_Throw(string member, string component, string apiName)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            // The child has both components, so a missing component can't be why the call fails; Entity.Null as the
            // target shows the check comes before the entity's.
            Entity[] e = SpawnMany(world, 3);
            world.SetParent(e[1], e[0]);
            world.SetParent(e[2], e[1]);
            int entities = world.EntityCount;
            string before = Snapshot(world, e);
            Entity target = member.StartsWith("Ref", StringComparison.Ordinal) ? e[1] : Entity.Null;

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
                () => DirectWrite(world, member, component == nameof(Parent), target));

            string fullName = component == nameof(Parent) ? typeof(Parent).FullName! : typeof(Children).FullName!;
            Assert.StartsWith($"{apiName}<{fullName}>: the hierarchy components are engine-managed", exception.Message, StringComparison.Ordinal);
            Assert.Equal(before, Snapshot(world, e));
            Assert.Equal(entities, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void DirectWrites_OnAFreshWorld_RegisterNothing()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(1));
            int types = world.Components.Count;
            Assert.Throws<InvalidOperationException>(() => world.Add(entity, default(Parent)));
            Assert.Throws<InvalidOperationException>(() => world.Set(entity, default(Children)));
            Assert.Throws<InvalidOperationException>(() => world.Spawn(new Health(2), default(Parent)));
            Assert.Equal(types, world.Components.Count);
            Assert.Equal(1, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void DirectWrites_GuardOrder_DisposalThenAccessThenHierarchy()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        EcsWorld world = NewWorld(tracking);
        Entity[] e = SpawnMany(world, 2);
        world.SetParent(e[1], e[0]);

        // Inside a system: a Write without write access fails on access; with it, on the hierarchy rule. A Set from a
        // non-exclusive system fails on exclusivity first.
        Exception? undeclared = RunInSystem(world, b => b.Reads<Parent>(), w => w.Write<Parent>(Entity.Null));
        Exception? declared = RunInSystem(world, b => b.Writes<Parent>(), w => w.Write<Parent>(Entity.Null));
        Exception? notExclusive = RunInSystem(world, b => b.Writes<Parent>(), w => w.Set(Entity.Null, default(Parent)));
        Assert.Contains("didn't declare write access", Assert.IsType<InvalidOperationException>(undeclared).Message, StringComparison.Ordinal);
        Assert.Contains("engine-managed", Assert.IsType<InvalidOperationException>(declared).Message, StringComparison.Ordinal);
        Assert.Contains("isn't exclusive", Assert.IsType<InvalidOperationException>(notExclusive).Message, StringComparison.Ordinal);

        world.Dispose();
        tracking.ThrowIfLeaks();
        Assert.Throws<ObjectDisposedException>(() => world.Add(e[1], default(Parent)));
        Assert.Throws<ObjectDisposedException>(() => world.Write<Children>(e[0]));
        Assert.Throws<ObjectDisposedException>(() => world.Spawn(default(Parent)));
    }

    [Theory]
    [MemberData(nameof(WriteTerms))]
    public void WriteTerm_OnHierarchyComponent_ThrowsAtBuild(string term, string component)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            // A valid term first, so the check runs over every term rather than the first.
            QueryBuilder builder = world.Query().Read<Health>();
            bool parent = component == nameof(Parent);
            _ = (term, parent) switch
            {
                ("Write", true) => builder.Write<Parent>(),
                ("Write", false) => builder.Write<Children>(),
                (_, true) => builder.OptionalWrite<Parent>(),
                _ => builder.OptionalWrite<Children>(),
            };

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(builder.Build);
            string fullName = parent ? typeof(Parent).FullName! : typeof(Children).FullName!;
            Assert.StartsWith($"QueryBuilder.Build: {term}<{fullName}>: the hierarchy components are engine-managed", exception.Message, StringComparison.Ordinal);

            // Nothing was built: the builder fails the same way again.
            Assert.Throws<InvalidOperationException>(builder.Build);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ReadTerms_OnHierarchyComponents_Build()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = NewWorld(tracking))
        {
            Entity[] e = SpawnMany(world, 2);
            world.SetParent(e[1], e[0]);
            using Query parents = world.Query().Read<Parent>().Changed<Parent>().Added<Parent>().Build();
            using Query children = world.Query().With<Children>().Changed<Children>().Build();
            using Query optional = world.Query().Write<Health>().OptionalRead<Children>().Without<Parent>().Build();
            Assert.Equal(1, parents.CountEntities());
            Assert.Equal(1, children.CountEntities());
            Assert.Equal(1, optional.CountEntities());
        }

        tracking.ThrowIfLeaks();
    }

    private static void DirectWrite(EcsWorld world, string member, bool parent, Entity target)
    {
        (Health h, Position p, Marker m) = (new Health(9), new Position(9, 9), default);
        (Parent pa, Children ch) = (default, default);
        _ = (member, parent) switch
        {
            ("Add", true) => Do(() => world.Add(target, pa)),
            ("Add", false) => Do(() => world.Add(target, ch)),
            ("Set", true) => Do(() => world.Set(target, pa)),
            ("Set", false) => Do(() => world.Set(target, ch)),
            ("Remove", true) => world.Remove<Parent>(target),
            ("Remove", false) => world.Remove<Children>(target),
            ("Write", true) => Do(() => world.Write<Parent>(target)),
            ("Write", false) => Do(() => world.Write<Children>(target)),
            ("Ref.Set", _) => Do(() => world.Ref(target).Set(pa)),
            ("Spawn1", _) => Do(() => world.Spawn(pa)),
            ("Spawn2 second", _) => Do(() => world.Spawn(h, ch)),
            ("Spawn2 first", _) => Do(() => world.Spawn(pa, h)),
            ("Spawn3 third", _) => Do(() => world.Spawn(h, p, pa)),
            ("Spawn3 second", _) => Do(() => world.Spawn(h, ch, p)),
            ("Spawn3 first", _) => Do(() => world.Spawn(pa, h, p)),
            ("Spawn4 fourth", _) => Do(() => world.Spawn(h, p, m, ch)),
            ("Spawn4 third", _) => Do(() => world.Spawn(h, p, pa, m)),
            ("Spawn4 second", _) => Do(() => world.Spawn(h, ch, p, m)),
            _ => Do(() => world.Spawn(pa, h, p, m)),
        };
    }

    private static bool Do(Action action)
    {
        action();
        return true;
    }
}
