using System;
using BrutalEngine.Core;
using BrutalEngine.Runtime.Imaging;

namespace BrutalEngine.Runtime.Splash;

/// <summary>
/// A logo the splash shows: straight-alpha RGBA pixels with sRGB-encoded colour, top row first
/// (docs/design/runtime.md section 5). Games make their own logos with <see cref="FromPng"/> or
/// <see cref="FromRgba"/>; the BRUTAL logo is built in.
/// </summary>
/// <remarks>
/// Immutable and thread-safe: the pixels are a private copy that nothing changes after creation. Width and height are at
/// most 8,192 each and <c>width x height</c> at most 16,777,216, the limits the PNG decoder applies.
/// </remarks>
public sealed class SplashLogo
{
    private readonly byte[] _rgba;

    private SplashLogo(int width, int height, byte[] rgba)
    {
        Width = width;
        Height = height;
        _rgba = rgba;
    }

    /// <summary>Gets the logo's width in pixels: 1 to 8,192.</summary>
    /// <remarks>Thread-safe. Doesn't allocate.</remarks>
    public int Width { get; }

    /// <summary>Gets the logo's height in pixels: 1 to 8,192.</summary>
    /// <remarks>Thread-safe. Doesn't allocate.</remarks>
    public int Height { get; }

    /// <summary>
    /// Gets the pixels: <c>Width x Height x 4</c> bytes in the order red, green, blue, alpha, sRGB-encoded with straight
    /// alpha, top row first. The splash renderer composites them once at load.
    /// </summary>
    internal ReadOnlySpan<byte> Rgba => _rgba;

    /// <summary>Decodes an 8-bit RGB or RGBA PNG into a logo with the engine's managed decoder.</summary>
    /// <param name="png">
    /// The PNG file's bytes, untrusted. Read during the call only; the logo keeps no reference to them.
    /// </param>
    /// <returns>
    /// The logo, the PNG's size; or the decoder's error unchanged: <c>Unsupported</c> for input over 64 MiB, a bit depth
    /// other than 8, a colour type other than 2 (RGB) or 6 (RGBA), interlacing, a side over 8,192 pixels, more than
    /// 16,777,216 pixels or an unknown critical chunk; <c>InvalidData</c> for any malformed signature, chunk, chunk order,
    /// header, zlib stream or row filter (docs/design/runtime.md section 5, "Decoding"). Each message names the rule.
    /// </returns>
    /// <remarks>
    /// Never throws for any input. Allocates the pixels (<c>width x height x 4</c> bytes, kept by the logo) and, while
    /// decoding, a copy of the image data and a buffer of the filtered rows. Thread-safe.
    /// </remarks>
    public static Result<SplashLogo> FromPng(ReadOnlySpan<byte> png)
    {
        Result<PngContainer> container = PngContainer.Read(png);
        if (container.TryGetError(out EngineError error))
        {
            return error;
        }

        Result<byte[]> rgba = PngDecoder.Decode(png, container.Value);
        if (rgba.TryGetError(out error))
        {
            return error;
        }

        // The decoder's array is new and not shared, so the logo owns it without a copy.
        PngHeader header = container.Value.Header;
        return new SplashLogo(header.Width, header.Height, rgba.Value);
    }

    /// <summary>Makes a logo from pixels already in memory.</summary>
    /// <param name="width">The width in pixels: 1 to 8,192.</param>
    /// <param name="height">The height in pixels: 1 to 8,192, with <c>width x height</c> at most 16,777,216.</param>
    /// <param name="rgba">
    /// Exactly <c>width x height x 4</c> bytes: red, green, blue, alpha per pixel, sRGB-encoded colour with straight (not
    /// premultiplied) alpha, top row first. Copied: later changes to the caller's memory don't affect the logo.
    /// </param>
    /// <returns>The logo.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="width"/> or <paramref name="height"/> is below 1 or over 8,192, or <c>width x height</c> is over
    /// 16,777,216 pixels (reported for <paramref name="height"/>). The size is checked before
    /// <paramref name="rgba"/>'s length.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="rgba"/>'s length isn't <c>width x height x 4</c>.</exception>
    /// <remarks>Allocates the copy of the pixels, kept by the logo. Thread-safe.</remarks>
    public static SplashLogo FromRgba(int width, int height, ReadOnlySpan<byte> rgba)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, PngLimits.MaxDimension);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, PngLimits.MaxDimension);

        // Both sides are at most 8,192, so the products below fit in an int (8,192 x 8,192 x 4 = 2^28).
        if (width * height > PngLimits.MaxPixels)
        {
            throw new ArgumentOutOfRangeException(
                nameof(height), height, $"The logo size {width} x {height} is over the 16,777,216-pixel limit.");
        }

        int length = width * height * 4;
        if (rgba.Length != length)
        {
            throw new ArgumentException($"The logo size {width} x {height} needs {length} bytes of RGBA; got {rgba.Length}.", nameof(rgba));
        }

        return new SplashLogo(width, height, rgba.ToArray());
    }
}
