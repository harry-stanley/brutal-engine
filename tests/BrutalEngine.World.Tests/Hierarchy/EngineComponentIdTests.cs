using BrutalEngine.Core.Memory;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary>
/// The engine components implement <see cref="IComponent"/> by hand (docs/design/world.md, section 9, "Engine
/// components"): their info must be what the generator would emit, so it matches the registry's rules.
/// </summary>
public sealed class EngineComponentIdTests
{
    [Fact]
    public void MatchFromFullName()
    {
        ComponentInfo parent = HierarchyTestSupport.InfoOf<Parent>();
        ComponentInfo children = HierarchyTestSupport.InfoOf<Children>();

        // The names are written out, not taken from the types, so a renamed type fails here too.
        Assert.Equal("BrutalEngine.World.Hierarchy.Parent", typeof(Parent).FullName);
        Assert.Equal("BrutalEngine.World.Hierarchy.Children", typeof(Children).FullName);
        Assert.Equal(typeof(Parent).FullName, parent.FullName);
        Assert.Equal(typeof(Children).FullName, children.FullName);
        Assert.Equal(StableComponentId.FromFullName(parent.FullName), parent.StableId);
        Assert.Equal(StableComponentId.FromFullName(children.FullName), children.StableId);
        Assert.Equal(1u, parent.SchemaVersion);
        Assert.Equal(1u, children.SchemaVersion);
        Assert.False(parent.IsTag);
        Assert.False(children.IsTag);
    }

    [Fact]
    public void Register_AcceptsBoth_WithTheirSizes()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = HierarchyTestSupport.NewWorld(tracking))
        {
            ComponentType parent = world.Components.GetComponentType(world.Components.Register<Parent>());
            ComponentType children = world.Components.GetComponentType(world.Components.Register<Children>());
            Assert.Equal(8, parent.Size);
            Assert.Equal(12, children.Size);
            Assert.True(world.Components.TryGetId(StableComponentId.FromFullName("BrutalEngine.World.Hierarchy.Parent"), out ComponentId byStableId));
            Assert.Equal(parent.Id, byStableId);
        }

        tracking.ThrowIfLeaks();
    }
}
