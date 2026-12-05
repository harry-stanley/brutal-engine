using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// The system builder (docs/design/world.md, section 7, "Access and conflicts"): the access set from query terms and
/// declarations, exclusivity, the end of configuration, and the owner-thread and disposal checks.
/// </summary>
public sealed class SystemBuilderTests
{
    /// <summary>The public members, for the misuse rows.</summary>
    public static TheoryData<string> Members => new() { "Query", "Reads", "Writes", "Exclusive" };

    [Fact]
    public void AccessSet_FromQueriesAndDeclarations()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);
            _ = builder.Query().Read<Position>().Without<Health>();
            _ = builder.Query().With<Marker>().OptionalWrite<Payload>();
            _ = builder.Reads<Huge>();

            builder.Complete();

            // Without<Health> and With<Marker> are neither reads nor writes.
            Dictionary<int, bool> expected = new()
            {
                [SystemTestSupport.IdOf<Position>(world)] = false,
                [SystemTestSupport.IdOf<Payload>(world)] = true,
                [SystemTestSupport.IdOf<Huge>(world)] = false,
            };
            Assert.Equal(expected, builder.Access);
            Assert.False(builder.IsExclusive);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("Read", "read")]
    [InlineData("OptionalRead", "read")]
    [InlineData("Changed", "read")]
    [InlineData("Added", "read")]
    [InlineData("Write", "write")]
    [InlineData("OptionalWrite", "write")]
    [InlineData("With", "none")]
    [InlineData("Without", "none")]
    public void AccessSet_QueryTerm_MapsToAccess(string term, string expected)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);
            AddTerm(builder.Query(), term);

            builder.Complete();

            Assert.Equal(expected, Describe(builder.Access, SystemTestSupport.IdOf<Position>(world)));
            Assert.Equal(expected == "none" ? 0 : 1, builder.Access.Count);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("Write+Changed", "write")]
    [InlineData("Write+Added", "write")]
    [InlineData("With+Changed", "read")]
    [InlineData("Read+Added", "read")]
    public void AccessSet_CombinedTermsOnOneType_TakeTheStrongest(string terms, string expected)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);
            QueryBuilder query = builder.Query();
            foreach (string term in terms.Split('+'))
            {
                AddTerm(query, term);
            }

            builder.Complete();

            Assert.Equal(expected, Describe(builder.Access, SystemTestSupport.IdOf<Position>(world)));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("Reads", "Writes", "write")]
    [InlineData("Writes", "Reads", "write")]
    [InlineData("Reads", "Reads", "read")]
    [InlineData("Read", "Writes", "write")]
    [InlineData("Write", "Reads", "write")]
    [InlineData("Read", "Read", "read")]
    [InlineData("OptionalWrite", "Write", "write")]
    [InlineData("Write", "Read", "write")]
    public void AccessSet_SameTypeTwice_WriteWins(string first, string second, string expected)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);
            Declare(builder, first);
            Declare(builder, second);

            builder.Complete();

            Assert.Equal(expected, Describe(builder.Access, SystemTestSupport.IdOf<Position>(world)));
            Assert.Single(builder.Access);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void AccessSet_NothingDeclared_IsEmpty()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);

            builder.Complete();

            Assert.Empty(builder.Access);
            Assert.False(builder.IsExclusive);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Exclusive_Twice_IsExclusive()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);

            Assert.Same(builder, builder.Exclusive());
            Assert.Same(builder, builder.Exclusive());
            builder.Complete();

            Assert.True(builder.IsExclusive);
            Assert.Empty(builder.Access);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void ReadsAndWrites_RegisterTheType_AndReturnTheBuilder()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);

            Assert.Same(builder, builder.Reads<Position>());
            Assert.Same(builder, builder.Writes<Health>());

            Assert.True(world.Components.TryGetId<Position>(out _));
            Assert.True(world.Components.TryGetId<Health>(out _));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Query_ReturnsANewBuilderForTheWorld()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);

            QueryBuilder first = builder.Query();
            QueryBuilder second = builder.Query();

            Assert.NotSame(first, second);
            using Query query = first.Read<Position>().Build();
            Assert.Same(world, query.World);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void AccessSet_TermsAddedAfterComplete_DontCount()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);
            QueryBuilder query = builder.Query().Read<Position>();
            builder.Complete();

            _ = query.Write<Health>();

            Assert.Equal(new Dictionary<int, bool> { [SystemTestSupport.IdOf<Position>(world)] = false }, builder.Access);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Member_AfterComplete_Throws(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);
            _ = builder.Reads<Health>();
            builder.Complete();

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => Call(builder, member));

            Assert.Contains($"SystemBuilder.{member}: the system's Configure has returned or thrown", exception.Message, StringComparison.Ordinal);
            Assert.False(builder.IsExclusive);
            Assert.Equal(new Dictionary<int, bool> { [SystemTestSupport.IdOf<Health>(world)] = false }, builder.Access);
            Assert.False(world.Components.TryGetId<Position>(out _));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Member_OtherThread_Throws(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);

            Exception? failure = EntityTestSupport.RunOnOtherThread(() => Call(builder, member));

            WrongThreadException exception = Assert.IsType<WrongThreadException>(failure);
            Assert.Equal("SystemBuilder." + member, exception.ApiName);
            Assert.False(world.Components.TryGetId<Position>(out _));
            builder.Complete();
            Assert.False(builder.IsExclusive);
            Assert.Empty(builder.Access);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Member_OtherThreadAfterComplete_ThreadCheckWins(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            SystemBuilder builder = new(world);
            builder.Complete();

            Exception? failure = EntityTestSupport.RunOnOtherThread(() => Call(builder, member));

            Assert.Equal("SystemBuilder." + member, Assert.IsType<WrongThreadException>(failure).ApiName);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Member_WorldDisposed_Throws(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        EcsWorld world = SystemTestSupport.NewWorld(tracking);
        SystemBuilder builder = new(world);
        world.Dispose();

        ObjectDisposedException exception = Assert.Throws<ObjectDisposedException>(() => Call(builder, member));

        Assert.Equal(typeof(EcsWorld).FullName, exception.ObjectName);
        tracking.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Member_WorldDisposedAfterComplete_DisposalCheckWins(string member)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        EcsWorld world = SystemTestSupport.NewWorld(tracking);
        SystemBuilder builder = new(world);
        builder.Complete();
        world.Dispose();

        // Exact type: ObjectDisposedException derives from InvalidOperationException, which the completed check throws.
        ObjectDisposedException exception = Assert.Throws<ObjectDisposedException>(() => Call(builder, member));

        Assert.Equal(typeof(EcsWorld).FullName, exception.ObjectName);
        tracking.ThrowIfLeaks();
    }

    private static void Call(SystemBuilder builder, string member)
    {
        switch (member)
        {
            case "Query":
                _ = builder.Query();
                break;
            case "Reads":
                _ = builder.Reads<Position>();
                break;
            case "Writes":
                _ = builder.Writes<Position>();
                break;
            case "Exclusive":
                _ = builder.Exclusive();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a SystemBuilder member.");
        }
    }

    // A query term on Position, or a declaration (Reads/Writes) through the builder.
    private static void Declare(SystemBuilder builder, string declaration)
    {
        if (declaration == "Reads")
        {
            _ = builder.Reads<Position>();
        }
        else if (declaration == "Writes")
        {
            _ = builder.Writes<Position>();
        }
        else
        {
            AddTerm(builder.Query(), declaration);
        }
    }

    private static void AddTerm(QueryBuilder query, string term) => _ = term switch
    {
        "Read" => query.Read<Position>(),
        "Write" => query.Write<Position>(),
        "With" => query.With<Position>(),
        "Without" => query.Without<Position>(),
        "OptionalRead" => query.OptionalRead<Position>(),
        "OptionalWrite" => query.OptionalWrite<Position>(),
        "Changed" => query.Changed<Position>(),
        "Added" => query.Added<Position>(),
        _ => throw new ArgumentOutOfRangeException(nameof(term), term, "Not a query term."),
    };

    private static string Describe(IReadOnlyDictionary<int, bool> access, int component) =>
        !access.TryGetValue(component, out bool write) ? "none" : write ? "write" : "read";
}
