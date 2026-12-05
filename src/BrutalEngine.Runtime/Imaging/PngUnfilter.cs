using System;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Imaging;

/// <summary>
/// Reverses the PNG row filters of filter method 0 (PNG specification section 9.2): types 0 (None), 1 (Sub), 2 (Up),
/// 3 (Average) and 4 (Paeth), each row choosing its own (docs/design/runtime.md section 5, "Decoding").
/// </summary>
internal static class PngUnfilter
{
    /// <summary>Unfilters the rows in place, top row first.</summary>
    /// <param name="rows">
    /// The inflated rows, each a filter-type byte followed by <paramref name="stride"/> filtered bytes; on success each
    /// row's bytes after its filter-type byte are the raw samples. Contents are unspecified on failure.
    /// </param>
    /// <param name="stride">The bytes of samples per row, <c>width x bytesPerPixel</c>.</param>
    /// <param name="bytesPerPixel">The bytes per pixel, 3 or 4: the distance to the pixel on the left.</param>
    /// <returns>Success, or <c>InvalidData</c> when a row's filter-type byte isn't 0-4.</returns>
    /// <remarks>
    /// The first row filters against a row of zeros, as the specification has it. Allocates nothing. Thread-safe for
    /// distinct buffers.
    /// </remarks>
    public static Result Unfilter(Span<byte> rows, int stride, int bytesPerPixel)
    {
        for (int start = 0; start < rows.Length; start += stride + 1)
        {
            Span<byte> row = rows.Slice(start + 1, stride);

            // Empty for the first row, which stands for the row of zeros above it.
            ReadOnlySpan<byte> above = start == 0 ? default : rows.Slice(start - stride, stride);
            switch (rows[start])
            {
                case 0:
                    break;
                case 1:
                    Sub(row, bytesPerPixel);
                    break;
                case 2:
                    Up(row, above);
                    break;
                case 3:
                    Average(row, above, bytesPerPixel);
                    break;
                case 4:
                    Paeth(row, above, bytesPerPixel);
                    break;
                default:
                    return new EngineError(ErrorKind.InvalidData, "PNG row filter type must be 0-4.");
            }
        }

        return Result.Success;
    }

    private static void Sub(Span<byte> row, int bytesPerPixel)
    {
        for (int i = bytesPerPixel; i < row.Length; i++)
        {
            row[i] += row[i - bytesPerPixel];
        }
    }

    private static void Up(Span<byte> row, ReadOnlySpan<byte> above)
    {
        for (int i = 0; i < above.Length; i++)
        {
            row[i] += above[i];
        }
    }

    private static void Average(Span<byte> row, ReadOnlySpan<byte> above, int bytesPerPixel)
    {
        for (int i = 0; i < row.Length; i++)
        {
            int left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
            int up = above.IsEmpty ? 0 : above[i];
            row[i] += (byte)((left + up) >> 1);
        }
    }

    private static void Paeth(Span<byte> row, ReadOnlySpan<byte> above, int bytesPerPixel)
    {
        for (int i = 0; i < row.Length; i++)
        {
            int a = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
            int b = above.IsEmpty ? 0 : above[i];
            int c = i >= bytesPerPixel && !above.IsEmpty ? above[i - bytesPerPixel] : 0;

            // The predictor nearest to a + b - c, ties going to a, then b (PNG specification section 9.4).
            int p = a + b - c;
            (int pa, int pb, int pc) = (Math.Abs(p - a), Math.Abs(p - b), Math.Abs(p - c));
            row[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
        }
    }
}
