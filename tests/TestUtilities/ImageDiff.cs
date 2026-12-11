using System;
using System.Drawing;

namespace BrutalEngine.TestUtilities;

/// <summary>
/// The golden-image comparison (docs/05-testing-strategy.md, "Golden image"): a tolerance-based diff of two 8-bit RGBA
/// images by a per-channel threshold plus a maximum ratio of differing pixels.
/// </summary>
/// <remarks>
/// <para>
/// A pixel differs when any of its four channels, alpha included, differs from the expected value by more than
/// <see cref="ChannelThreshold"/>. The comparison passes when the differing pixels are at most
/// <see cref="MaxDifferingRatio"/> of all pixels. So a threshold absorbs small colour differences everywhere, and the
/// ratio absorbs a few pixels that differ a lot, such as triangle edges that real rasterisers place differently.
/// </para>
/// <para>
/// References are produced on lavapipe and compared there with <see cref="Default"/>. Real GPUs compare against the same
/// references with <see cref="RealGpu"/>, slightly wider because the rasterisation rules leave them room. A test that
/// needs more than these says why in a comment.
/// </para>
/// <para>An immutable record: safe to share between threads. <see cref="Compare"/> allocates its result.</para>
/// </remarks>
public sealed record ImageDiff
{
    private readonly int _channelThreshold = 2;
    private readonly double _maxDifferingRatio = 0.001;

    /// <summary>
    /// Gets the default tolerance, for references compared on the driver that produced them (lavapipe): a channel may
    /// differ by 2 (under 1%, room for another lavapipe build's rounding), and 0.1% of the pixels by more.
    /// </summary>
    public static ImageDiff Default { get; } = new();

    /// <summary>
    /// Gets the tolerance for real GPUs compared against lavapipe references: a channel may differ by 8, and 1% of the
    /// pixels by more (edge pixels and interpolation precision differ between rasterisers).
    /// </summary>
    public static ImageDiff RealGpu { get; } = new() { ChannelThreshold = 8, MaxDifferingRatio = 0.01 };

    /// <summary>Gets the largest difference, 0 to 255, a channel may have and still match. Default 2.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to a value outside 0 to 255.</exception>
    public int ChannelThreshold
    {
        get => _channelThreshold;
        init => _channelThreshold = value is >= 0 and <= 255
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "The channel threshold is 0 to 255.");
    }

    /// <summary>Gets the largest fraction, 0 to 1, of pixels that may differ while the images still match. Default 0.001.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to a value outside 0 to 1, or NaN.</exception>
    public double MaxDifferingRatio
    {
        get => _maxDifferingRatio;
        init => _maxDifferingRatio = value is >= 0 and <= 1
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "The differing-pixel ratio is 0 to 1.");
    }

    /// <summary>Compares an image with its reference.</summary>
    /// <param name="size">
    /// Both images' size in pixels; each dimension 1 to <see cref="Png.MaxDimension"/>, so a failure's images can be written.
    /// </param>
    /// <param name="expected">The reference: <c>Width * Height * 4</c> bytes, rows top to bottom, R, G, B, A per pixel.</param>
    /// <param name="actual">The image under test, in the same layout.</param>
    /// <returns>
    /// The result, which keeps copies of both images (so the spans may be reused at once) for
    /// <see cref="ImageDiffResult.WriteImagesOnFailure"/>.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">A dimension of <paramref name="size"/> is out of range.</exception>
    /// <exception cref="ArgumentException"><paramref name="expected"/> or <paramref name="actual"/> isn't exactly one image of that size.</exception>
    public ImageDiffResult Compare(Size size, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        if (size.Width is < 1 or > Png.MaxDimension || size.Height is < 1 or > Png.MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, $"Each dimension is 1 to {Png.MaxDimension} pixels.");
        }

        long length = 4L * size.Width * size.Height;
        CheckLength(length, expected.Length, nameof(expected));
        CheckLength(length, actual.Length, nameof(actual));

        int differing = 0;
        int largest = 0;
        for (int i = 0; i < expected.Length; i += 4)
        {
            int pixelLargest = PixelDifference(expected, actual, i);
            largest = Math.Max(largest, pixelLargest);
            if (pixelLargest > ChannelThreshold)
            {
                differing++;
            }
        }

        return new ImageDiffResult(this, size, expected.ToArray(), actual.ToArray(), differing, largest);
    }

    /// <summary>
    /// Returns the largest difference between the four channels, alpha included, of the pixel at byte
    /// <paramref name="offset"/> of two images: the one per-pixel rule, shared by <see cref="Compare"/> and the diff image.
    /// </summary>
    internal static int PixelDifference(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, int offset)
    {
        int largest = 0;
        for (int channel = 0; channel < 4; channel++)
        {
            largest = Math.Max(largest, Math.Abs(expected[offset + channel] - actual[offset + channel]));
        }

        return largest;
    }

    private static void CheckLength(long length, int actual, string parameter)
    {
        if (actual != length)
        {
            throw new ArgumentException($"The image is {actual} bytes; its size needs {length} bytes.", parameter);
        }
    }
}
