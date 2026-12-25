using System;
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

    /// <summary>Works out the constants of a retained draw. Pure; allocates nothing.</summary>
    /// <param name="worldToClip">The view's matrix.</param>
    /// <param name="draw">The draw. Its colour is sRGB with straight alpha, and 0 counts as white.</param>
    /// <returns>The constants. Each channel of the colour is worked out in <see cref="double"/> and rounded once.</returns>
    internal static SpritePushData Create(in Matrix3x2 worldToClip, in RetainedDraw2D draw)
    {
        uint color = draw.Color == 0 ? 0xFFFFFFFF : draw.Color;
        double alpha = (color & 0xFF) / 255.0;
        return new SpritePushData(worldToClip, draw.Transform, new ColorValue(Channel(24), Channel(16), Channel(8), (float)alpha));

        // The sRGB transfer function (IEC 61966-2-1), as in the shader.
        float Channel(int shift)
        {
            double encoded = ((color >> shift) & 0xFF) / 255.0;
            double linear = encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);
            return (float)(linear * alpha);
        }
    }
}
