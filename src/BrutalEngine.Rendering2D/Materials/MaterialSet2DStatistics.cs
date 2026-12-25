namespace BrutalEngine.Rendering2D.Materials;

/// <summary>What a <see cref="MaterialSet2D"/> has (docs/design/rendering2d-materials.md, section 1).</summary>
/// <remarks>
/// <c>default(MaterialSet2DStatistics)</c> is 0 in every property. An immutable value: any thread may use it. No member
/// allocates except the compiler-generated <c>ToString</c>.
/// </remarks>
public readonly record struct MaterialSet2DStatistics
{
    /// <summary>Gets the number of materials that aren't disposed.</summary>
    public int Materials { get; init; }

    /// <summary>Gets the number of shaders that aren't disposed, whether or not a material still uses a disposed one.</summary>
    public int Shaders { get; init; }
}
