using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;

namespace BrutalEngine.Assets.Packs;

/// <summary>
/// Decompresses a pack entry's stored bytes, which must be exactly one Deflate or Brotli stream, into a buffer of the
/// size the stream must give (docs/design/assets.md, section 6, "What the reader checks, in order").
/// </summary>
/// <remarks>Stateless and thread-safe. A call allocates its codec's objects, never a copy of the input or output.</remarks>
internal static class PackDecoder
{
    /// <summary>Decompresses the stream at the start of <paramref name="stored"/>.</summary>
    /// <param name="compression"><see cref="PackCompression.Deflate"/> or <see cref="PackCompression.Brotli"/>.</param>
    /// <param name="stored">The stored bytes.</param>
    /// <param name="destination">Receives the decompressed bytes. Its contents are unspecified unless the stream fills it.</param>
    /// <param name="consumed">The stream's own length when it is done: below <paramref name="stored"/>'s if bytes follow it.</param>
    /// <param name="written">The bytes written to <paramref name="destination"/> when the stream is done.</param>
    /// <returns>
    /// <see cref="OperationStatus.Done"/> when the stream ended; <see cref="OperationStatus.DestinationTooSmall"/> when it
    /// gives more bytes than <paramref name="destination"/> holds; <see cref="OperationStatus.NeedMoreData"/> when
    /// <paramref name="stored"/> ends inside it; <see cref="OperationStatus.InvalidData"/> when it is corrupt.
    /// </returns>
    public static OperationStatus Decode(PackCompression compression, byte[] stored, Span<byte> destination, out int consumed, out int written)
    {
        if (compression == PackCompression.Deflate)
        {
            return DecodeDeflate(stored, destination, out consumed, out written);
        }

        // Not TryDecompress: it accepts bytes after the stream without saying so.
        using var brotli = new BrotliDecoder();
        return brotli.Decompress(stored, destination, out consumed, out written);
    }

    private static OperationStatus DecodeDeflate(byte[] stored, Span<byte> destination, out int consumed, out int written)
    {
        consumed = 0;
        written = 0;
        using var input = new DeflateInput(stored);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true);
        try
        {
            written = deflate.ReadAtLeast(destination, destination.Length, throwOnEndOfStream: false);

            // Reading on takes the stream to its end; one more byte of output is the error, so a bomb never gets further.
            Span<byte> extra = stackalloc byte[1];
            if (written == destination.Length && deflate.Read(extra) != 0)
            {
                return OperationStatus.DestinationTooSmall;
            }
        }
        catch (InvalidDataException)
        {
            return OperationStatus.InvalidData;
        }

        // At its end, DeflateStream on .NET 11 moves a seekable input back to the first byte after the stream.
        consumed = (int)input.Position;
        return input.ReadPastEnd ? OperationStatus.NeedMoreData : OperationStatus.Done;
    }

    /// <summary>
    /// The stored bytes as a <see cref="DeflateStream"/>'s input. On .NET 11 that stream reports input that stops before
    /// the final block does as a normal end, so this notes a read at the input's end, which a whole stream never makes.
    /// </summary>
    private sealed class DeflateInput(byte[] stored) : MemoryStream(stored, writable: false)
    {
        public bool ReadPastEnd { get; private set; }

        // MemoryStream's other block reads call this one when the type is derived, so it sees every read.
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = base.Read(buffer, offset, count);
            ReadPastEnd |= read == 0;
            return read;
        }
    }
}
