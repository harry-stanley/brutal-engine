using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace BrutalEngine.World.Transforms;

/// <summary>
/// An entity's 2D transform relative to its parent, or to the world for an entity without one (docs/design/world.md,
/// section 8, "2D transforms"): a position, a rotation and a scale, applied as scale, then rotation, then translation.
/// </summary>
/// <remarks>
/// <para>
/// A plain unmanaged component of 20 bytes on the BCL's <see cref="System.Numerics"/> types. Games write it; the world's
/// <see cref="TransformSystem"/>, pinned last in <see cref="ScheduleLabel.PostUpdate"/>, reads it to compute the
/// <see cref="WorldTransform2D"/> of an entity that has both components.
/// </para>
/// <para>
/// <c>default(LocalTransform2D)</c> has a zero <see cref="Scale"/>, which collapses every point onto
/// <see cref="Position"/>: start from <see cref="Identity"/> instead.
/// </para>
/// <para>
/// A mutable value type with no synchronisation: concurrent writes to one instance race. No member allocates.
/// </para>
/// </remarks>
public struct LocalTransform2D : IComponent
{
    /// <summary>The translation, applied last.</summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Components are plain mutable data with public fields (docs/design/world.md, section 3).")]
    public Vector2 Position;

    /// <summary>
    /// The rotation in radians, as <see cref="Matrix3x2.CreateRotation(float)"/> takes it, applied after the scale. A
    /// positive angle turns the +X axis towards +Y.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Components are plain mutable data with public fields (docs/design/world.md, section 3).")]
    public float Rotation;

    /// <summary>The scale along each axis, applied first.</summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Components are plain mutable data with public fields (docs/design/world.md, section 3).")]
    public Vector2 Scale;

    /// <summary>The identity transform: position (0, 0), rotation 0 and scale (1, 1).</summary>
    /// <value>
    /// The same value on every read, built from constants; its <see cref="ToMatrix"/> is
    /// <see cref="Matrix3x2.Identity"/>.
    /// </value>
    public static LocalTransform2D Identity => new() { Position = Vector2.Zero, Rotation = 0f, Scale = Vector2.One };

    /// <summary>The component's identity: stable id of <c>BrutalEngine.World.Transforms.LocalTransform2D</c>, schema version 1, data.</summary>
    static ComponentInfo IComponent.Info => new()
    {
        // FNV-1a 64 of the UTF-8 full name, as StableComponentId.FromFullName computes it (pinned by a test).
        StableId = new StableComponentId(0x43C78293474A8999UL),
        SchemaVersion = 1,
        FullName = "BrutalEngine.World.Transforms.LocalTransform2D",
        IsTag = false,
    };

    /// <summary>
    /// The transform as a matrix in the row-vector convention of <see cref="Matrix3x2"/>: scale, then rotation, then
    /// translation, that is <c>CreateScale(Scale) * CreateRotation(Rotation) * CreateTranslation(Position)</c>.
    /// </summary>
    /// <returns>
    /// The matrix that <see cref="Vector2.Transform(Vector2, Matrix3x2)"/> applies to a point: scale by 2 then
    /// translate by (10, 0) maps (1, 0) to (12, 0).
    /// </returns>
    public readonly Matrix3x2 ToMatrix() =>
        Matrix3x2.CreateScale(Scale) * Matrix3x2.CreateRotation(Rotation) * Matrix3x2.CreateTranslation(Position);
}
