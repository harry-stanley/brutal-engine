using System;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay.Tests.Gpu;

/// <summary>
/// What <see cref="GoldenFrame.Render"/> draws into: a <see cref="GoldenFrame.Width"/> x
/// <see cref="GoldenFrame.Height"/> texture of <paramref name="Format"/>, cleared to <paramref name="ClearValue"/>, of
/// which the overlay is given the top-left <paramref name="Width"/> x <paramref name="Height"/> pixels.
/// </summary>
internal readonly record struct GoldenTarget(TextureFormat Format, int Width, int Height, ColorValue ClearValue)
{
    /// <summary>The golden frames' clear colour, as stored 8-bit values.</summary>
    public static readonly (byte R, byte G, byte B) Background = (24, 40, 56);

    /// <summary>The whole texture, cleared to <see cref="Background"/>.</summary>
    public static GoldenTarget Full(TextureFormat format) => Sized(format, GoldenFrame.Width, GoldenFrame.Height, Background);

    /// <summary>
    /// A target of <paramref name="width"/> x <paramref name="height"/> pixels, cleared so the texture stores
    /// <paramref name="clear"/> whatever the format: an sRGB target's clear value is linear, so it is decoded first.
    /// </summary>
    public static GoldenTarget Sized(TextureFormat format, int width, int height, (byte R, byte G, byte B) clear) =>
        IsSrgb(format)
            ? new(format, width, height, new ColorValue(Decode(clear.R), Decode(clear.G), Decode(clear.B), 1))
            : new(format, width, height, new ColorValue(clear.R / 255f, clear.G / 255f, clear.B / 255f, 1));

    /// <summary>Whether the target's format stores sRGB-encoded colour.</summary>
    public static bool IsSrgb(TextureFormat format) => format is TextureFormat.Rgba8UnormSrgb or TextureFormat.Bgra8UnormSrgb;

    // The exact sRGB transfer function, encoded byte to linear.
    private static float Decode(byte value)
    {
        double c = value / 255.0;
        return (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
    }
}
