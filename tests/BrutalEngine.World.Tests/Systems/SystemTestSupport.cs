using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>Worlds and allocators for the system and schedule tests.</summary>
internal static class SystemTestSupport
{
    /// <summary>A fresh tracking allocator per test, so each test's leak check sees only its own blocks.</summary>
    public static TrackingAllocator NewTracking() => new(new HeapAllocator(), "Systems");

    /// <summary>A world over <paramref name="allocator"/> with the smallest chunks.</summary>
    public static EcsWorld NewWorld(INativeAllocator allocator) => EntityTestSupport.NewWorld(allocator);

    /// <summary>The dense id index of <typeparamref name="T"/> in <paramref name="world"/>, registering it if needed.</summary>
    public static int IdOf<T>(EcsWorld world)
        where T : unmanaged, IComponent => world.Components.Register<T>().Index;
}
