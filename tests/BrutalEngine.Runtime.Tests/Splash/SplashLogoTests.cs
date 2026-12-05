using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using BrutalEngine.Core;
using BrutalEngine.Runtime.Imaging;
using BrutalEngine.Runtime.Splash;
using BrutalEngine.Runtime.Tests.Imaging;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>
/// Tests of <see cref="SplashLogo"/> and the embedded BRUTAL logo (docs/design/runtime.md section 5): decoder errors
/// passed through, size and length validation, the copy of the caller's pixels and the pinned resource.
/// </summary>
public sealed class SplashLogoTests
{
    /// <summary>The manifest resource name, written out here rather than read from the code under test.</summary>
    private const string ResourceName = "BrutalEngine.Runtime.Splash.LOGO_BRUTAL_WHT.png";

    /// <summary>
    /// SHA-256 of BRUTAL's docs/branding/LOGO_BRUTAL_WHT.png (docs/design/runtime.md section 5, "Shipping the logo"),
    /// computed with sha256sum on BRUTAL's file and on HelloWindow's copy.
    /// </summary>
    private const string LogoFileSha256 = "6e259ecd95b6e0cbc52744b59ffeee3646be9ba4d8b640d9864938c49fdb9556";

    /// <summary>Each case's PNG, the kind its decoder reports and the text that names the rule.</summary>
    private static readonly Dictionary<string, (Func<byte[]> Png, ErrorKind Kind, string Message)> _badPngs = new()
    {
        ["empty input"] = (() => [], ErrorKind.InvalidData, "start with the 8-byte PNG signature"),
        ["input over 64 MiB"] = (() => PngBuilder.Padded((64 * 1024 * 1024) + 1), ErrorKind.Unsupported, "over the 64 MiB limit"),
        ["a CRC-32 mismatch"] = (() => PngBuilder.WithSignature().Ihdr().Chunk("IDAT", [0x78, 0x9C], crcXor: 1).Iend().ToArray(), ErrorKind.InvalidData, "CRC-32 doesn't match"),
        ["bit depth 16"] = (() => PngBuilder.WithSignature().Ihdr(bitDepth: 16).Idat(0x78, 0x9C).Iend().ToArray(), ErrorKind.Unsupported, "bit depth must be 8"),
        ["a side over 8,192"] = (() => PngBuilder.Minimal(width: 8193, height: 1), ErrorKind.Unsupported, "over the 8,192-pixel limit"),
        ["image data too short"] = (() => PngBuilder.Minimal(), ErrorKind.InvalidData, "inflates to fewer bytes"),
        ["row filter type 5"] = (() => PngBuilder.Image(1, 1, 6, PngBuilder.Zlib([5, 1, 2, 3, 4])), ErrorKind.InvalidData, "filter type must be 0-4"),
    };

    public static TheoryData<string> BadPngs => [.. _badPngs.Keys];

    public static TheoryData<int, int, int, string> InvalidInputs => new()
    {
        // Each size row passes an empty span, which is also the wrong length: the size is checked first.
        { 0, 1, 0, "width" },
        { -1, 1, 0, "width" },
        { int.MinValue, 1, 0, "width" },
        { 8193, 1, 0, "width" },
        { 1, 0, 0, "height" },
        { 1, -1, 0, "height" },
        { 1, int.MinValue, 0, "height" },
        { 1, 8193, 0, "height" },
        { 8192, 2049, 0, "height" },
        { 4097, 4096, 0, "height" },

        // A valid size with the wrong length: ArgumentException itself, naming the length expected.
        { 2, 3, 23, "rgba" },
        { 2, 3, 25, "rgba" },
        { 2, 3, 0, "rgba" },
        { 1, 1, 3, "rgba" },
    };

    public static TheoryData<int, int> LimitSizes => new()
    {
        { 1, 1 },
        { 8192, 1 },
        { 1, 8192 },
        { 8192, 2048 },
    };

    [Theory]
    [MemberData(nameof(BadPngs))]
    public void FromPng_BadBytes_ReturnsError(string bad)
    {
        (Func<byte[]> make, ErrorKind kind, string message) = _badPngs[bad];
        byte[] png = make();

        Result<SplashLogo> result = SplashLogo.FromPng(png);

        Assert.True(result.IsFailure, $"Expected {kind}, got success.");
        Assert.Equal(kind, result.Error.Kind);
        Assert.Contains(message, result.Error.Message, StringComparison.Ordinal);
        Assert.Equal(DecoderError(png), result.Error);
    }

    [Fact]
    public void FromPng_Valid_Size()
    {
        byte[] pixels = new byte[3 * 2 * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)((i * 37) + 11);
        }

        byte[] png = PngBuilder.Image(3, 2, 6, PngBuilder.Zlib(PngBuilder.FilterRows(3, 4, pixels, [1, 4])));

        SplashLogo logo = SplashLogo.FromPng(png).Value;

        Assert.Equal(3, logo.Width);
        Assert.Equal(2, logo.Height);
        Assert.Equal(pixels, logo.Rgba.ToArray());
    }

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public void FromRgba_Invalid_Throws(int width, int height, int length, string paramName)
    {
        byte[] rgba = new byte[length];

        ArgumentException exception = Assert.ThrowsAny<ArgumentException>(() => SplashLogo.FromRgba(width, height, rgba));

        Assert.Equal(paramName, exception.ParamName);
        if (paramName == "rgba")
        {
            Assert.IsType<ArgumentException>(exception, exactMatch: true);
            Assert.Contains($"{width * height * 4} bytes", exception.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.IsType<ArgumentOutOfRangeException>(exception, exactMatch: true);
        }
    }

    [Theory]
    [MemberData(nameof(LimitSizes))]
    public void FromRgba_LimitSize_Accepted(int width, int height)
    {
        var logo = SplashLogo.FromRgba(width, height, new byte[width * height * 4]);

        Assert.Equal(width, logo.Width);
        Assert.Equal(height, logo.Height);
        Assert.Equal(width * height * 4, logo.Rgba.Length);
    }

    [Fact]
    public void FromRgba_CopiesInput()
    {
        byte[] rgba = new byte[2 * 3 * 4];
        for (int i = 0; i < rgba.Length; i++)
        {
            rgba[i] = (byte)(i + 1);
        }

        byte[] original = (byte[])rgba.Clone();

        var logo = SplashLogo.FromRgba(2, 3, rgba);
        Array.Fill(rgba, (byte)0xEE);

        Assert.Equal(2, logo.Width);
        Assert.Equal(3, logo.Height);
        Assert.Equal(original, logo.Rgba.ToArray());
    }

    [Fact]
    public void EmbeddedLogo_HashPinned()
    {
        Assert.Contains(ResourceName, typeof(SplashLogo).Assembly.GetManifestResourceNames());
        Assert.Equal(ResourceName, BuiltInLogos.BrutalResourceName);

        Assert.Equal(LogoFileSha256, Convert.ToHexStringLower(SHA256.HashData(EmbeddedBrutalPng())));
    }

    [Fact]
    public void BuiltIn_DecodesToLogoSize()
    {
        SplashLogo logo = BuiltInLogos.Brutal;

        Assert.Equal(712, logo.Width);
        Assert.Equal(168, logo.Height);
        Assert.Equal(PngDecoderTests.M0LogoSha256, Convert.ToHexStringLower(SHA256.HashData(logo.Rgba)));
        Assert.Same(logo, BuiltInLogos.Brutal);
    }

    [Fact]
    public void BuiltIn_MissingResource_Throws()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => BuiltInLogos.Load(null, "Missing.png"));

        Assert.Contains("missing its embedded resource Missing.png", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltIn_ResourceNotPng_ThrowsWithDecoderError()
    {
        var resource = new MemoryStream([1, 2, 3]);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => BuiltInLogos.Load(resource, "Broken.png"));

        Assert.Contains("embedded Broken.png doesn't decode", exception.Message, StringComparison.Ordinal);
        Assert.Contains("8-byte PNG signature", exception.Message, StringComparison.Ordinal);
        Assert.False(resource.CanRead, "The resource stream wasn't disposed.");
    }

    /// <summary>The embedded logo file's bytes, read from Runtime's manifest resource by its literal name.</summary>
    internal static byte[] EmbeddedBrutalPng()
    {
        using Stream stream = typeof(SplashLogo).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Manifest resource {ResourceName} not found.");
        byte[] png = new byte[stream.Length];
        stream.ReadExactly(png);
        return png;
    }

    /// <summary>What the decoder itself reports for <paramref name="png"/>: the container's error, else the pixels'.</summary>
    private static EngineError DecoderError(byte[] png)
    {
        Result<PngContainer> container = PngContainer.Read(png);
        return container.TryGetError(out EngineError error) ? error : PngDecoder.Decode(png, container.Value).Error;
    }
}
