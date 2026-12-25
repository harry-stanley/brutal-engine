namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// How a 2D material's output combines with what is already in the render target
/// (docs/design/rendering2d-materials.md, sections 1 and 3).
/// </summary>
/// <remarks>
/// The output is linear colour with premultiplied alpha. <see cref="PremultipliedAlpha"/> is
/// <c>default(MaterialBlend)</c>. Nothing public makes materials yet, and nothing draws them. The values are fixed: new
/// members are only ever added, never renumbered.
/// </remarks>
public enum MaterialBlend
{
    /// <summary>The default (value 0): the output covers the target by its alpha, as sprites do.</summary>
    PremultipliedAlpha = 0,

    /// <summary>The output is added to the target, for light such as fire and glows; its alpha hides nothing.</summary>
    Additive = 1,

    /// <summary>The output replaces the target, whatever its alpha.</summary>
    Opaque = 2,
}
