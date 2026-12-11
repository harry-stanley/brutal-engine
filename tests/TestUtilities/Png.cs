using System;
using System.Buffers.Binary;
using System.Drawing;
using System.IO;
using System.IO.Compression;

namespace BrutalEngine.TestUtilities;

/// <summary>
/// A small, test-only PNG writer and reader for 8-bit RGBA images, the format of the golden-image references and of the
/// images a failed comparison writes (docs/05-testing-strategy.md, "Golden image"). The zlib stream goes through
/// <see cref="ZLibStream"/>, so no image library is needed.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Encode"/> writes the signature, one IHDR chunk (8-bit RGBA, no interlacing), one IDAT chunk whose rows all
/// use filter type 0 (None), and IEND. <see cref="Decode"/> reads exactly that subset: color type 6, bit depth 8, no
/// interlacing, filter type 0 on every row. It also takes several IDAT chunks and skips ancillary chunks (a lower-case
/// first letter, such as <c>tEXt</c>), but refuses any other critical chunk and the other row filters. So a reference
/// re-saved by an image editor or optimiser may be refused: refresh references by copying the <c>actual.png</c> a failed
/// comparison writes (<c>ImageDiffResult.WriteImagesOnFailure</c>), which this writer made.
/// </para>
/// <para>
/// Pixels are rows top to bottom, each pixel R, G, B, A, with no row padding: <c>Width * Height * 4</c> bytes. Every
/// chunk's CRC-32 is written and checked, and so is the zlib stream's Adler-32 trailer, which <see cref="ZLibStream"/>
/// doesn't check when the trailer is cut off. Both dimensions are at most <see cref="MaxDimension"/>, which also bounds what a
/// corrupt header can make <see cref="Decode"/> allocate. Stateless and safe to call from any thread; each call
/// allocates its result and its working buffers.
/// </para>
/// </remarks>
public static class Png
{
    /// <summary>The largest width or height either direction accepts, in pixels.</summary>
    public const int MaxDimension = 4096;

    private const int HeaderLength = 13;

    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Encodes an 8-bit RGBA image as a PNG file.</summary>
    /// <param name="size">The image's size in pixels; each dimension 1 to <see cref="MaxDimension"/>.</param>
    /// <param name="rgba">The pixels: <c>Width * Height * 4</c> bytes, rows top to bottom, R, G, B, A per pixel.</param>
    /// <returns>The file's bytes, in a new array.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A dimension of <paramref name="size"/> is out of range.</exception>
    /// <exception cref="ArgumentException"><paramref name="rgba"/> doesn't hold exactly one image of that size.</exception>
    public static byte[] Encode(Size size, ReadOnlySpan<byte> rgba)
    {
        CheckSize(size);
        int stride = size.Width * 4;
        long length = (long)stride * size.Height;
        if (rgba.Length != length)
        {
            throw new ArgumentException($"A {size.Width}x{size.Height} RGBA image is {length} bytes, not {rgba.Length}.", nameof(rgba));
        }

        byte[] raw = new byte[size.Height * (stride + 1)];
        for (int y = 0; y < size.Height; y++)
        {
            // Filter type 0 (None) stays the zero the array starts with.
            rgba.Slice(y * stride, stride).CopyTo(raw.AsSpan((y * (stride + 1)) + 1));
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        Span<byte> header = stackalloc byte[HeaderLength];
        BinaryPrimitives.WriteInt32BigEndian(header, size.Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], size.Height);
        header[8] = 8;
        header[9] = 6;

        using var file = new MemoryStream();
        file.Write(Signature);
        WriteChunk(file, "IHDR"u8, header);
        WriteChunk(file, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    /// <summary>Decodes a PNG file in the subset <see cref="Encode"/> writes.</summary>
    /// <param name="png">The file's bytes.</param>
    /// <param name="size">The image's size in pixels.</param>
    /// <returns>The pixels, in a new array: <c>Width * Height * 4</c> bytes, rows top to bottom, R, G, B, A per pixel.</returns>
    /// <exception cref="InvalidDataException">
    /// The file is malformed (signature, chunk order, a CRC, the image data's length, zlib stream or Adler-32 trailer) or outside the
    /// subset (another color type, bit depth, interlacing, row filter or critical chunk); the message says which.
    /// </exception>
    public static byte[] Decode(ReadOnlySpan<byte> png, out Size size)
    {
        if (png.Length < Signature.Length || !png[..Signature.Length].SequenceEqual(Signature))
        {
            throw new InvalidDataException("The data is not a PNG file: the signature is wrong.");
        }

        size = Size.Empty;
        using var data = new MemoryStream();
        bool header = false;
        int offset = Signature.Length;
        while (true)
        {
            if (png.Length - offset < 12)
            {
                throw new InvalidDataException("The PNG file is truncated: it ends inside a chunk, before IEND.");
            }

            uint length = BinaryPrimitives.ReadUInt32BigEndian(png[offset..]);
            if (length > (uint)(png.Length - offset - 12))
            {
                throw new InvalidDataException("The PNG file is truncated: a chunk is longer than the data left.");
            }

            ReadOnlySpan<byte> typeAndData = png.Slice(offset + 4, 4 + (int)length);
            ReadOnlySpan<byte> type = typeAndData[..4];
            ReadOnlySpan<byte> body = typeAndData[4..];
            string name = System.Text.Encoding.ASCII.GetString(type);
            if (BinaryPrimitives.ReadUInt32BigEndian(png[(offset + 8 + (int)length)..]) != Crc32(typeAndData))
            {
                throw new InvalidDataException($"CRC mismatch in {name}: the PNG file is corrupt.");
            }

            offset += 12 + (int)length;
            if (!header)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != HeaderLength)
                {
                    throw new InvalidDataException("A PNG file starts with IHDR first, 13 bytes long.");
                }

                size = ReadHeader(body);
                header = true;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                data.Write(body);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }
            else if ((type[0] & 0x20) == 0)
            {
                throw new InvalidDataException($"The PNG file has an unsupported chunk {name}.");
            }
        }

        if (offset != png.Length)
        {
            throw new InvalidDataException("The PNG file has data after IEND.");
        }

        if (data.Length == 0)
        {
            throw new InvalidDataException("The PNG file has no IDAT chunk.");
        }

        return Unfilter(data, size);
    }

    // Checks the IHDR fields against the subset and returns the size.
    private static Size ReadHeader(ReadOnlySpan<byte> header)
    {
        int width = BinaryPrimitives.ReadInt32BigEndian(header);
        int height = BinaryPrimitives.ReadInt32BigEndian(header[4..]);
        if (width is < 1 or > MaxDimension || height is < 1 or > MaxDimension)
        {
            throw new InvalidDataException($"The PNG image size {width}x{height} is outside 1 to {MaxDimension} per dimension.");
        }

        if (header[8] != 8 || header[9] != 6 || header[10] != 0 || header[11] != 0 || header[12] != 0)
        {
            throw new InvalidDataException(
                $"Only 8-bit RGBA PNG files without interlacing are supported, not bit depth {header[8]}, color type " +
                $"{header[9]}, compression method {header[10]}, filter method {header[11]}, interlace method {header[12]}.");
        }

        return new Size(width, height);
    }

    // Inflates exactly one image's filtered rows and strips the filter bytes, which must all be 0.
    private static byte[] Unfilter(MemoryStream data, Size size)
    {
        int stride = size.Width * 4;
        byte[] raw = new byte[size.Height * (stride + 1)];
        data.Position = 0;
        using var zlib = new ZLibStream(data, CompressionMode.Decompress);
        try
        {
            if (zlib.ReadAtLeast(raw, raw.Length, throwOnEndOfStream: false) < raw.Length)
            {
                throw new InvalidDataException($"The PNG image data is too short for a {size.Width}x{size.Height} image.");
            }

            Span<byte> extra = stackalloc byte[1];
            if (zlib.Read(extra) != 0)
            {
                throw new InvalidDataException($"The PNG image data is too long for a {size.Width}x{size.Height} image.");
            }
        }
        catch (InvalidDataException exception) when (!exception.Message.StartsWith("The PNG", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The PNG image data is not a valid zlib stream: {exception.Message}", exception);
        }

        // ZLibStream ends a stream whose Adler-32 trailer is cut off, whole or in part, as if it were complete, so the
        // trailer is checked here: the IDAT data's last 4 bytes must be the Adler-32 of the inflated rows.
        ReadOnlySpan<byte> compressed = data.GetBuffer().AsSpan(0, (int)data.Length);
        if (compressed.Length < 6 || BinaryPrimitives.ReadUInt32BigEndian(compressed[^4..]) != Adler32(raw))
        {
            throw new InvalidDataException("The PNG image data's zlib stream lacks its Adler-32 trailer, or the trailer is wrong.");
        }

        byte[] pixels = new byte[stride * size.Height];
        for (int y = 0; y < size.Height; y++)
        {
            byte filter = raw[y * (stride + 1)];
            if (filter != 0)
            {
                throw new InvalidDataException($"Row {y} uses filter type {filter}; only filter type 0 (None) is supported.");
            }

            raw.AsSpan((y * (stride + 1)) + 1, stride).CopyTo(pixels.AsSpan(y * stride));
        }

        return pixels;
    }

    private static void CheckSize(Size size)
    {
        if (size.Width is < 1 or > MaxDimension || size.Height is < 1 or > MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, $"Each dimension is 1 to {MaxDimension} pixels.");
        }
    }

    private static void WriteChunk(MemoryStream file, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        file.Write(word);
        long start = file.Position;
        file.Write(type);
        file.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(word, Crc32(file.GetBuffer().AsSpan((int)start, type.Length + data.Length)));
        file.Write(word);
    }

    // Adler-32 as zlib defines it (RFC 1950 section 8.2): sums modulo 65521, reduced every 5552 bytes, the most that can't
    // overflow 32 bits.
    private static uint Adler32(ReadOnlySpan<byte> bytes)
    {
        uint a = 1;
        uint b = 0;
        while (!bytes.IsEmpty)
        {
            int count = Math.Min(bytes.Length, 5552);
            foreach (byte value in bytes[..count])
            {
                a += value;
                b += a;
            }

            a %= 65521;
            b %= 65521;
            bytes = bytes[count..];
        }

        return (b << 16) | a;
    }

    // CRC-32 as PNG defines it (ISO 3309, reflected polynomial 0xEDB88320), bit by bit: test images are small, and no
    // table means no static state.
    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }
}
