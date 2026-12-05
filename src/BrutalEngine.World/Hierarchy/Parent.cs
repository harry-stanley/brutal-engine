namespace BrutalEngine.World.Hierarchy;

/// <summary>
/// An entity's parent in the world's hierarchy (docs/design/world.md, section 8). Engine-managed: the world adds,
/// replaces and removes it in <see cref="EcsWorld.SetParent"/> and <see cref="EcsWorld.ClearParent"/>, together with
/// the parent's <see cref="Children"/>.
/// </summary>
/// <remarks>
/// <para>
/// Read it as any component: <c>EcsWorld.Has</c>, <c>Get</c> and <c>TryGet</c>, and query <c>Read</c>, <c>With</c>,
/// <c>Without</c>, <c>Changed</c> and <c>Added</c> terms. Its <c>Changed</c> tick moves when the entity is re-parented.
/// <c>EcsWorld.Add</c>, <c>Set</c>, <c>Remove</c>, <c>Write</c> and the typed <c>Spawn</c>s
/// throw <see cref="System.InvalidOperationException"/> for it, and so do <c>QueryBuilder.Build</c> for a
/// <c>Write</c> or <c>OptionalWrite</c> term on it and <c>SystemBuilder.Writes</c> when a system declares it.
/// </para>
/// <para>
/// Immutable and safe to read from any thread. <c>default(Parent)</c> has a <see cref="Value"/> of
/// <see cref="Entity.Null"/> and never describes a relationship. No member allocates.
/// </para>
/// </remarks>
public readonly struct Parent : IComponent
{
    /// <summary>Creates the component naming <paramref name="value"/> as the parent.</summary>
    /// <param name="value">The parent entity.</param>
    internal Parent(Entity value) => Value = value;

    /// <summary>The parent entity.</summary>
    public Entity Value { get; }

    /// <summary>The component's identity: stable id of <c>BrutalEngine.World.Hierarchy.Parent</c>, schema version 1, data.</summary>
    static ComponentInfo IComponent.Info => new()
    {
        // FNV-1a 64 of the UTF-8 full name, as StableComponentId.FromFullName computes it (pinned by a test).
        StableId = new StableComponentId(0x45FFB29B5A67477AUL),
        SchemaVersion = 1,
        FullName = "BrutalEngine.World.Hierarchy.Parent",
        IsTag = false,
    };
}
