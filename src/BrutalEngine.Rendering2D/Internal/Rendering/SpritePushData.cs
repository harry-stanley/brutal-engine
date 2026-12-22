using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Internal.Rendering;

/// <summary>
/// The push constants of one sprite draw, as <c>sprite2d.slang</c> declares them: 64 bytes, for the vertex and fragment
/// stages (docs/design/rendering2d.md, section 4).
/// </summary>
/// <param name="WorldToClip">Offset 0: the view's matrix, world units to clip space.</param>
/// <param name="Model">
/// Offset 24: the draw's matrix, the instances' space to world units, applied before <paramref name="WorldToClip"/>. The
/// identity for sprites.
/// </param>
/// <param name="Color">Offset 48: linear and premultiplied; multiplies every colour. White (four ones) for sprites.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SpritePushData(Matrix3x2 WorldToClip, Matrix3x2 Model, ColorValue Color)
{
    /// <summary>The bytes of the push constants: what a device must offer to draw sprites.</summary>
    internal const int Size = 64;
}
