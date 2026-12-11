using System.Numerics;
using System.Runtime.InteropServices;

namespace SpriteStress.Rendering;

/// <summary>
/// One sprite as the sprite shader reads it, per instance (<c>Shaders/sprite.slang</c>): 32 bytes, the world matrix's
/// three rows at offsets 0, 8 and 16, the packed tint at 24, then 4 reserved bytes.
/// </summary>
/// <param name="world">The sprite's world matrix (<c>WorldTransform2D.Matrix</c>).</param>
/// <param name="rgba">The sprite's tint as 8-bit sRGB channels packed <c>0xRRGGBBAA</c> (<c>SpriteTint.Rgba</c>).</param>
/// <remarks>A plain value: no member allocates.</remarks>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct SpriteInstance(Matrix3x2 world, uint rgba)
{
    /// <summary>The instance's size in bytes: the vertex buffer's stride.</summary>
    public const int Size = 32;

    /// <summary>The world matrix, in its row-vector convention.</summary>
    public readonly Matrix3x2 World = world;

    /// <summary>The tint, packed <c>0xRRGGBBAA</c>.</summary>
    public readonly uint Rgba = rgba;

    /// <summary>Always 0: written, so every byte the GPU reads is defined.</summary>
    public readonly uint Reserved;
}
