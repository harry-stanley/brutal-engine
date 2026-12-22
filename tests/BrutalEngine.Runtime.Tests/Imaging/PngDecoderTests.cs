using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using BrutalEngine.Core;
using BrutalEngine.Runtime.Imaging;
using BrutalEngine.Runtime.Tests.Splash;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Imaging;

/// <summary>
/// Tests of the PNG pixel layer (docs/design/runtime.md section 5, "Decoding"): the BRUTAL logo against the M0 decoder,
/// each filter type from independently made fixtures, every malformed zlib stream, a decompression bomb and <c>tRNS</c>.
/// </summary>
public sealed class PngDecoderTests
{
    /// <summary>
    /// SHA-256 of the 712 x 168 x 4 RGBA bytes the M0 path gives for samples/HelloWindow/Assets/LOGO_BRUTAL_WHT.png:
    /// HelloWindow's <c>SplashLogo.Load</c> (SDL_LoadPNG, SDL_ConvertSurface to SDL_PIXELFORMAT_RGBA32, rows copied
    /// without the surface's pitch padding), hashed top row first by a scratch program on linux-x64 with SDL 3.4. Runtime's
    /// embedded logo is the same file byte for byte (<see cref="SplashLogoTests.EmbeddedLogo_HashPinned"/>).
    /// </summary>
    internal const string M0LogoSha256 = "db74be66177e57bf65f912d9be1c554b47956bdccff392e72f444d3e066153c7";

    /// <summary>The bomb's copies of 258 bytes: it inflates to 4,295,700,001 bytes, past 2^32, from about 4 MiB.</summary>
    private const long BombCopies = 16_650_000;

    /// <summary>Allowance over the decoder's own buffers for the stream objects and a mapped exception.</summary>
    private const long AllocationSlack = 64 * 1024;

    /// <summary>
    /// The 16x8 RGBA image the inflate rows wrap: the fixture formula with its last byte tuned so that the Adler-32 of
    /// the filtered rows ends in a 0x00 byte (see <see cref="Inflate_LastAdlerByteMissing_IsZero"/>).
    /// </summary>
    private static readonly byte[] _pixels = TunedPixels();

    /// <summary>The image's rows filtered with every type; the last row is filter 0, so its last byte is the raw one.</summary>
    private static readonly byte[] _image = PngBuilder.FilterRows(16, 4, _pixels, Filters);

    private static ReadOnlySpan<byte> Filters => [0, 1, 2, 3, 4, 2, 1, 0];

    /// <summary>Every rule of the inflate step, each with the message that names it.</summary>
    private static readonly Dictionary<string, (Func<byte[]> Png, string Message)> _inflateRules = new()
    {
        ["one byte short"] = (() => Rgba16x8(PngBuilder.Zlib(_image.AsSpan(0, _image.Length - 1))), "inflates to fewer bytes"),
        ["one byte long"] = (() => Rgba16x8(PngBuilder.Zlib([.. _image, 0])), "inflates to more bytes"),
        ["half the stream"] = (() => Rgba16x8(Zlib()[..(Zlib().Length / 2)]), "inflates to fewer bytes"),
        ["an empty IDAT"] = (() => Rgba16x8([]), "inflates to fewer bytes"),
        ["only the zlib header"] = (() => Rgba16x8([0x78, 0x9C]), "inflates to fewer bytes"),
        ["Adler-32 corrupted"] = (() => Rgba16x8(Flipped(Zlib(), ^1)), "isn't a valid zlib stream"),
        ["Adler-32 corrupted, read only after the rows are full"] = (() => Stored9x1771(adlerXor: 1), "isn't a valid zlib stream"),
        ["zlib header check corrupted"] = (() => Rgba16x8(Flipped(Zlib(), 1)), "isn't a valid zlib stream"),
        ["reserved deflate block type 3"] = (() => Rgba16x8([0x78, 0x01, 0x07, 0x00]), "isn't a valid zlib stream"),
        // FDICT set (0x78 0xBB passes the header check): the BCL reports it with its own IOException, not InvalidDataException.
        ["preset dictionary"] = (() => Rgba16x8([0x78, 0xBB, 0, 0, 0, 1, .. Zlib()[2..]]), "isn't a valid zlib stream"),
        ["a byte after the zlib stream"] = (() => Rgba16x8([.. Zlib(), 0]), "continues after the end of its zlib stream"),
        ["an IDAT chunk after the zlib stream"] = (() => Rgba16x8([.. Zlib(), 1, 2, 3], Zlib().Length), "continues after the end of its zlib stream"),
        ["Adler-32 missing"] = (() => Rgba16x8(Zlib()[..^4]), "ends before its zlib stream does"),
        ["last Adler-32 byte missing"] = (() => Rgba16x8(Zlib()[..^1]), "ends before its zlib stream does"),
    };

    public static TheoryData<string> InflateRules => [.. _inflateRules.Keys];

    [Fact]
    public void BrutalLogo_MatchesM0Hash()
    {
        byte[] png = SplashLogoTests.EmbeddedBrutalPng();

        (PngHeader header, byte[] rgba) = DecodeValid(png);

        Assert.Equal(new PngHeader(712, 168, true), header);
        Assert.Equal(712 * 168 * 4, rgba.Length);
        Assert.Equal(M0LogoSha256, Convert.ToHexStringLower(SHA256.HashData(rgba)));
    }

    [Theory]
    [InlineData("filter-0-rgba.png", 7, 5, 4)]
    [InlineData("filter-1-rgba.png", 7, 5, 4)]
    [InlineData("filter-2-rgba.png", 7, 5, 4)]
    [InlineData("filter-3-rgba.png", 7, 5, 4)]
    [InlineData("filter-4-rgba.png", 7, 5, 4)]
    [InlineData("mixed-rgb.png", 7, 8, 3)]
    public void FilterType_Decodes(string fixture, int width, int height, int channels)
    {
        byte[] png = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "tests", "BrutalEngine.Runtime.Tests", "Imaging", "Fixtures", fixture));

        (_, byte[] rgba) = DecodeValid(png);

        byte[] expected = Rgba(FixturePixels(width, height, channels), channels, PngContainer.NoTransparentColour);
        Assert.Equal(expected, rgba);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(255, 7)]
    public void BadFilter_InvalidData(byte filter, int row)
    {
        byte[] rows = (byte[])_image.Clone();
        rows[row * ((16 * 4) + 1)] = filter;

        Result<byte[]> result = Decode(Rgba16x8(PngBuilder.Zlib(rows)));

        AssertInvalidData(result, "filter type must be 0-4");
    }

    [Theory]
    [MemberData(nameof(InflateRules))]
    public void Inflate_ShortLongCorruptTrailing_InvalidData(string rule)
    {
        (Func<byte[]> png, string message) = _inflateRules[rule];

        Result<byte[]> result = Decode(png());

        AssertInvalidData(result, message);
    }

    [Fact]
    public void Paeth_LeftTiesUpperLeft_PicksLeft()
    {
        // A 2x2 RGBA image, every channel alike. Row 0 (filter 0) is c = 100, b = 110. Row 1 (filter 4), PNG
        // specification section 9.4:
        //   pixel 0: a = 0, b = 100, c = 0, so p = 100, pa = 100, pb = 0, pc = 100: predictor b.
        //   Raw 80 is stored as (80 - 100) & 255 = 236.
        //   pixel 1: a = 80, b = 110, c = 100 (a = c - 2y, b = c + y with y = 10), so p = 90, pa = 10, pb = 20,
        //   pc = 10: pa == pc < pb, a tie the specification gives to a. Raw 7 is stored as (7 - 80) & 255 = 183;
        //   predictor c would give 27.
        byte[] rows =
        [
            0, 100, 100, 100, 100, 110, 110, 110, 110,
            4, 236, 236, 236, 236, 183, 183, 183, 183,
        ];

        (_, byte[] rgba) = DecodeValid(PngBuilder.Image(2, 2, 6, PngBuilder.Zlib(rows)));

        byte[] expected = [100, 100, 100, 100, 110, 110, 110, 110, 80, 80, 80, 80, 7, 7, 7, 7];
        Assert.Equal(expected, rgba);
    }

    [Fact]
    public void Inflate_LastAdlerByteMissing_IsZero()
    {
        // The row above drops a 0x00 byte, so a decoder that appends a zero guard byte sees a complete stream: only the
        // position check can catch it. Adler-32's low byte is (1 + the sum of the bytes) mod 65521's low byte.
        Assert.Equal(0, ((1 + _image.Sum(b => (long)b)) % 65521) & 0xFF);
        Assert.Equal(0, Zlib()[^1]);
    }

    [Fact]
    public void Inflate_SplitAcrossIdatChunks_Decodes()
    {
        byte[] zlib = Zlib();
        byte[] png = PngBuilder.Image(16, 8, 6, zlib, null, 1, 1, 2, zlib.Length / 2, zlib.Length - 1, zlib.Length);

        (_, byte[] rgba) = DecodeValid(png);

        Assert.Equal(_pixels, rgba);
    }

    [Fact]
    public void Inflate_AdlerPastInputBuffer_Decodes()
    {
        (_, byte[] rgba) = DecodeValid(Stored9x1771(adlerXor: 0));

        Assert.Equal(new byte[9 * 1771 * 4], rgba);
    }

    [Fact]
    public void Bomb_StopsAtExpectedLength()
    {
        // Its Adler-32 is wrong: a decoder that inflated the whole bomb, even through a small buffer, would report that.
        byte[] bomb = PngBuilder.Bomb(BombCopies, adlerXor: 1);
        byte[] png = PngBuilder.Image(1, 1, 6, bomb);
        PngContainer container = PngContainer.Read(png).Value;
        _ = Decode(PngBuilder.Image(1, 1, 6, PngBuilder.Bomb(1)));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Result<byte[]> result = PngDecoder.Decode(png, container);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // A 1x1 RGBA image needs 5 bytes: the decoder copies the IDAT data and stops one byte past those 5, long before
        // the checksum.
        Assert.InRange(bomb.Length, 4_000_000, 4_400_000);
        Assert.InRange(allocated, 0, bomb.Length + AllocationSlack);
        AssertInvalidData(result, "inflates to more bytes");
    }

    [Fact]
    public void BombBuilder_InflatesTo258ZerosPerCopy()
    {
        // Checks the test's own bomb with the BCL alone, so the bomb row can't pass on a stream that is merely corrupt.
        using var zlib = new ZLibStream(new MemoryStream(PngBuilder.Bomb(1_000)), CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);

        Assert.Equal(1 + (258 * 1_000), output.Length);
        Assert.All(output.ToArray(), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Trns_OnRgb()
    {
        // tRNS samples are 16-bit; at bit depth 8 only their low bytes, 0x34 0x78 0xBC, count.
        byte[] trns = [0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC];
        byte[] pixels =
        [
            0x34, 0x78, 0xBC, 0x35, 0x78, 0xBC, 0x34, 0x79, 0xBC, 0x34, 0x78, 0xBD,
            0x12, 0x56, 0x9A, 0xBC, 0x78, 0x34, 0x00, 0x00, 0x00, 0x34, 0x78, 0xBC,
        ];
        byte[] png = PngBuilder.Image(4, 2, 2, PngBuilder.Zlib(PngBuilder.FilterRows(4, 3, pixels, [1, 4])), trns);

        (_, byte[] rgba) = DecodeValid(png);

        byte[] expected =
        [
            0x34, 0x78, 0xBC, 0, 0x35, 0x78, 0xBC, 255, 0x34, 0x79, 0xBC, 255, 0x34, 0x78, 0xBD, 255,
            0x12, 0x56, 0x9A, 255, 0xBC, 0x78, 0x34, 255, 0x00, 0x00, 0x00, 255, 0x34, 0x78, 0xBC, 0,
        ];
        Assert.Equal(expected, rgba);
    }

    /// <summary>The fixtures' pixel formula, as make_fixtures.py writes it.</summary>
    internal static byte FixturePixel(int x, int y, int c) => (byte)((x * 41) + (y * 73) + (c * 101) + (x * y * 29) + ((x ^ y) * 17));

    /// <summary>Expands raw RGB or RGBA pixels to RGBA, with alpha 0 on the <c>0xRRGGBB</c> colour <paramref name="transparentRgb"/>.</summary>
    internal static byte[] Rgba(ReadOnlySpan<byte> pixels, int channels, int transparentRgb)
    {
        if (channels == 4)
        {
            return pixels.ToArray();
        }

        byte[] rgba = new byte[pixels.Length / 3 * 4];
        for (int i = 0; i < pixels.Length / 3; i++)
        {
            pixels.Slice(i * 3, 3).CopyTo(rgba.AsSpan(i * 4));
            int rgb = (pixels[i * 3] << 16) | (pixels[(i * 3) + 1] << 8) | pixels[(i * 3) + 2];
            rgba[(i * 4) + 3] = rgb == transparentRgb ? (byte)0 : (byte)255;
        }

        return rgba;
    }

    internal static Result<byte[]> Decode(byte[] png) => PngDecoder.Decode(png, PngContainer.Read(png).Value);

    internal static void AssertInvalidData(Result<byte[]> result, string message)
    {
        Assert.True(result.IsFailure, "Expected InvalidData, got success.");
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Contains(message, result.Error.Message, StringComparison.Ordinal);
    }

    private static (PngHeader Header, byte[] Rgba) DecodeValid(byte[] png)
    {
        PngContainer container = PngContainer.Read(png).Value;
        Result<byte[]> result = PngDecoder.Decode(png, container);
        Assert.True(result.IsSuccess, result.ToString());
        return (container.Header, result.Value);
    }

    private static byte[] FixturePixels(int width, int height, int channels)
    {
        byte[] pixels = new byte[width * height * channels];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < channels; c++)
                {
                    pixels[(((y * width) + x) * channels) + c] = FixturePixel(x, y, c);
                }
            }
        }

        return pixels;
    }

    private static byte[] TunedPixels()
    {
        byte[] pixels = FixturePixels(16, 8, 4);
        for (int value = 0; value < 256; value++)
        {
            pixels[^1] = (byte)value;
            if (((1 + PngBuilder.FilterRows(16, 4, pixels, Filters).Sum(b => (long)b)) % 65521 & 0xFF) == 0)
            {
                return pixels;
            }
        }

        throw new InvalidOperationException("No last byte gives an Adler-32 ending in 0x00.");
    }

    private static byte[] Zlib() => PngBuilder.Zlib(_image);

    private static byte[] Rgba16x8(byte[] zlib, params int[] cuts) => PngBuilder.Image(16, 8, 6, zlib, null, cuts);

    /// <summary>
    /// A 9x1771 RGBA image of zeros (1,771 rows of 37 bytes: 65,527) in one stored block, so its Adler-32 sits at offsets
    /// 65,534-65,537 of the IDAT data, across offset 65,536. ZLibStream reads its input in blocks of its buffer's size
    /// (8 KiB on .NET 11, DeflateStream's buffer), so with any power-of-two buffer up to 64 KiB the rows fill before zlib
    /// has the whole checksum: only reading on to the stream's end checks it.
    /// </summary>
    private static byte[] Stored9x1771(uint adlerXor) => PngBuilder.Image(9, 1771, 6, PngBuilder.StoredZlib(new byte[1771 * 37], adlerXor));

    private static byte[] Flipped(byte[] bytes, Index at)
    {
        byte[] copy = (byte[])bytes.Clone();
        copy[at] ^= 0x01;
        return copy;
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BrutalEngine.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("BrutalEngine.slnx not found above " + AppContext.BaseDirectory);
    }
}
