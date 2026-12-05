using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Imaging;

/// <summary>
/// Inflates a checked PNG container's <c>IDAT</c> data with the BCL's <see cref="ZLibStream"/> into a buffer of exactly
/// the size its rows need, and fails every malformed or oversized zlib stream (docs/design/runtime.md section 5,
/// "Decoding").
/// </summary>
internal static class PngInflate
{
    /// <summary>Inflates the concatenated <c>IDAT</c> data into <paramref name="rows"/>, filling it exactly.</summary>
    /// <param name="png">The PNG input that <paramref name="container"/> was read from.</param>
    /// <param name="container">What <see cref="PngContainer.Read"/> returned for <paramref name="png"/>.</param>
    /// <param name="rows">
    /// The destination: exactly <c>height x (1 + width x bytesPerPixel)</c> bytes, the filtered rows with their filter-type
    /// bytes. Its contents are unspecified on failure.
    /// </param>
    /// <returns>
    /// Success; or <c>InvalidData</c> when the zlib stream inflates to fewer or more bytes than <paramref name="rows"/>
    /// holds, is corrupt (a bad header, deflate data or Adler-32 checksum, or a preset dictionary), ends before its
    /// Adler-32 checksum or has <c>IDAT</c> data left after its end. Each message names the rule.
    /// </returns>
    /// <remarks>
    /// Never inflates more than one byte past <paramref name="rows"/>: that byte is the error. Allocates a copy of the
    /// <c>IDAT</c> data (at most the input's size) and the stream objects. Thread-safe.
    /// </remarks>
    public static Result Inflate(ReadOnlySpan<byte> png, PngContainer container, Span<byte> rows)
    {
        byte[] idat = CopyIdatData(png, container);
        int idatLength = idat.Length - 1;
        using var input = new MemoryStream(idat, writable: false);
        try
        {
            using var zlib = new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true);
            if (zlib.ReadAtLeast(rows, rows.Length, throwOnEndOfStream: false) < rows.Length)
            {
                return Fail("PNG image data inflates to fewer bytes than the image's rows need.");
            }

            // Reading on until the stream ends makes zlib check the Adler-32; one more byte of output is the error, so a
            // bomb never inflates past it.
            Span<byte> extra = stackalloc byte[1];
            if (zlib.Read(extra) != 0)
            {
                return Fail("PNG image data inflates to more bytes than the image's rows need.");
            }
        }
        catch (InvalidDataException)
        {
            return Fail("PNG image data isn't a valid zlib stream, or its Adler-32 checksum doesn't match.");
        }
        catch (IOException)
        {
            // The input is in memory, so only zlib throws this: the BCL's own IOException for errors such as a preset
            // dictionary, which PNG doesn't allow.
            return Fail("PNG image data isn't a valid zlib stream, or its Adler-32 checksum doesn't match.");
        }

        // At its end, ZLibStream on .NET 11 moves the input back to the first byte after the zlib stream. Short of the
        // IDAT data's end: data follows the stream. Past it: zlib consumed the guard byte too, so the IDAT data ended
        // before the stream did (a missing Adler-32 isn't an error to ZLibStream, which then just reports the end).
        return input.Position < idatLength
            ? Fail("PNG image data continues after the end of its zlib stream.")
            : input.Position > idatLength
                ? Fail("PNG image data ends before its zlib stream does.")
                : Result.Success;
    }

    /// <summary>
    /// Concatenates the <c>IDAT</c> chunks' data, followed by one guard byte. The container has checked their framing,
    /// so the chunks run back to back from <see cref="PngContainer.IdatStart"/> to <see cref="PngContainer.IdatEnd"/>.
    /// </summary>
    private static byte[] CopyIdatData(ReadOnlySpan<byte> png, PngContainer container)
    {
        // Each chunk is a 4-byte length, a 4-byte type, its data and a 4-byte CRC-32; the data sum to less than the input.
        int length = 0;
        for (int at = container.IdatStart; at < container.IdatEnd; at += 12 + ChunkLength(png, at))
        {
            length += ChunkLength(png, at);
        }

        byte[] idat = new byte[length + 1];
        int written = 0;
        for (int at = container.IdatStart; at < container.IdatEnd; at += 12 + ChunkLength(png, at))
        {
            png.Slice(at + 8, ChunkLength(png, at)).CopyTo(idat.AsSpan(written));
            written += ChunkLength(png, at);
        }

        return idat;
    }

    private static int ChunkLength(ReadOnlySpan<byte> png, int at) => (int)BinaryPrimitives.ReadUInt32BigEndian(png[at..]);

    private static Result Fail(string message) => new EngineError(ErrorKind.InvalidData, message);
}
