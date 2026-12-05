namespace BrutalEngine.World.Hierarchy;

/// <summary>
/// Marks an entity that has children in the world's hierarchy, and locates its children list (docs/design/world.md,
/// section 8). Engine-managed: an entity gains it with its first child and loses it with its last, in
/// <see cref="EcsWorld.SetParent"/> and <see cref="EcsWorld.ClearParent"/>.
/// </summary>
/// <remarks>
/// <para>
/// The list lives outside the chunks, in a slab the world owns, because its length varies; this component holds only
/// internal fields that locate it. Read the children with <see cref="EcsWorld.GetChildren"/>. The component can be
/// tested and filtered on as any other: <c>EcsWorld.Has</c>, and query <c>With</c>, <c>Without</c>, <c>Changed</c>
/// and <c>Added</c> terms. Its <c>Changed</c> tick moves whenever the list changes.
/// <c>EcsWorld.Add</c>, <c>Set</c>, <c>Remove</c>, <c>Write</c> and the typed <c>Spawn</c>s throw
/// <see cref="System.InvalidOperationException"/> for it, and so do <c>QueryBuilder.Build</c> for a <c>Write</c> or
/// <c>OptionalWrite</c> term on it and <c>SystemBuilder.Writes</c> when a system declares it.
/// </para>
/// <para>Immutable and safe to read from any thread. No member allocates.</para>
/// </remarks>
public readonly struct Children : IComponent
{
    /// <summary>Creates the component for a list.</summary>
    /// <param name="start">The first slot of the list's range in the world's children slab.</param>
    /// <param name="count">The number of children, from 1 to the range's capacity.</param>
    /// <param name="sizeClass">The range's capacity class: it holds <c>2^sizeClass</c> children.</param>
    internal Children(int start, int count, int sizeClass)
    {
        Start = start;
        Count = count;
        SizeClass = sizeClass;
    }

    /// <summary>The first slot of the list's range in the world's children slab.</summary>
    internal int Start { get; }

    /// <summary>The number of children, in insertion order from <see cref="Start"/>.</summary>
    internal int Count { get; }

    /// <summary>The range's capacity class: it holds <c>2^SizeClass</c> children.</summary>
    internal int SizeClass { get; }

    /// <summary>The component's identity: stable id of <c>BrutalEngine.World.Hierarchy.Children</c>, schema version 1, data.</summary>
    static ComponentInfo IComponent.Info => new()
    {
        // FNV-1a 64 of the UTF-8 full name, as StableComponentId.FromFullName computes it (pinned by a test).
        StableId = new StableComponentId(0xAD0C9C13904229ADUL),
        SchemaVersion = 1,
        FullName = "BrutalEngine.World.Hierarchy.Children",
        IsTag = false,
    };
}
