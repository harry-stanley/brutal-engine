using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace BrutalEngine.World.Transforms;

/// <summary>
/// An entity's 2D transform in world space (docs/design/world.md, section 8, "2D transforms"), which the world's
/// <see cref="TransformSystem"/>, pinned last in <see cref="ScheduleLabel.PostUpdate"/>, computes for an entity that
/// also has a <see cref="LocalTransform2D"/>: that transform's matrix, times the parent's world matrix when the entity
/// has a parent with both components (<see cref="TransformSystem"/> says when it writes).
/// </summary>
/// <remarks>
/// <para>
/// A plain unmanaged component of 24 bytes holding one <see cref="Matrix3x2"/> in its row-vector convention:
/// <see cref="Vector2.Transform(Vector2, Matrix3x2)"/> with <see cref="Matrix"/> maps a point from the entity's local
/// space to world space. <c>default(WorldTransform2D)</c> holds the zero matrix, not the identity.
/// </para>
/// <para>
/// A mutable value type with no synchronisation: concurrent writes to one instance race. No member allocates.
/// </para>
/// </remarks>
public struct WorldTransform2D : IComponent
{
    /// <summary>The local-to-world matrix.</summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Components are plain mutable data with public fields (docs/design/world.md, section 3).")]
    public Matrix3x2 Matrix;

    /// <summary>The component's identity: stable id of <c>BrutalEngine.World.Transforms.WorldTransform2D</c>, schema version 1, data.</summary>
    static ComponentInfo IComponent.Info => new()
    {
        // FNV-1a 64 of the UTF-8 full name, as StableComponentId.FromFullName computes it (pinned by a test).
        StableId = new StableComponentId(0x4B74F42757E8CD68UL),
        SchemaVersion = 1,
        FullName = "BrutalEngine.World.Transforms.WorldTransform2D",
        IsTag = false,
    };
}
