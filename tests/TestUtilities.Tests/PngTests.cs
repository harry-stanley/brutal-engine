using System;
using System.Buffers.Binary;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using Xunit;

namespace BrutalEngine.TestUtilities.Tests;

/// <summary>The test-only PNG writer and reader: 8-bit RGBA round trips, an outside encoder's file, and every refusal.</summary>
public sealed class PngTests
{
    // A 2x2 image written by Python's zlib and struct (mkpng.py in the pull request): red, green / blue, white at alpha
    // 128, rows with filter type 0, a tEXt chunk ("Comment", "python zlib") before the one IDAT chunk.
    private static readonly byte[] _external2x2 =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00,
        0x02, 0x00, 0x00, 0x00, 0x02, 0x08, 0x06, 0x00, 0x00, 0x00, 0x72, 0xB6, 0x0D, 0x24, 0x00, 0x00, 0x00, 0x13, 0x74,
        0x45, 0x58, 0x74, 0x43, 0x6F, 0x6D, 0x6D, 0x65, 0x6E, 0x74, 0x00, 0x70, 0x79, 0x74, 0x68, 0x6F, 0x6E, 0x20, 0x7A,
        0x6C, 0x69, 0x62, 0x8A, 0x84, 0x24, 0xE4, 0x00, 0x00, 0x00, 0x13, 0x49, 0x44, 0x41, 0x54, 0x78, 0xDA, 0x63, 0xF8,
        0xCF, 0xC0, 0xF0, 0x1F, 0x0C, 0x81, 0x34, 0x08, 0x34, 0x00, 0x00, 0x49, 0x49, 0x09, 0x78, 0x9C, 0x51, 0x17, 0x92,
        0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(17, 5)]
    [InlineData(64, 64)]
    [InlineData(Png.MaxDimension, 1)]
    [InlineData(1, Png.MaxDimension)]
    public void RoundTrip(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        new Random(width * 1000 + height).NextBytes(pixels);
        pixels[0] = 0;
        pixels[^1] = 255;

        byte[] png = Png.Encode(new Size(width, height), pixels);
        byte[] decoded = Png.Decode(png, out Size size);

        Assert.Equal(new Size(width, height), size);
        Assert.Equal(pixels, decoded);
    }

    [Fact]
    public void Encode_WritesSignatureAndHeader()
    {
        // The signature and the IHDR chunk of a 3x2, 8-bit RGBA, non-interlaced image; the CRC (9D 74 66 1A) is
        // Python's zlib.crc32 over the chunk type and data.
        byte[] expected =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00,
            0x00, 0x03, 0x00, 0x00, 0x00, 0x02, 0x08, 0x06, 0x00, 0x00, 0x00, 0x9D, 0x74, 0x66, 0x1A,
        ];

        byte[] png = Png.Encode(new Size(3, 2), new byte[24]);

        Assert.Equal(expected, png.AsSpan(0, expected.Length).ToArray());
        Assert.Equal([0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82], png.AsSpan(png.Length - 12).ToArray());
    }

    [Fact]
    public void Encode_ChunksCarryValidCrcs()
    {
        byte[] png = Png.Encode(new Size(5, 3), Pattern(5, 3));

        int chunks = 0;
        for (int offset = 8; offset < png.Length; chunks++)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + length));
            Assert.Equal(ReferenceCrc(png.AsSpan(offset + 4, length + 4)), crc);
            offset += 12 + length;
        }

        Assert.Equal(3, chunks);
    }

    [Fact]
    public void Decode_OutsideEncoder_ReadsPixels()
    {
        byte[] pixels = Png.Decode(_external2x2, out Size size);

        Assert.Equal(new Size(2, 2), size);
        Assert.Equal([255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 128], pixels);
    }

    [Fact]
    public void Decode_SplitImageData_ConcatenatesChunks()
    {
        byte[] pixels = Pattern(4, 4);
        byte[] zlib = Deflate(Filtered(4, 4, pixels, 0));
        int half = zlib.Length / 2;

        byte[] png = Build(Header(4, 4), Chunk("IDAT", zlib.AsSpan(0, half)), Chunk("IDAT", zlib.AsSpan(half)), Chunk("IEND", []));

        Assert.Equal(pixels, Png.Decode(png, out _));
    }

    [Fact]
    public void Encode_BadSize_Throws()
    {
        Assert.Equal("size", Assert.Throws<ArgumentOutOfRangeException>(() => Png.Encode(new Size(0, 1), [])).ParamName);
        Assert.Equal("size", Assert.Throws<ArgumentOutOfRangeException>(() => Png.Encode(new Size(1, 0), [])).ParamName);
        Assert.Equal("size", Assert.Throws<ArgumentOutOfRangeException>(() => Png.Encode(new Size(-1, 1), [])).ParamName);
        Assert.Equal("size", Assert.Throws<ArgumentOutOfRangeException>(() => Png.Encode(new Size(1, -1), [])).ParamName);
    }

    [Fact]
    public void Encode_TooLarge_Throws()
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => Png.Encode(new Size(Png.MaxDimension + 1, 1), []));
        Assert.Equal("size", exception.ParamName);
        exception = Assert.Throws<ArgumentOutOfRangeException>(() => Png.Encode(new Size(1, Png.MaxDimension + 1), []));
        Assert.Equal("size", exception.ParamName);
    }

    [Theory]
    [InlineData(23)]
    [InlineData(25)]
    public void Encode_WrongPixelCount_Throws(int length)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => Png.Encode(new Size(3, 2), new byte[length]));

        Assert.Equal("rgba", exception.ParamName);
        Assert.Contains("24 bytes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decode_BadSignature_Throws()
    {
        byte[] png = Png.Encode(new Size(1, 1), new byte[4]);
        png[1] ^= 0x20;

        AssertInvalid(png, "not a PNG");
    }

    [Fact]
    public void Decode_CrcMismatch_Throws()
    {
        byte[] png = Png.Encode(new Size(2, 1), new byte[8]);
        png[^1] ^= 1;

        AssertInvalid(png, "CRC mismatch in IEND");
    }

    [Fact]
    public void Decode_CorruptHeaderCrc_Throws()
    {
        byte[] png = Png.Encode(new Size(2, 1), new byte[8]);
        png[20] ^= 1;

        AssertInvalid(png, "CRC mismatch in IHDR");
    }

    [Theory]
    [InlineData(8, 16, "bit depth 16")]
    [InlineData(9, 2, "color type 2")]
    [InlineData(10, 1, "compression method 1")]
    [InlineData(11, 1, "filter method 1")]
    [InlineData(12, 1, "interlace method 1")]
    public void Decode_UnsupportedFormat_Throws(int field, byte value, string message)
    {
        byte[] data = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(data, 1);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), 1);
        data[8] = 8;
        data[9] = 6;
        data[field] = value;

        AssertInvalid(Build(Chunk("IHDR", data), Chunk("IDAT", Deflate([0, 1, 2, 3, 4])), Chunk("IEND", [])), message);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(Png.MaxDimension + 1, 1)]
    [InlineData(1, Png.MaxDimension + 1)]
    public void Decode_BadDimensions_Throws(int width, int height)
    {
        AssertInvalid(Build(Header(width, height), Chunk("IDAT", Deflate([0])), Chunk("IEND", [])), "size");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Decode_RowFilter_Throws(byte filter)
    {
        byte[] png = Build(Header(2, 2), Chunk("IDAT", Deflate(Filtered(2, 2, Pattern(2, 2), filter))), Chunk("IEND", []));

        AssertInvalid(png, $"filter type {filter}");
    }

    [Fact]
    public void Decode_SecondRowFiltered_Throws()
    {
        byte[] raw = Filtered(2, 2, Pattern(2, 2), 0);
        raw[9] = 2;

        AssertInvalid(Build(Header(2, 2), Chunk("IDAT", Deflate(raw)), Chunk("IEND", [])), "filter type 2");
    }

    [Fact]
    public void Decode_ImageDataTooShort_Throws()
    {
        byte[] raw = Filtered(2, 2, Pattern(2, 2), 0);

        AssertInvalid(Build(Header(2, 2), Chunk("IDAT", Deflate(raw.AsSpan(0, raw.Length - 1))), Chunk("IEND", [])), "too short");
    }

    [Fact]
    public void Decode_ImageDataTooLong_Throws()
    {
        byte[] raw = [.. Filtered(2, 2, Pattern(2, 2), 0), 0];

        AssertInvalid(Build(Header(2, 2), Chunk("IDAT", Deflate(raw)), Chunk("IEND", [])), "too long");
    }

    [Fact]
    public void Decode_CorruptImageData_Throws()
    {
        AssertInvalid(Build(Header(1, 1), Chunk("IDAT", [0x78, 0xDA, 0xFF, 0xFF, 0xFF]), Chunk("IEND", [])), "image data");
    }

    // ZLibStream treats a stream whose Adler-32 trailer is cut off as a normal end, so the reader checks the trailer
    // itself; the chunk CRCs are recomputed, so only that check can see it.
    [Theory]
    [InlineData(4)]
    [InlineData(1)]
    public void Decode_AdlerTrailerCut_Throws(int cut)
    {
        byte[] zlib = Deflate(Filtered(3, 2, Pattern(3, 2), 0));

        AssertInvalid(Build(Header(3, 2), Chunk("IDAT", zlib.AsSpan(0, zlib.Length - cut)), Chunk("IEND", [])), "Adler-32");
    }

    [Fact]
    public void Decode_AdlerTrailerWrong_Throws()
    {
        byte[] zlib = Deflate(Filtered(3, 2, Pattern(3, 2), 0));
        zlib[^1] ^= 1;

        AssertInvalid(Build(Header(3, 2), Chunk("IDAT", zlib), Chunk("IEND", [])), "image data");
    }

    // The writer's side: the IDAT data ends with the Adler-32 of the filtered rows, computed here independently.
    [Fact]
    public void Encode_ImageDataEndsWithAdler32()
    {
        byte[] pixels = Pattern(5, 3);
        byte[] png = Png.Encode(new Size(5, 3), pixels);
        int idat = 33;
        int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(idat));

        uint trailer = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(idat + 8 + length - 4));

        Assert.Equal(ReferenceAdler32(Filtered(5, 3, pixels, 0)), trailer);
    }

    [Fact]
    public void Decode_NoImageData_Throws()
    {
        AssertInvalid(Build(Header(1, 1), Chunk("IEND", [])), "no IDAT");
    }

    [Fact]
    public void Decode_HeaderNotFirst_Throws()
    {
        AssertInvalid(Build(Chunk("tEXt", [0x41, 0]), Header(1, 1), Chunk("IDAT", Deflate(new byte[5])), Chunk("IEND", [])), "IHDR first");
    }

    [Fact]
    public void Decode_ShortHeader_Throws()
    {
        AssertInvalid(Build(Chunk("IHDR", new byte[12]), Chunk("IDAT", Deflate(new byte[5])), Chunk("IEND", [])), "IHDR first");
    }

    [Fact]
    public void Decode_SecondHeader_Throws()
    {
        AssertInvalid(Build(Header(1, 1), Header(1, 1), Chunk("IDAT", Deflate(new byte[5])), Chunk("IEND", [])), "unsupported chunk IHDR");
    }

    [Fact]
    public void Decode_UnknownCriticalChunk_Throws()
    {
        byte[] png = Build(Header(1, 1), Chunk("PLTE", [0, 0, 0]), Chunk("IDAT", Deflate(new byte[5])), Chunk("IEND", []));

        AssertInvalid(png, "unsupported chunk PLTE");
    }

    [Fact]
    public void Decode_MissingEnd_Throws()
    {
        AssertInvalid(Build(Header(1, 1), Chunk("IDAT", Deflate(new byte[5]))), "IEND");
    }

    [Fact]
    public void Decode_DataAfterEnd_Throws()
    {
        byte[] png = [.. Png.Encode(new Size(1, 1), new byte[4]), 0];

        AssertInvalid(png, "after IEND");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(13)]
    public void Decode_Truncated_Throws(int cut)
    {
        byte[] png = Png.Encode(new Size(2, 2), Pattern(2, 2));

        AssertInvalid(png.AsSpan(0, png.Length - cut).ToArray(), "truncated");
    }

    [Fact]
    public void Decode_ChunkLengthOverflow_Throws()
    {
        byte[] png = Png.Encode(new Size(1, 1), new byte[4]);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(33), 0x8000_0000);

        AssertInvalid(png, "truncated");
    }

    private static void AssertInvalid(byte[] png, string message)
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Png.Decode(png, out _));
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    private static byte[] Pattern(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i * 37 + 11);
        }

        return pixels;
    }

    private static byte[] Filtered(int width, int height, byte[] pixels, byte filter)
    {
        int stride = width * 4;
        byte[] raw = new byte[height * (stride + 1)];
        for (int y = 0; y < height; y++)
        {
            raw[y * (stride + 1)] = filter;
            pixels.AsSpan(y * stride, stride).CopyTo(raw.AsSpan(y * (stride + 1) + 1));
        }

        return raw;
    }

    private static byte[] Deflate(ReadOnlySpan<byte> raw)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        return output.ToArray();
    }

    private static byte[] Header(int width, int height)
    {
        byte[] data = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(data, width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), height);
        data[8] = 8;
        data[9] = 6;
        return Chunk("IHDR", data);
    }

    private static byte[] Chunk(string type, ReadOnlySpan<byte> data)
    {
        byte[] chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        for (int i = 0; i < 4; i++)
        {
            chunk[4 + i] = (byte)type[i];
        }

        data.CopyTo(chunk.AsSpan(8));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), ReferenceCrc(chunk.AsSpan(4, 4 + data.Length)));
        return chunk;
    }

    private static byte[] Build(params byte[][] chunks)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        foreach (byte[] chunk in chunks)
        {
            output.Write(chunk);
        }

        return output.ToArray();
    }

    // Adler-32 (RFC 1950 section 8.2), written independently of the code under test.
    private static uint ReferenceAdler32(ReadOnlySpan<byte> bytes)
    {
        ulong a = 1;
        ulong b = 0;
        foreach (byte value in bytes)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }

        return (uint)((b << 16) | a);
    }

    // A table-driven CRC-32 (ISO 3309, reflected 0xEDB88320), written independently of the code under test.
    private static uint ReferenceCrc(ReadOnlySpan<byte> bytes)
    {
        Span<uint> table = stackalloc uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[(int)n] = c;
        }

        uint crc = 0xFFFFFFFFu;
        foreach (byte b in bytes)
        {
            crc = table[(int)((crc ^ b) & 0xFF)] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }
}
