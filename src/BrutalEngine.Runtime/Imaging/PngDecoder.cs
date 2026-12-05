using System;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Imaging;

/// <summary>
/// Decodes a checked PNG container's pixels into straight-alpha RGBA bytes, sRGB-encoded as stored
/// (docs/design/runtime.md section 5, "Decoding"). The input's limits are <see cref="PngContainer.Read"/>'s job.
/// </summary>
internal static class PngDecoder
{
    /// <summary>Inflates, unfilters and expands the image to RGBA.</summary>
    /// <param name="png">The PNG input that <paramref name="container"/> was read from.</param>
    /// <param name="container">What <see cref="PngContainer.Read"/> returned for <paramref name="png"/>.</param>
    /// <returns>
    /// <c>width x height x 4</c> bytes in the order R, G, B, A, top row first. A colour type 2 image has alpha 0 on the
    /// pixels equal to its <c>tRNS</c> colour and 255 on every other. <c>InvalidData</c> when the image data doesn't
    /// inflate to exactly the rows the header needs (see <see cref="PngInflate.Inflate"/>) or a row's filter type isn't
    /// 0-4.
    /// </returns>
    /// <remarks>
    /// Allocates the result, one buffer of the filtered rows (<c>height x (1 + width x bytesPerPixel)</c> bytes, at most
    /// 64 MiB plus a byte per row within <see cref="PngLimits.MaxPixels"/>) and a copy of the <c>IDAT</c> data. Never
    /// throws for any input. Thread-safe.
    /// </remarks>
    public static Result<byte[]> Decode(ReadOnlySpan<byte> png, PngContainer container)
    {
        // PngLimits keeps width x height at most 2^24, so these sizes stay below 2^27 bytes.
        PngHeader header = container.Header;
        int stride = header.Width * header.BytesPerPixel;
        byte[] rows = new byte[header.Height * (1 + stride)];
        Result inflated = PngInflate.Inflate(png, container, rows);
        if (inflated.TryGetError(out EngineError error))
        {
            return error;
        }

        Result unfiltered = PngUnfilter.Unfilter(rows, stride, header.BytesPerPixel);
        if (unfiltered.TryGetError(out error))
        {
            return error;
        }

        byte[] rgba = new byte[header.Width * header.Height * 4];
        for (int y = 0; y < header.Height; y++)
        {
            ReadOnlySpan<byte> row = rows.AsSpan((y * (1 + stride)) + 1, stride);
            Span<byte> output = rgba.AsSpan(y * header.Width * 4, header.Width * 4);
            if (header.HasAlpha)
            {
                row.CopyTo(output);
            }
            else
            {
                ExpandRgb(row, output, container.TransparentRgb);
            }
        }

        return rgba;
    }

    /// <summary>Adds alpha to a row of RGB pixels: 0 where the pixel is <paramref name="transparentRgb"/>, else 255.</summary>
    private static void ExpandRgb(ReadOnlySpan<byte> rgb, Span<byte> rgba, int transparentRgb)
    {
        for (int x = 0; x < rgb.Length / 3; x++)
        {
            (byte r, byte g, byte b) = (rgb[x * 3], rgb[(x * 3) + 1], rgb[(x * 3) + 2]);
            rgba[x * 4] = r;
            rgba[(x * 4) + 1] = g;
            rgba[(x * 4) + 2] = b;
            rgba[(x * 4) + 3] = ((r << 16) | (g << 8) | b) == transparentRgb ? (byte)0 : (byte)255;
        }
    }
}
