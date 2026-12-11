using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using Xunit;

namespace BrutalEngine.TestUtilities.Tests;

/// <summary>The golden-image diff: the per-channel threshold, the differing-pixel ratio, its refusals and the failure images.</summary>
public sealed class ImageDiffTests
{
    private static readonly Size _size10x10 = new(10, 10);

    [Fact]
    public void Identical_Pass()
    {
        byte[] image = Gradient(_size10x10);

        ImageDiffResult result = ImageDiff.Default.Compare(_size10x10, image, (byte[])image.Clone());

        Assert.True(result.Passed);
        Assert.Equal(0, result.DifferingPixels);
        Assert.Equal(0.0, result.DifferingRatio);
        Assert.Equal(0, result.MaxChannelDifference);
        Assert.Equal(_size10x10, result.Size);
        Assert.Same(ImageDiff.Default, result.Tolerance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void OverThreshold_Fail(int channel)
    {
        var diff = new ImageDiff { ChannelThreshold = 5, MaxDifferingRatio = 0 };
        byte[] expected = Gradient(_size10x10);
        byte[] actual = (byte[])expected.Clone();
        actual[(37 * 4) + channel] = (byte)(expected[(37 * 4) + channel] + 6);

        ImageDiffResult result = diff.Compare(_size10x10, expected, actual);

        Assert.False(result.Passed);
        Assert.Equal(1, result.DifferingPixels);
        Assert.Equal(0.01, result.DifferingRatio);
        Assert.Equal(6, result.MaxChannelDifference);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, -5)]
    [InlineData(2, 5)]
    [InlineData(3, -5)]
    public void AtThreshold_Pass(int channel, int delta)
    {
        var diff = new ImageDiff { ChannelThreshold = 5, MaxDifferingRatio = 0 };
        byte[] expected = Gradient(_size10x10);
        byte[] actual = (byte[])expected.Clone();
        actual[(52 * 4) + channel] = (byte)(expected[(52 * 4) + channel] + delta);

        ImageDiffResult result = diff.Compare(_size10x10, expected, actual);

        Assert.True(result.Passed);
        Assert.Equal(0, result.DifferingPixels);
        Assert.Equal(5, result.MaxChannelDifference);
    }

    [Fact]
    public void BelowExpected_CountsDifference()
    {
        var diff = new ImageDiff { ChannelThreshold = 5, MaxDifferingRatio = 0 };
        byte[] expected = Gradient(_size10x10);
        byte[] actual = (byte[])expected.Clone();
        actual[(9 * 4) + 1] = (byte)(expected[(9 * 4) + 1] - 6);

        ImageDiffResult result = diff.Compare(_size10x10, expected, actual);

        Assert.False(result.Passed);
        Assert.Equal(1, result.DifferingPixels);
        Assert.Equal(6, result.MaxChannelDifference);
    }

    [Fact]
    public void OverRatio_Fail()
    {
        var diff = new ImageDiff { ChannelThreshold = 0, MaxDifferingRatio = 0.04 };
        byte[] expected = Gradient(_size10x10);
        byte[] actual = Changed(expected, 5, 255);

        ImageDiffResult result = diff.Compare(_size10x10, expected, actual);

        Assert.False(result.Passed);
        Assert.Equal(5, result.DifferingPixels);
        Assert.Equal(0.05, result.DifferingRatio);
    }

    [Fact]
    public void AtRatio_Pass()
    {
        var diff = new ImageDiff { ChannelThreshold = 0, MaxDifferingRatio = 0.04 };
        byte[] expected = Gradient(_size10x10);
        byte[] actual = Changed(expected, 4, 255);

        ImageDiffResult result = diff.Compare(_size10x10, expected, actual);

        Assert.True(result.Passed);
        Assert.Equal(4, result.DifferingPixels);
        Assert.Equal(0.04, result.DifferingRatio);
    }

    [Fact]
    public void SeveralChannels_CountPixelOnce()
    {
        var diff = new ImageDiff { ChannelThreshold = 1, MaxDifferingRatio = 1 };
        byte[] expected = Gradient(_size10x10);
        byte[] actual = (byte[])expected.Clone();
        for (int c = 0; c < 4; c++)
        {
            actual[(20 * 4) + c] ^= 0x80;
        }

        ImageDiffResult result = diff.Compare(_size10x10, expected, actual);

        Assert.True(result.Passed);
        Assert.Equal(1, result.DifferingPixels);
        Assert.Equal(128, result.MaxChannelDifference);
    }

    [Fact]
    public void Presets_HaveDocumentedValues()
    {
        Assert.Equal(2, ImageDiff.Default.ChannelThreshold);
        Assert.Equal(0.001, ImageDiff.Default.MaxDifferingRatio);
        Assert.Equal(8, ImageDiff.RealGpu.ChannelThreshold);
        Assert.Equal(0.01, ImageDiff.RealGpu.MaxDifferingRatio);
        Assert.Equal(ImageDiff.Default, new ImageDiff());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(256)]
    public void ChannelThreshold_OutOfRange_Throws(int value)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => new ImageDiff { ChannelThreshold = value });

        Assert.Equal("value", exception.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    public void ChannelThreshold_Bounds_Accepted(int value)
    {
        Assert.Equal(value, new ImageDiff { ChannelThreshold = value }.ChannelThreshold);
    }

    [Theory]
    [InlineData(-0.001)]
    [InlineData(1.001)]
    [InlineData(double.NaN)]
    public void MaxDifferingRatio_OutOfRange_Throws(double value)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => new ImageDiff { MaxDifferingRatio = value });

        Assert.Equal("value", exception.ParamName);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    public void MaxDifferingRatio_Bounds_Accepted(double value)
    {
        Assert.Equal(value, new ImageDiff { MaxDifferingRatio = value }.MaxDifferingRatio);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(Png.MaxDimension + 1, 1)]
    [InlineData(1, Png.MaxDimension + 1)]
    public void Compare_BadSize_Throws(int width, int height)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => ImageDiff.Default.Compare(new Size(width, height), [], []));

        Assert.Equal("size", exception.ParamName);
    }

    // The largest size Png can write, so a failed comparison can always write its images.
    [Theory]
    [InlineData(Png.MaxDimension, 1)]
    [InlineData(1, Png.MaxDimension)]
    public void Compare_MaxDimension_Accepted(int width, int height)
    {
        byte[] image = new byte[width * height * 4];

        Assert.True(ImageDiff.Default.Compare(new Size(width, height), image, image).Passed);
    }

    [Theory]
    [InlineData(399, 400, "expected")]
    [InlineData(400, 401, "actual")]
    [InlineData(401, 400, "expected")]
    [InlineData(400, 399, "actual")]
    public void Compare_WrongLength_Throws(int expectedLength, int actualLength, string parameter)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => ImageDiff.Default.Compare(_size10x10, new byte[expectedLength], new byte[actualLength]));

        Assert.Equal(parameter, exception.ParamName);
        Assert.Contains("400 bytes", exception.Message, StringComparison.Ordinal);
    }

    // Pixel 5 differs by 40 in one channel, a theory over all four (alpha included); pixel 7 differs by exactly the
    // threshold in the same channel, so the diff marks pixel 5 alone.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Failure_WritesImages(int channel)
    {
        string name = $"{nameof(ImageDiffTests)}-{Guid.NewGuid():N}";
        var size = new Size(4, 3);
        byte[] expected = Gradient(size);
        byte[] actual = (byte[])expected.Clone();
        actual[(5 * 4) + channel] = (byte)(expected[(5 * 4) + channel] + 40);
        actual[(7 * 4) + channel] = (byte)(expected[(7 * 4) + channel] + 2);
        ImageDiffResult result = new ImageDiff { ChannelThreshold = 2, MaxDifferingRatio = 0 }.Compare(size, expected, actual);
        string directory = Path.Combine(ImageDiffResult.OutputRoot, name);
        try
        {
            string? written = result.WriteImagesOnFailure(name);

            Assert.Equal(directory, written);
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "golden-diffs"), ImageDiffResult.OutputRoot);
            Assert.Equal(expected, Read(Path.Combine(directory, "expected.png"), size));
            Assert.Equal(actual, Read(Path.Combine(directory, "actual.png"), size));
            byte[] diff = Read(Path.Combine(directory, "diff.png"), size);
            for (int pixel = 0; pixel < 12; pixel++)
            {
                byte[] want = pixel == 5
                    ? [255, 0, 0, 255]
                    : [(byte)(expected[pixel * 4] / 4), (byte)(expected[(pixel * 4) + 1] / 4), (byte)(expected[(pixel * 4) + 2] / 4), 255];
                Assert.Equal(want, diff.AsSpan(pixel * 4, 4).ToArray());
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Failure_KeepsInputCopies()
    {
        string name = $"{nameof(ImageDiffTests)}-{Guid.NewGuid():N}";
        byte[] expected = Gradient(_size10x10);
        byte[] actual = Changed(expected, 3, 255);
        byte[] actualCopy = (byte[])actual.Clone();
        byte[] expectedCopy = (byte[])expected.Clone();
        ImageDiffResult result = new ImageDiff { MaxDifferingRatio = 0 }.Compare(_size10x10, expected, actual);
        Array.Clear(expected);
        Array.Clear(actual);
        string directory = Path.Combine(ImageDiffResult.OutputRoot, name);
        try
        {
            _ = result.WriteImagesOnFailure(name);

            Assert.Equal(expectedCopy, Read(Path.Combine(directory, "expected.png"), _size10x10));
            Assert.Equal(actualCopy, Read(Path.Combine(directory, "actual.png"), _size10x10));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Pass_WritesNothing()
    {
        string name = $"{nameof(ImageDiffTests)}-{Guid.NewGuid():N}";
        byte[] image = Gradient(_size10x10);
        ImageDiffResult result = ImageDiff.Default.Compare(_size10x10, image, image);

        Assert.Null(result.WriteImagesOnFailure(name));
        Assert.False(Directory.Exists(Path.Combine(ImageDiffResult.OutputRoot, name)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    public void WriteImagesOnFailure_BadName_Throws(string name)
    {
        byte[] image = Gradient(_size10x10);
        ImageDiffResult result = new ImageDiff { MaxDifferingRatio = 0 }.Compare(_size10x10, image, Changed(image, 1, 255));

        ArgumentException exception = Assert.Throws<ArgumentException>(() => result.WriteImagesOnFailure(name));

        Assert.Equal("name", exception.ParamName);
    }

    [Fact]
    public void WriteImagesOnFailure_NullName_Throws()
    {
        byte[] image = Gradient(_size10x10);
        ImageDiffResult result = ImageDiff.Default.Compare(_size10x10, image, image);

        Assert.Equal("name", Assert.Throws<ArgumentNullException>(() => result.WriteImagesOnFailure(null!)).ParamName);
    }

    [Fact]
    public void ToString_DescribesResult()
    {
        byte[] expected = Gradient(_size10x10);
        ImageDiffResult result = new ImageDiff { ChannelThreshold = 3, MaxDifferingRatio = 0.02 }.Compare(_size10x10, expected, Changed(expected, 3, 255));
        ImageDiffResult passed = ImageDiff.Default.Compare(_size10x10, expected, expected);
        CultureInfo culture = CultureInfo.CurrentCulture;
        var comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        comma.NumberFormat.NumberDecimalSeparator = ",";
        comma.NumberFormat.NumberGroupSeparator = ".";
        CultureInfo.CurrentCulture = comma;
        string failedText;
        string passedText;
        try
        {
            failedText = result.ToString();
            passedText = passed.ToString();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Equal(
            "passed: 0 of 100 pixels (0.0000) differ by more than 2 in a channel, allowed 0.0010; largest channel difference 0",
            passedText);
        Assert.Equal(
            "failed: 3 of 100 pixels (0.0300) differ by more than 3 in a channel, allowed 0.0200; largest channel difference 55",
            failedText);
    }

    private static byte[] Gradient(Size size)
    {
        byte[] pixels = new byte[size.Width * size.Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(64 + (i % 97));
            pixels[i + 1] = (byte)(64 + (i % 89));
            pixels[i + 2] = (byte)(64 + (i % 83));
            pixels[i + 3] = 200;
        }

        return pixels;
    }

    // Sets the alpha of the first `count` pixels to `alpha` (every gradient pixel has 200).
    private static byte[] Changed(byte[] expected, int count, byte alpha)
    {
        byte[] actual = (byte[])expected.Clone();
        for (int pixel = 0; pixel < count; pixel++)
        {
            actual[(pixel * 4) + 3] = alpha;
        }

        return actual;
    }

    private static byte[] Read(string path, Size size)
    {
        byte[] pixels = Png.Decode(File.ReadAllBytes(path), out Size read);
        Assert.Equal(size, read);
        return pixels;
    }
}
