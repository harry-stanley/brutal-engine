using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Entities;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// Access enforcement while a schedule runs (docs/design/world.md, sections 7 and 11): random access needs declared
/// access, structural calls need an exclusive system, and outside a system's run nothing is restricted.
/// </summary>
public sealed class SystemAccessTests
{
    /// <summary>A random-access member, what the system declares, and the access the message must name.</summary>
    public static TheoryData<string, string, string> UndeclaredAccess => new()
    {
        { "Has", "none", "read" },
        { "Get", "none", "read" },
        { "TryGet", "none", "read" },
        { "Get", "reads other", "read" },
        { "Write", "none", "write" },
        { "Write", "reads", "write" },
        { "Write", "query read", "write" },
        { "Set", "exclusive reads", "write" },
    };

    /// <summary>A random-access member and a declaration that permits it.</summary>
    public static TheoryData<string, string> DeclaredAccess => new()
    {
        { "Has", "reads" },
        { "Get", "query read" },
        { "TryGet", "query with" },
        { "Get", "writes" },
        { "Write", "writes" },
        { "Write", "query write" },
        { "Set", "exclusive writes" },
    };

    /// <summary>The structural members, each needing an exclusive system.</summary>
    public static TheoryData<string> StructuralMembers => new()
    {
        "Spawn", "Spawn1", "Spawn2", "Spawn3", "Spawn4", "Despawn", "Add", "Set", "Remove", "Playback",
    };

    [Theory]
    [MemberData(nameof(UndeclaredAccess))]
    public void Undeclared_Throws(string member, string declaration, string access)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(5));
            uint changed = ChangedTick(world, entity);

            InvalidOperationException exception = RunExpectingFailure(world, declaration, w => Call(w, member, entity));

            Assert.Contains(
                $"EcsWorld.{member}<{typeof(Health).FullName}>: the running system 'S' didn't declare {access} access",
                exception.Message,
                StringComparison.Ordinal);
            Assert.Equal(5, world.Get<Health>(entity).Value);
            Assert.Equal(changed, ChangedTick(world, entity));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(DeclaredAccess))]
    public void Declared_Allowed(string member, string declaration)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(5));
            bool ran = false;
            Schedule schedule = Single(world, declaration, w =>
            {
                Call(w, member, entity);
                ran = true;
            });

            schedule.Run(TimeSpan.Zero);

            Assert.True(ran);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("Has", "none", "read")]
    [InlineData("Get", "none", "read")]
    [InlineData("TryGet", "none", "read")]
    [InlineData("Write", "none", "write")]
    [InlineData("Set", "exclusive reads", "write")]
    public void Undeclared_NullEntity_AccessCheckWins(string member, string declaration, string access)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            InvalidOperationException exception = RunExpectingFailure(world, declaration, w => Call(w, member, Entity.Null));

            Assert.Contains($"EcsWorld.{member}<{typeof(Health).FullName}>: the running system 'S' didn't declare {access} access", exception.Message, StringComparison.Ordinal);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Set_NonExclusiveWithoutWrites_ExclusivityCheckWins()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(5));

            InvalidOperationException exception = RunExpectingFailure(world, "none", w => w.Set(entity, new Health(9)));

            Assert.Contains("EcsWorld.Set: the running system 'S' isn't exclusive", exception.Message, StringComparison.Ordinal);
            Assert.Equal(5, world.Get<Health>(entity).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(StructuralMembers))]
    public void NonExclusiveStructural_Throws(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(5));
            using CommandBuffer buffer = new(world);
            _ = buffer.Spawn(new Position(1, 2));
            int archetypes = world.ArchetypeCount;

            InvalidOperationException exception = RunExpectingFailure(world, "writes", w => Structural(w, member, entity, buffer));

            Assert.Contains("the running system 'S' isn't exclusive", exception.Message, StringComparison.Ordinal);
            Assert.Equal(1, world.EntityCount);
            Assert.Equal(archetypes, world.ArchetypeCount);
            Assert.Equal(1, buffer.CommandCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(StructuralMembers))]
    public void ExclusiveStructural_Allowed(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(5));
            using CommandBuffer buffer = new(world);
            _ = buffer.Spawn(new Position(1, 2));
            bool ran = false;
            Schedule schedule = Single(world, "exclusive writes", w =>
            {
                Structural(w, member, entity, buffer);
                ran = true;
            });

            schedule.Run(TimeSpan.Zero);

            Assert.True(ran);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OutsideRun_Unrestricted()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            Entity entity = world.Spawn(new Health(5));
            Schedule schedule = new(world, ScheduleLabel.Update);
            InvalidCastException failure = new("system failed");
            bool fail = false;
            schedule.Add(
                new TestSystem(run: (in SystemContext c) =>
                {
                    c.Commands.Set(entity, new Health(6));
                    if (fail)
                    {
                        throw failure;
                    }
                }),
                Options("Recorder"));
            schedule.AddSyncPoint(Options("Sync", after: ["Recorder"]));

            // Before any run, after one (whose sync point and end played the non-exclusive buffer), and after a throw.
            AllMembers(world, entity);
            schedule.Run(TimeSpan.Zero);
            AllMembers(world, entity);
            fail = true;
            _ = Assert.Throws<InvalidCastException>(() => schedule.Run(TimeSpan.Zero));
            AllMembers(world, entity);

            Assert.Equal(6, world.Get<Health>(entity).Value);
        }

        tracking.ThrowIfLeaks();
    }

    private static void AllMembers(EcsWorld world, Entity entity)
    {
        Assert.True(world.Has<Health>(entity));
        Assert.True(world.TryGet(entity, out Health _));
        world.Write<Position>(world.Spawn(new Position(0, 0))).X = 1;
        world.Set(entity, world.Get<Health>(entity));
        world.Add(entity, new Marker());
        Assert.True(world.Remove<Marker>(entity));
        world.Despawn(world.Spawn());
    }

    private static Schedule Single(EcsWorld world, string declaration, Action<EcsWorld> action)
    {
        Schedule schedule = new(world, ScheduleLabel.Update);
        schedule.Add(new TestSystem(b => Declare(b, declaration), (in SystemContext c) => action(c.World)), Options("S"));
        return schedule;
    }

    private static InvalidOperationException RunExpectingFailure(EcsWorld world, string declaration, Action<EcsWorld> action)
    {
        InvalidOperationException? failure = null;
        Schedule schedule = Single(world, declaration, w =>
        {
            try
            {
                action(w);
            }
            catch (InvalidOperationException exception)
            {
                failure = exception;
            }
        });

        schedule.Run(TimeSpan.Zero);
        return Assert.IsType<InvalidOperationException>(failure);
    }

    private static void Declare(SystemBuilder builder, string declaration)
    {
        switch (declaration)
        {
            case "none":
                break;
            case "reads":
                _ = builder.Reads<Health>();
                break;
            case "reads other":
                _ = builder.Reads<Position>();
                break;
            case "writes":
                _ = builder.Writes<Health>();
                break;
            case "query read":
                _ = builder.Query().Read<Health>().Build();
                break;
            case "query with":
                // With declares no access: TryGet still needs a read, which this system gets from Reads.
                _ = builder.Reads<Health>().Query().With<Health>().Build();
                break;
            case "query write":
                _ = builder.Query().Write<Health>().Build();
                break;
            case "exclusive reads":
                _ = builder.Exclusive().Reads<Health>();
                break;
            case "exclusive writes":
                _ = builder.Exclusive().Writes<Health>();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(declaration), declaration, "Not a declaration.");
        }
    }

    private static void Call(EcsWorld world, string member, Entity entity)
    {
        switch (member)
        {
            case "Has":
                _ = world.Has<Health>(entity);
                break;
            case "Get":
                _ = world.Get<Health>(entity);
                break;
            case "TryGet":
                _ = world.TryGet(entity, out Health _);
                break;
            case "Write":
                world.Write<Health>(entity).Value = 9;
                break;
            case "Set":
                world.Set(entity, new Health(9));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a random-access member.");
        }
    }

    private static void Structural(EcsWorld world, string member, Entity entity, CommandBuffer buffer)
    {
        switch (member)
        {
            case "Spawn":
                _ = world.Spawn();
                break;
            case "Spawn1":
                _ = world.Spawn(new Payload(1));
                break;
            case "Spawn2":
                _ = world.Spawn(new Payload(1), new Marker());
                break;
            case "Spawn3":
                _ = world.Spawn(new Payload(1), new Marker(), new Position(1, 1));
                break;
            case "Spawn4":
                _ = world.Spawn(new Payload(1), new Marker(), new Position(1, 1), new Health(1));
                break;
            case "Despawn":
                world.Despawn(entity);
                break;
            case "Add":
                world.Add(entity, new Position(1, 1));
                break;
            case "Set":
                world.Set(entity, new Health(9));
                break;
            case "Remove":
                _ = world.Remove<Health>(entity);
                break;
            case "Playback":
                buffer.Playback();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a structural member.");
        }
    }

    private static uint ChangedTick(EcsWorld world, Entity entity)
    {
        // Health is the archetype's only column.
        EntityRecord record = world.Entities.Validate(entity);
        return world.Archetypes[record.Archetype].Chunks.GetChanged(record.Chunk)[0];
    }
}
