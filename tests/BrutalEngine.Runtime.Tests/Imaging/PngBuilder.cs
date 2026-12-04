using System;
using System.Buffers.Binary;
using System.Collections.Generic;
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
}
