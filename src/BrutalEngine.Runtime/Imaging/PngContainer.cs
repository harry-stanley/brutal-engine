using System;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Imaging;

/// <summary>
/// A checked PNG container: its header, where its <c>IDAT</c> chunks are and its optional transparent colour. The pixel
/// layer inflates the <c>IDAT</c> data (docs/design/runtime.md section 5, "Decoding").
/// </summary>
/// <param name="Header">The checked <c>IHDR</c> header.</param>
/// <param name="IdatStart">The offset of the first <c>IDAT</c> chunk's length field.</param>
/// <param name="IdatEnd">
/// The offset just past the last <c>IDAT</c> chunk's CRC-32. The <c>IDAT</c> chunks are contiguous, so a
/// <see cref="PngChunkReader"/> started at <paramref name="IdatStart"/> reads only them until it reaches this offset.
/// </param>
/// <param name="TransparentRgb">
/// The <c>tRNS</c> colour of a colour type 2 image as <c>0xRRGGBB</c>, or <see cref="NoTransparentColour"/>. Each
/// sample is the low byte of its 16-bit field: at bit depth 8 the PNG specification has decoders ignore the high byte.
/// </param>
/// <remarks>Immutable and thread-safe.</remarks>
internal readonly record struct PngContainer(PngHeader Header, int IdatStart, int IdatEnd, int TransparentRgb)
{
    /// <summary>The <see cref="TransparentRgb"/> of an image without a <c>tRNS</c> chunk.</summary>
    public const int NoTransparentColour = -1;

    // Chunk types, their four ASCII letters read big-endian (PNG specification section 5.4).
    private const uint Ihdr = 0x4948_4452;
    private const uint Plte = 0x504C_5445;
    private const uint Idat = 0x4944_4154;
    private const uint Iend = 0x4945_4E44;
    private const uint Trns = 0x7452_4E53;

    // The PNG signature (PNG specification section 5.2).
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Checks a PNG input's container: its size, signature, chunks, chunk order and header.</summary>
    /// <param name="png">The untrusted input.</param>
    /// <returns>
    /// The container; or <c>Unsupported</c> when the input is over 64 MiB, the header is unsupported (see
    /// <see cref="PngHeader.Parse"/>) or a critical chunk other than <c>IHDR</c>, <c>PLTE</c>, <c>IDAT</c> and
    /// <c>IEND</c> appears; or <c>InvalidData</c> for a broken signature, chunk (see <see cref="PngChunkReader.Read"/>),
    /// header or chunk order: <c>IHDR</c> not first or not once, no <c>IDAT</c>, <c>IDAT</c> chunks not contiguous,
    /// <c>IEND</c> with data, missing or not last, or a <c>tRNS</c> chunk on colour type 6, after <c>IDAT</c>, repeated
    /// or not 6 bytes long. Each message names the rule. <c>PLTE</c> and unknown ancillary chunks are skipped.
    /// </returns>
    /// <remarks>
    /// Never throws for any input and allocates nothing, on failure too: every limit is checked before the pixel layer
    /// allocates anything. Each chunk is at least 12 bytes, so the loop is bounded by the input's length.
    /// </remarks>
    public static Result<PngContainer> Read(ReadOnlySpan<byte> png)
    {
        if (png.Length > PngLimits.MaxInputBytes)
        {
            return Fail(ErrorKind.Unsupported, "PNG input is over the 64 MiB limit.");
        }

        if (!png.StartsWith(Signature))
        {
            return Fail(ErrorKind.InvalidData, "PNG input doesn't start with the 8-byte PNG signature.");
        }

        var reader = new PngChunkReader(png, Signature.Length);
        PngHeader header = default;
        (int idatStart, int idatEnd, int transparentRgb) = (-1, -1, NoTransparentColour);
        for (int index = 0; index <= png.Length / 12 && !reader.IsAtEnd; index++)
        {
            Result read = reader.Read();
            if (read.TryGetError(out EngineError error))
            {
                return error;
            }

            if ((index == 0) != (reader.Type == Ihdr))
            {
                return Fail(ErrorKind.InvalidData, "PNG IHDR chunk must come first and appear only once.");
            }

            switch (reader.Type)
            {
                case Ihdr:
                    Result<PngHeader> parsed = PngHeader.Parse(reader.Data);
                    if (!parsed.TryGetValue(out header))
                    {
                        return parsed.Error;
                    }

                    break;
                case Idat:
                    if (idatStart >= 0 && idatEnd != reader.ChunkStart)
                    {
                        return Fail(ErrorKind.InvalidData, "PNG IDAT chunks must be contiguous.");
                    }

                    idatStart = idatStart >= 0 ? idatStart : reader.ChunkStart;
                    idatEnd = reader.Position;
                    break;
                case Iend:
                    return Finish(header, idatStart, idatEnd, transparentRgb, reader);
                case Trns:
                    Result<int> colour = ReadTransparentColour(header, reader.Data, idatStart, transparentRgb);
                    if (!colour.TryGetValue(out transparentRgb))
                    {
                        return colour.Error;
                    }

                    break;
                default:
                    // Bit 5 of the first type byte clear (an upper-case letter) marks a critical chunk.
                    if ((reader.Type & 0x2000_0000) == 0 && reader.Type != Plte)
                    {
                        return Fail(ErrorKind.Unsupported, "PNG has an unknown critical chunk.");
                    }

                    break;
            }
        }

        return Fail(ErrorKind.InvalidData, "PNG input ends before its IEND chunk.");
    }

    private static Result<PngContainer> Finish(PngHeader header, int idatStart, int idatEnd, int transparentRgb, PngChunkReader reader)
    {
        if (reader.Length != 0)
        {
            return Fail(ErrorKind.InvalidData, "PNG IEND chunk length must be 0.");
        }

        if (idatStart < 0)
        {
            return Fail(ErrorKind.InvalidData, "PNG needs at least one IDAT chunk before IEND.");
        }

        return reader.IsAtEnd
            ? new PngContainer(header, idatStart, idatEnd, transparentRgb)
            : Fail(ErrorKind.InvalidData, "PNG input has data after its IEND chunk.");
    }

    private static Result<int> ReadTransparentColour(PngHeader header, ReadOnlySpan<byte> data, int idatStart, int transparentRgb)
    {
        if (header.HasAlpha)
        {
            return new EngineError(ErrorKind.InvalidData, "PNG tRNS chunk isn't allowed with colour type 6 (RGBA).");
        }

        if (idatStart >= 0)
        {
            return new EngineError(ErrorKind.InvalidData, "PNG tRNS chunk must come before the first IDAT chunk.");
        }

        if (transparentRgb != NoTransparentColour)
        {
            return new EngineError(ErrorKind.InvalidData, "PNG has more than one tRNS chunk.");
        }

        return data.Length == 6
            ? (data[1] << 16) | (data[3] << 8) | data[5]
            : new EngineError(ErrorKind.InvalidData, "PNG tRNS chunk for colour type 2 must be 6 bytes long.");
    }

    private static Result<PngContainer> Fail(ErrorKind kind, string message) => new EngineError(kind, message);
}
