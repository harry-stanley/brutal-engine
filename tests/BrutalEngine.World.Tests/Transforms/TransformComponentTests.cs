using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Hierarchy;
using BrutalEngine.World.Transforms;
using Xunit;

namespace BrutalEngine.World.Tests.Transforms;

/// <summary>
/// The 2D transform components (docs/design/world.md, section 8, "2D transforms"): their identity, the documented
/// sizes and fields, and the identity and default values.
/// </summary>
public sealed class TransformComponentTests
{
    [Fact]
    public void Identity_Sizes_Unmanaged()
    {
        LocalTransform2D identity = LocalTransform2D.Identity;

        Assert.Equal(Vector2.Zero, identity.Position);
        Assert.Equal(0f, identity.Rotation);
        Assert.Equal(Vector2.One, identity.Scale);
        Assert.Equal(Matrix3x2.Identity, identity.ToMatrix());

        // The sizes are hand-worked: Vector2 + float + Vector2 = 8 + 4 + 8, and Matrix3x2 is six floats.
        Assert.Equal(20, SizeOfUnmanaged<LocalTransform2D>());
        Assert.Equal(24, SizeOfUnmanaged<WorldTransform2D>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<LocalTransform2D>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<WorldTransform2D>());
    }

    [Fact]
    public void Identity_ChangedCopy_NextReadIsStillIdentity()
    {
        LocalTransform2D first = LocalTransform2D.Identity;
        first.Position = new Vector2(3f, 4f);
        first.Rotation = 1f;
        first.Scale = new Vector2(5f, 6f);

        LocalTransform2D second = LocalTransform2D.Identity;

        Assert.Equal(Vector2.Zero, second.Position);
        Assert.Equal(0f, second.Rotation);
        Assert.Equal(Vector2.One, second.Scale);
    }

    [Fact]
    public void Ids_MatchFromFullName()
    {
        ComponentInfo local = HierarchyTestSupport.InfoOf<LocalTransform2D>();
        ComponentInfo world = HierarchyTestSupport.InfoOf<WorldTransform2D>();

        // The names are written out, not taken from the types, so a renamed type fails here too.
        Assert.Equal("BrutalEngine.World.Transforms.LocalTransform2D", typeof(LocalTransform2D).FullName);
        Assert.Equal("BrutalEngine.World.Transforms.WorldTransform2D", typeof(WorldTransform2D).FullName);
        Assert.Equal(typeof(LocalTransform2D).FullName, local.FullName);
        Assert.Equal(typeof(WorldTransform2D).FullName, world.FullName);
        Assert.Equal(StableComponentId.FromFullName(local.FullName), local.StableId);
        Assert.Equal(StableComponentId.FromFullName(world.FullName), world.StableId);
        Assert.Equal(1u, local.SchemaVersion);
        Assert.Equal(1u, world.SchemaVersion);
        Assert.False(local.IsTag);
        Assert.False(world.IsTag);
    }

    [Fact]
    public void Ids_SameValueOnEveryRead()
    {
        Assert.Equal(HierarchyTestSupport.InfoOf<LocalTransform2D>(), HierarchyTestSupport.InfoOf<LocalTransform2D>());
        Assert.Equal(HierarchyTestSupport.InfoOf<WorldTransform2D>(), HierarchyTestSupport.InfoOf<WorldTransform2D>());
        Assert.NotEqual(
            HierarchyTestSupport.InfoOf<LocalTransform2D>().StableId,
            HierarchyTestSupport.InfoOf<WorldTransform2D>().StableId);
    }

    [Fact]
    public void Register_AcceptsBoth_WithTheirSizes()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = HierarchyTestSupport.NewWorld(tracking))
        {
            ComponentType local = world.Components.GetComponentType(world.Components.Register<LocalTransform2D>());
            ComponentType worldTransform = world.Components.GetComponentType(world.Components.Register<WorldTransform2D>());
            Assert.Equal(20, local.Size);
            Assert.Equal(24, worldTransform.Size);
            Assert.True(world.Components.TryGetId(StableComponentId.FromFullName("BrutalEngine.World.Transforms.LocalTransform2D"), out ComponentId localById));
            Assert.True(world.Components.TryGetId(StableComponentId.FromFullName("BrutalEngine.World.Transforms.WorldTransform2D"), out ComponentId worldById));
            Assert.Equal(local.Id, localById);
            Assert.Equal(worldTransform.Id, worldById);

            Entity entity = world.Spawn(LocalTransform2D.Identity, new WorldTransform2D { Matrix = Matrix3x2.CreateTranslation(1f, 2f) });
            Assert.Equal(Vector2.One, world.Get<LocalTransform2D>(entity).Scale);
            Assert.Equal(Matrix3x2.CreateTranslation(1f, 2f), world.Get<WorldTransform2D>(entity).Matrix);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Fields_AreExactlyTheDocumentedOnes()
    {
        Assert.Equal(
            ["Position:Vector2", "Rotation:Single", "Scale:Vector2"],
            InstanceFields<LocalTransform2D>());
        Assert.Equal(["Matrix:Matrix3x2"], InstanceFields<WorldTransform2D>());
    }

    [Fact]
    public void Default_HasZeroScaleAndZeroMatrix()
    {
        Assert.Equal(Vector2.Zero, default(LocalTransform2D).Scale);
        Assert.Equal(default, default(WorldTransform2D).Matrix);
        Assert.NotEqual(Matrix3x2.Identity, default(WorldTransform2D).Matrix);
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        LocalTransform2D transform = new() { Position = new Vector2(1f, 2f), Rotation = 0.5f, Scale = new Vector2(3f, 4f) };

        // Warm up, so the measured window contains no first-call work.
        float sum = Touch(transform);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            sum += Touch(transform);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.True(float.IsFinite(sum));
    }

    // Reads every member the components have: Identity, ToMatrix and both Infos.
    private static float Touch(LocalTransform2D transform)
    {
        ComponentInfo local = HierarchyTestSupport.InfoOf<LocalTransform2D>();
        ComponentInfo world = HierarchyTestSupport.InfoOf<WorldTransform2D>();
        return transform.ToMatrix().M31 + LocalTransform2D.Identity.Scale.X + local.FullName.Length + world.FullName.Length;
    }

    // The unmanaged constraint makes this a compile-time check that the type can be stored as a component.
    private static int SizeOfUnmanaged<T>()
        where T : unmanaged => Unsafe.SizeOf<T>();

    private static string[] InstanceFields<T>() =>
        [.. typeof(T)
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(f => f.Name + ":" + f.FieldType.Name)
            .Order(StringComparer.Ordinal)];
}
