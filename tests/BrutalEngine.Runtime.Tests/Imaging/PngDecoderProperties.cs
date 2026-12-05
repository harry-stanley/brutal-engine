using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Runtime.Imaging;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Runtime.Tests.Imaging;

/// <summary>
/// Property tests of the PNG pixel layer (docs/design/runtime.md section 5, "Decoding"): random images round-trip
/// through the test-side encoder, and random or damaged <c>IDAT</c> data in valid containers fails cleanly within the
/// output bound.
/// </summary>
public sealed class PngDecoderProperties
{
    private const int MinIterations = 2_000;
    private const int MaxIterations = 50_000;
    private const ulong Seed = 0x0376_5EED_0000_0001;

    /// <summary>Allowance over the decoder's own buffers for the stream objects and a mapped exception.</summary>
    private const long AllocationSlack = 64 * 1024;

    private static readonly CompressionLevel[] _levels =
        [CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.Optimal, CompressionLevel.SmallestSize];

    /// <summary>
    /// Random images: sizes from 1x1, RGB or RGBA, samples either random or drawn from a few values (so Paeth ties,
    /// flat runs and tRNS hits are common), a filter per row, every compression level, and IDAT cut at random points.
    /// </summary>
    private static readonly Gen<Image> _images =
        from width in Gen.Int[1, 24]
        from height in Gen.Int[1, 12]
        from alpha in Gen.Bool
        from palette in Gen.Byte.Array[1, 3]
        from fewValues in Gen.Bool
        from pixels in (fewValues ? Gen.Int[0, palette.Length - 1].Select(i => palette[i]) : Gen.Byte).Array[width * height * (alpha ? 4 : 3)]
        from filters in Gen.Byte[0, 4].Array[height]
        from level in Gen.Int[0, _levels.Length - 1]
        from cuts in Gen.Int[0, int.MaxValue].Array[0, 4]
        from transparentPixel in Gen.Int[-1, (width * height) - 1]
        from highBytes in Gen.Byte.Array[3]
        select new Image(width, height, alpha, pixels, filters, _levels[level], cuts, alpha ? -1 : transparentPixel, highBytes);

    /// <summary>
    /// Valid containers around random IDAT data: raw random bytes, or a zlib stream of rows a little short or long, with
    /// some invalid filter bytes, then kept, truncated, overwritten or extended.
    /// </summary>
    private static readonly Gen<Input> _inputs =
        from width in Gen.Int[1, 8]
        from height in Gen.Int[1, 6]
        from alpha in Gen.Bool
        from trns in Gen.Bool
        from random in Gen.Frequency((1, Gen.Const(true)), (6, Gen.Const(false)))
        from randomBytes in Gen.Byte.Array[0, 64]
        from delta in Gen.Frequency((6, Gen.Const(0)), (1, Gen.Int[-2, 2]))
        from samples in Gen.Byte.Array[(height * ((width * 4) + 1)) + 2]
        from filters in Gen.Frequency((19, Gen.Byte[0, 4]), (1, Gen.Byte)).Array[height]
        from damage in Gen.Int[0, 5]
        from at in Gen.Int[0, 1_000]
        from value in Gen.Byte
        from cuts in Gen.Int[0, int.MaxValue].Array[0, 3]
        select Input.Create(width, height, alpha, trns, random ? randomBytes : null, delta, samples, filters, damage, at, value, cuts);

    [Fact]
    public void RoundTrip()
    {
        _images.Sample(image =>
        {
            int channels = image.Alpha ? 4 : 3;
            byte[] zlib = PngBuilder.Zlib(PngBuilder.FilterRows(image.Width, channels, image.Pixels, image.Filters), image.Level);
            (byte[]? trns, int transparentRgb) = image.Transparency();
            byte[] png = PngBuilder.Image((uint)image.Width, (uint)image.Height, image.Alpha ? (byte)6 : (byte)2, zlib, trns, Cuts(image.Cuts, zlib.Length));

            Result<byte[]> result = PngDecoderTests.Decode(png);

            Assert.True(result.IsSuccess, result.ToString());
            Assert.Equal(PngDecoderTests.Rgba(image.Pixels, channels, transparentRgb), result.Value);
        }, iter: 2_000);
    }

    [Fact]
    public void RandomIdat_NeverThrowsWithinBound()
    {
        var messages = new HashSet<string>(StringComparer.Ordinal);
        int successes = 0;
        _ = PngDecoderTests.Decode(PngBuilder.Image(1, 1, 6, PngBuilder.Zlib([0, 1, 2, 3, 4])));
        _ = PngDecoderTests.Decode(PngBuilder.Image(1, 1, 6, [0x78, 0x01, 0x07]));

        uint stream = 0;
        for (; stream < MaxIterations && (stream < MinIterations || successes < 50 || messages.Count < 6); stream++)
        {
            Input input = _inputs.Generate(new PCG(stream, Seed), null, out _);
            try
            {
                PngContainer container = PngContainer.Read(input.Png).Value;
                long before = GC.GetAllocatedBytesForCurrentThread();
                Result<byte[]> result = PngDecoder.Decode(input.Png, container);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

                // The IDAT copy plus its guard byte, the filtered rows and the RGBA result: never more output than that.
                PngHeader header = container.Header;
                long bound = input.IdatLength + 1 + ((long)header.Height * (1 + (header.Width * header.BytesPerPixel))) + ((long)header.Width * header.Height * 4);
                Assert.InRange(allocated, 0, bound + AllocationSlack);
                if (result.TryGetValue(out byte[]? rgba))
                {
                    successes++;
                    Assert.Equal(header.Width * header.Height * 4, rgba.Length);
                }
                else
                {
                    Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
                    _ = messages.Add(result.Error.Message);
                }
            }
            catch (Exception exception)
            {
                throw new XunitException($"Sample {stream} (PCG stream {stream}, seed 0x{Seed:X}) failed: {Convert.ToHexString(input.Png)}", exception);
            }
        }

        // Fewer, more, corrupt, trailing data, ends early and the filter type: every pixel-layer message is reached.
        Assert.True(successes >= 50 && messages.Count == 6, $"After {stream} samples: {successes} valid, messages: {string.Join(" | ", messages)}");
    }

    private static int[] Cuts(int[] seeds, int length) => [.. seeds.Select(seed => seed % (length + 1)).Order()];

    private sealed record Image(
        int Width, int Height, bool Alpha, byte[] Pixels, byte[] Filters, CompressionLevel Level, int[] Cuts, int TransparentPixel, byte[] HighBytes)
    {
        /// <summary>The tRNS chunk (the chosen pixel's colour, with random high bytes the decoder must ignore) and its colour.</summary>
        public (byte[]? Trns, int TransparentRgb) Transparency()
        {
            if (TransparentPixel < 0)
            {
                return (null, PngContainer.NoTransparentColour);
            }

            ReadOnlySpan<byte> rgb = Pixels.AsSpan(TransparentPixel * 3, 3);
            return ([HighBytes[0], rgb[0], HighBytes[1], rgb[1], HighBytes[2], rgb[2]], (rgb[0] << 16) | (rgb[1] << 8) | rgb[2]);
        }
    }

    private sealed record Input(byte[] Png, int IdatLength)
    {
        public static Input Create(
            int width, int height, bool alpha, bool trns, byte[]? randomBytes, int delta, byte[] samples, byte[] filters, int damage, int at, byte value, int[] cuts)
        {
            int stride = width * (alpha ? 4 : 3);
            byte[] rows = samples[..((height * (stride + 1)) + delta)];
            for (int y = 0; y < height && y * (stride + 1) < rows.Length; y++)
            {
                rows[y * (stride + 1)] = filters[y];
            }

            byte[] idat = randomBytes ?? PngBuilder.Zlib(rows);
            idat = damage switch
            {
                3 => idat[..Math.Max(0, idat.Length - 1 - (at % 4))],
                4 when idat.Length > 0 => [.. idat[..(at % idat.Length)], value, .. idat[((at % idat.Length) + 1)..]],
                5 => [.. idat, .. Enumerable.Repeat(value, 1 + (at % 3))],
                _ => idat,
            };
            byte[]? trnsData = trns && !alpha ? [0, samples[0], 0, samples[1], 0, samples[2]] : null;
            return new(PngBuilder.Image((uint)width, (uint)height, alpha ? (byte)6 : (byte)2, idat, trnsData, Cuts(cuts, idat.Length)), idat.Length);
        }
    }
}
