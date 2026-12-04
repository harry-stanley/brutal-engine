using System;
using System.Buffers.Binary;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Imaging;

/// <summary>
/// A PNG image's <c>IHDR</c> header, as the decoder accepts it: 8 bits per sample, colour type 2 (RGB) or 6 (RGBA), not
/// interlaced, and within <see cref="PngLimits"/> (docs/design/runtime.md section 5, "Decoding").
/// </summary>
/// <param name="Width">The width in pixels, 1 to <see cref="PngLimits.MaxDimension"/>.</param>
/// <param name="Height">The height in pixels, 1 to <see cref="PngLimits.MaxDimension"/>.</param>
/// <param name="HasAlpha"><see langword="true"/> for colour type 6 (RGBA), <see langword="false"/> for 2 (RGB).</param>
/// <remarks>Immutable and thread-safe.</remarks>
internal readonly record struct PngHeader(int Width, int Height, bool HasAlpha)
{
    /// <summary>The length of an <c>IHDR</c> chunk's data, in bytes.</summary>
    public const int Length = 13;

    /// <summary>Gets the bytes per pixel: 4 with alpha, otherwise 3.</summary>
    public int BytesPerPixel => HasAlpha ? 4 : 3;

    /// <summary>Parses and checks an <c>IHDR</c> chunk's data.</summary>
    /// <param name="data">The chunk's data, without its length, type and CRC-32.</param>
    /// <returns>
    /// The header; or <c>InvalidData</c> when the data isn't 13 bytes long, the width or height is zero, or the
    /// compression or filter method isn't 0; or <c>Unsupported</c> when the bit depth isn't 8, the colour type isn't 2
    /// or 6, the image is interlaced, <c>width x height</c> is over <see cref="PngLimits.MaxPixels"/> or a side is over
    /// <see cref="PngLimits.MaxDimension"/>. Each message names the rule.
    /// </returns>
    /// <remarks>
    /// The pixel count is computed in 64 bits, so no width and height can overflow it. Allocates nothing, on failure too.
    /// </remarks>
    public static Result<PngHeader> Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length != Length)
        {
            return Fail(ErrorKind.InvalidData, "PNG IHDR chunk length must be 13.");
        }

        uint width = BinaryPrimitives.ReadUInt32BigEndian(data);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        (byte bitDepth, byte colourType, byte compression, byte filter, byte interlace) = (data[8], data[9], data[10], data[11], data[12]);
        if (width == 0 || height == 0)
        {
            return Fail(ErrorKind.InvalidData, "PNG IHDR width and height must not be zero.");
        }

        if (compression != 0)
        {
            return Fail(ErrorKind.InvalidData, "PNG IHDR compression method must be 0.");
        }

        if (filter != 0)
        {
            return Fail(ErrorKind.InvalidData, "PNG IHDR filter method must be 0.");
        }

        if (bitDepth != 8)
        {
            return Fail(ErrorKind.Unsupported, "PNG bit depth must be 8.");
        }

        if (colourType is not (2 or 6))
        {
            return Fail(ErrorKind.Unsupported, "PNG colour type must be 2 (RGB) or 6 (RGBA).");
        }

        if (interlace != 0)
        {
            return Fail(ErrorKind.Unsupported, "PNG interlace method must be 0 (not interlaced).");
        }

        // Two 32-bit factors can't overflow 64 bits; checked so that a narrower type would fail loudly, never wrap.
        if (checked((ulong)width * height) > PngLimits.MaxPixels)
        {
            return Fail(ErrorKind.Unsupported, "PNG width x height is over the 16,777,216-pixel limit.");
        }

        if (width > PngLimits.MaxDimension || height > PngLimits.MaxDimension)
        {
            return Fail(ErrorKind.Unsupported, "PNG width or height is over the 8,192-pixel limit.");
        }

        return new PngHeader((int)width, (int)height, colourType == 6);
    }

    private static Result<PngHeader> Fail(ErrorKind kind, string message) => new EngineError(kind, message);
}
