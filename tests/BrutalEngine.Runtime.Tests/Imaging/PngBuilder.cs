using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace BrutalEngine.Runtime.Tests.Imaging;

/// <summary>
/// The test-side chunk writer: builds PNG containers byte by byte, with optional broken lengths and CRCs. It computes
/// CRC-32 with its own bitwise reference (the PNG specification's sample code, one bit at a time), independent of the
/// table-driven code under test.
/// </summary>
internal sealed class PngBuilder
{
    private readonly List<byte> _bytes = [];

    /// <summary>Gets the PNG signature, from the PNG specification (section 5.2): 137 80 78 71 13 10 26 10.</summary>
    public static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public int Length => _bytes.Count;

    public static PngBuilder WithSignature() => new PngBuilder().Raw(Signature);

    /// <summary>The smallest container the reader accepts: the signature, IHDR, one IDAT and IEND.</summary>
    public static byte[] Minimal(uint width = 3, uint height = 2, byte colourType = 6) =>
        WithSignature().Ihdr(width, height, colourType: colourType).Idat(0x78, 0x9C).Iend().ToArray();

    /// <summary>A valid container of exactly <paramref name="totalLength"/> bytes, filled by an ancillary chunk.</summary>
    public static byte[] Padded(int totalLength)
    {
        byte[] head = WithSignature().Ihdr().ToArray();
        byte[] tail = new PngBuilder().Idat(0x78, 0x9C).Iend().ToArray();
        int fillerLength = totalLength - head.Length - tail.Length - 12;
        byte[] png = new byte[totalLength];
        head.CopyTo(png, 0);
        Span<byte> filler = png.AsSpan(head.Length, 12 + fillerLength);
        BinaryPrimitives.WriteUInt32BigEndian(filler, (uint)fillerLength);
        "skIp"u8.CopyTo(filler[4..]);
        BinaryPrimitives.WriteUInt32BigEndian(filler[(8 + fillerLength)..], ReferenceCrc(filler.Slice(4, 4 + fillerLength)));
        tail.CopyTo(png, totalLength - tail.Length);
        return png;
    }

    /// <summary>The 13 bytes of an IHDR chunk's data (PNG specification section 11.2.2).</summary>
    public static byte[] IhdrData(
        uint width = 3, uint height = 2, byte bitDepth = 8, byte colourType = 6, byte compression = 0, byte filter = 0, byte interlace = 0)
    {
        byte[] data = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(data, width);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), height);
        data[8] = bitDepth;
        data[9] = colourType;
        data[10] = compression;
        data[11] = filter;
        data[12] = interlace;
        return data;
    }

    /// <summary>The bitwise CRC-32 over a chunk's type and data, written from the PNG specification's sample code.</summary>
    public static uint ReferenceCrc(ReadOnlySpan<byte> typeAndData)
    {
        uint c = 0xFFFF_FFFF;
        foreach (byte b in typeAndData)
        {
            c ^= b;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB8_8320 ^ (c >> 1) : c >> 1;
            }
        }

        return ~c;
    }

    public PngBuilder Raw(params ReadOnlySpan<byte> bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }

    /// <summary>Writes a chunk: its length (the data's unless given), type, data and CRC-32 XOR <paramref name="crcXor"/>.</summary>
    public PngBuilder Chunk(string type, ReadOnlySpan<byte> data, uint crcXor = 0, uint? length = null)
    {
        byte[] typeAndData = [.. Encoding.Latin1.GetBytes(type), .. data];
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(word, length ?? (uint)data.Length);
        _bytes.AddRange(word);
        _bytes.AddRange(typeAndData);
        BinaryPrimitives.WriteUInt32BigEndian(word, ReferenceCrc(typeAndData) ^ crcXor);
        _bytes.AddRange(word);
        return this;
    }

    public PngBuilder Ihdr(
        uint width = 3, uint height = 2, byte bitDepth = 8, byte colourType = 6, byte compression = 0, byte filter = 0, byte interlace = 0) =>
        Chunk("IHDR", IhdrData(width, height, bitDepth, colourType, compression, filter, interlace));

    public PngBuilder Idat(params ReadOnlySpan<byte> data) => Chunk("IDAT", data);

    public PngBuilder Iend() => Chunk("IEND", []);

    public byte[] ToArray() => [.. _bytes];

    /// <summary>
    /// The test-side encoder: a whole PNG whose IDAT data is <paramref name="zlib"/>, cut into one IDAT chunk per
    /// <paramref name="cuts"/> boundary (offsets into <paramref name="zlib"/>, ascending; repeats give empty chunks).
    /// </summary>
    public static byte[] Image(uint width, uint height, byte colourType, ReadOnlySpan<byte> zlib, byte[]? trns = null, params int[] cuts)
    {
        PngBuilder builder = WithSignature().Ihdr(width, height, colourType: colourType);
        if (trns is not null)
        {
            _ = builder.Chunk("tRNS", trns);
        }

        int start = 0;
        foreach (int cut in cuts)
        {
            _ = builder.Idat(zlib[start..cut]);
            start = cut;
        }

        return builder.Idat(zlib[start..]).Iend().ToArray();
    }

    /// <summary>Compresses <paramref name="data"/> into a zlib stream (RFC 1950) with the BCL's <see cref="ZLibStream"/>.</summary>
    public static byte[] Zlib(ReadOnlySpan<byte> data, CompressionLevel level = CompressionLevel.Optimal)
    {
        var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, level, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>
    /// A hand-built zlib stream (RFC 1950) holding <paramref name="data"/> (at most 65,535 bytes) in one stored deflate
    /// block: the header 78 01, the block header byte 01 (final, stored), LEN and its complement little-endian, the data,
    /// then the Adler-32 XOR <paramref name="adlerXor"/>. Its trailer starts at offset <c>7 + data.Length</c>.
    /// </summary>
    public static byte[] StoredZlib(ReadOnlySpan<byte> data, uint adlerXor = 0)
    {
        byte[] trailer = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(trailer, Adler32(data) ^ adlerXor);
        ushort length = checked((ushort)data.Length);
        return [0x78, 0x01, 0x01, (byte)length, (byte)(length >> 8), (byte)~length, (byte)(~length >> 8), .. data, .. trailer];
    }

    /// <summary>Adler-32 as RFC 1950 section 8.2 defines it, one byte at a time.</summary>
    public static uint Adler32(ReadOnlySpan<byte> data)
    {
        (uint a, uint b) = (1, 0);
        foreach (byte value in data)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }

        return (b << 16) | a;
    }

    /// <summary>
    /// Filters raw rows of <paramref name="bytesPerPixel"/>-byte pixels the forward way (PNG specification section 9.2):
    /// row <c>y</c> uses <c>filters[y]</c>, and the row above the first is zeros. Returns the rows with their filter bytes.
    /// </summary>
    public static byte[] FilterRows(int width, int bytesPerPixel, ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> filters)
    {
        int stride = width * bytesPerPixel;
        byte[] rows = new byte[filters.Length * (stride + 1)];
        byte[] above = new byte[stride];
        for (int y = 0; y < filters.Length; y++)
        {
            ReadOnlySpan<byte> raw = pixels.Slice(y * stride, stride);
            rows[y * (stride + 1)] = filters[y];
            for (int i = 0; i < stride; i++)
            {
                int a = i >= bytesPerPixel ? raw[i - bytesPerPixel] : 0;
                int b = above[i];
                int c = i >= bytesPerPixel ? above[i - bytesPerPixel] : 0;
                int predictor = filters[y] switch
                {
                    0 => 0,
                    1 => a,
                    2 => b,
                    3 => (a + b) / 2,
                    4 => Paeth(a, b, c),
                    _ => throw new ArgumentOutOfRangeException(nameof(filters), "Filter types are 0-4."),
                };
                rows[(y * (stride + 1)) + 1 + i] = (byte)(raw[i] - predictor);
            }

            raw.CopyTo(above);
        }

        return rows;
    }

    /// <summary>
    /// A hand-built zlib bomb: one dynamic-Huffman deflate block (RFC 1951 section 3.2.7) holding a literal 0, then
    /// <paramref name="copies"/> copies of length 258 at distance 1 (one bit each for the length and the distance code),
    /// then the end of the block, and the Adler-32 of the <c>1 + 258 x copies</c> zero bytes it inflates to, XOR
    /// <paramref name="adlerXor"/>.
    /// </summary>
    public static byte[] Bomb(long copies, uint adlerXor = 0)
    {
        var bits = new BitWriter();
        bits.Value(0b101, 3);                  // BFINAL 1, BTYPE 10 (dynamic Huffman), least significant bit first.
        bits.Value(29, 5);                     // HLIT: 286 literal/length codes.
        bits.Value(0, 5);                      // HDIST: 1 distance code.
        bits.Value(14, 4);                     // HCLEN: 18 code length codes, in the order 16 17 18 0 8 7 9 6 10 5 11 4 12 3 13 2 14 1.
        foreach (int symbol in (int[])[16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1])
        {
            bits.Value(symbol switch { 18 => 1, 2 or 1 => 2, _ => 0 }, 3);
        }

        // Code length codes (canonical): 18 = 0, 1 = 10, 2 = 11. Literal 0 and end of block get 2 bits, length 258 one.
        bits.Code(0b11, 2);                    // Literal 0: length 2.
        bits.Code(0b0, 1).Value(138 - 11, 7);  // 18: literals 1-138 unused.
        bits.Code(0b0, 1).Value(117 - 11, 7);  // 18: literals 139-255 unused.
        bits.Code(0b11, 2);                    // 256 (end of block): length 2.
        bits.Code(0b0, 1).Value(28 - 11, 7);   // 18: lengths 257-284 unused.
        bits.Code(0b10, 2);                    // 285 (length 258): length 1.
        bits.Code(0b10, 2);                    // Distance code 0 (distance 1): length 1.

        // Literal/length codes (canonical): 285 = 0, literal 0 = 10, end of block = 11; distance code 0 = 0.
        bits.Code(0b10, 2);
        bits.Zeros(2 * copies);
        bits.Code(0b11, 2);
        long length = 1 + (258 * copies);
        uint adler = (((uint)(length % 65521) << 16) | 1) ^ adlerXor;
        byte[] trailer = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(trailer, adler);
        return [0x78, 0x01, .. bits.ToArray(), .. trailer];
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        (int pa, int pb, int pc) = (Math.Abs(p - a), Math.Abs(p - b), Math.Abs(p - c));
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>Packs deflate bits: values least significant bit first, Huffman codes most significant bit first.</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _current;
        private int _count;

        public BitWriter Value(int value, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Bit((value >> i) & 1);
            }

            return this;
        }

        public BitWriter Code(int code, int length)
        {
            for (int i = length - 1; i >= 0; i--)
            {
                Bit((code >> i) & 1);
            }

            return this;
        }

        public void Zeros(long count)
        {
            for (; count > 0 && _count != 0; count--)
            {
                Bit(0);
            }

            _bytes.AddRange(new byte[count / 8]);
            for (long i = 0; i < count % 8; i++)
            {
                Bit(0);
            }
        }

        public byte[] ToArray() => _count == 0 ? [.. _bytes] : [.. _bytes, (byte)_current];

        private void Bit(int bit)
        {
            _current |= bit << _count;
            if (++_count == 8)
            {
                _bytes.Add((byte)_current);
                (_current, _count) = (0, 0);
            }
        }
    }
}
