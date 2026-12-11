using System;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace BrutalEngine.TestUtilities;

/// <summary>
/// What <see cref="ImageDiff.Compare"/> found: how many pixels differ, by how much, and whether that is within the
/// tolerance. On a failure it writes the expected, actual and diff images for inspection.
/// </summary>
/// <remarks>
/// Immutable apart from the files <see cref="WriteImagesOnFailure"/> writes; safe to read from any thread. It holds
/// copies of both images, so it costs two images' memory while it lives.
/// </remarks>
public sealed class ImageDiffResult
{
    private readonly byte[] _expected;
    private readonly byte[] _actual;

    internal ImageDiffResult(ImageDiff tolerance, Size size, byte[] expected, byte[] actual, int differingPixels, int maxChannelDifference)
    {
        Tolerance = tolerance;
        Size = size;
        _expected = expected;
        _actual = actual;
        DifferingPixels = differingPixels;
        MaxChannelDifference = maxChannelDifference;
        DifferingRatio = differingPixels / ((double)size.Width * size.Height);
    }

    /// <summary>
    /// Gets the directory failure images go into: <c>golden-diffs</c> in the test assembly's output directory
    /// (<see cref="AppContext.BaseDirectory"/>), the path CI uploads as an artifact when a test fails.
    /// </summary>
    public static string OutputRoot => Path.Combine(AppContext.BaseDirectory, "golden-diffs");

    /// <summary>Gets the tolerance the images were compared with.</summary>
    public ImageDiff Tolerance { get; }

    /// <summary>Gets the images' size in pixels.</summary>
    public Size Size { get; }

    /// <summary>Gets how many pixels have a channel that differs by more than <see cref="ImageDiff.ChannelThreshold"/>.</summary>
    public int DifferingPixels { get; }

    /// <summary>Gets <see cref="DifferingPixels"/> as a fraction of all pixels.</summary>
    public double DifferingRatio { get; }

    /// <summary>Gets the largest difference of any channel of any pixel, 0 to 255, whether or not it is over the threshold.</summary>
    public int MaxChannelDifference { get; }

    /// <summary>Gets whether <see cref="DifferingRatio"/> is at most <see cref="ImageDiff.MaxDifferingRatio"/>.</summary>
    public bool Passed => DifferingRatio <= Tolerance.MaxDifferingRatio;

    /// <summary>
    /// When the comparison failed, writes <c>expected.png</c>, <c>actual.png</c> and <c>diff.png</c> into
    /// <see cref="OutputRoot"/>/<paramref name="name"/>, replacing files of those names. In the diff, a differing pixel is
    /// opaque red and every other pixel is the expected colour at a quarter of its brightness, opaque.
    /// </summary>
    /// <param name="name">
    /// The directory name for this comparison, usually the test's name: not empty, <c>.</c> or <c>..</c>, and without
    /// <c>/</c>, <c>\</c>, <c>:</c> or a character the OS forbids in file names.
    /// </param>
    /// <returns>The directory written to, or <see langword="null"/> when the comparison passed and nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> isn't a single, portable directory name.</exception>
    /// <exception cref="IOException">The directory or a file can't be written.</exception>
    public string? WriteImagesOnFailure(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || name is "." or ".." || name.AsSpan().IndexOfAny(['/', '\\', ':']) >= 0 ||
            name.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"'{name}' isn't a single, portable directory name.", nameof(name));
        }

        if (Passed)
        {
            return null;
        }

        string directory = Path.Combine(OutputRoot, name);
        _ = Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "expected.png"), Png.Encode(Size, _expected));
        File.WriteAllBytes(Path.Combine(directory, "actual.png"), Png.Encode(Size, _actual));
        File.WriteAllBytes(Path.Combine(directory, "diff.png"), Png.Encode(Size, DiffImage()));
        return directory;
    }

    /// <summary>Describes the result in one line, numbers in the invariant culture, for an assertion message.</summary>
    /// <returns>The description, for example <c>failed: 3 of 100 pixels (0.0300) differ by more than 2 in a channel, ...</c>.</returns>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"{(Passed ? "passed" : "failed")}: {DifferingPixels} of {Size.Width * Size.Height} pixels ({DifferingRatio:F4}) differ by " +
        $"more than {Tolerance.ChannelThreshold} in a channel, allowed {Tolerance.MaxDifferingRatio:F4}; largest channel " +
        $"difference {MaxChannelDifference}");

    private byte[] DiffImage()
    {
        byte[] diff = new byte[_expected.Length];
        for (int i = 0; i < diff.Length; i += 4)
        {
            bool differs = false;
            for (int channel = 0; channel < 4; channel++)
            {
                differs |= Math.Abs(_expected[i + channel] - _actual[i + channel]) > Tolerance.ChannelThreshold;
            }

            diff[i] = differs ? (byte)255 : (byte)(_expected[i] / 4);
            diff[i + 1] = differs ? (byte)0 : (byte)(_expected[i + 1] / 4);
            diff[i + 2] = differs ? (byte)0 : (byte)(_expected[i + 2] / 4);
            diff[i + 3] = 255;
        }

        return diff;
    }
}
