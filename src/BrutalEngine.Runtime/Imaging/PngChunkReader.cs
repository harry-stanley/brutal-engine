using System;
using System.Buffers.Binary;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Imaging;

/// <summary>
/// Reads PNG chunks one at a time and checks each one's framing: its length (at most 2^31 - 1 and inside the input),
/// its CRC-32 over type and data (critical and ancillary chunks alike) and its type (four ASCII letters). The order of
/// the chunks is <see cref="PngContainer"/>'s job (docs/design/runtime.md section 5, "Decoding").
/// </summary>
/// <remarks>
/// A mutable view over the caller's bytes: not thread-safe, and valid only while the bytes are. Allocates nothing.
/// </remarks>
internal ref struct PngChunkReader
{
    private readonly ReadOnlySpan<byte> _png;

    /// <summary>Creates a reader whose first chunk starts at <paramref name="position"/>.</summary>
    /// <param name="png">The whole PNG input.</param>
    /// <param name="position">The offset of the first chunk's length field.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is negative or past the input's end.</exception>
    public PngChunkReader(ReadOnlySpan<byte> png, int position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, png.Length);
        _png = png;
        Position = position;
    }

    /// <summary>Gets the offset of the next chunk's length field.</summary>
    public int Position { get; private set; }

    /// <summary>Gets the offset of the current chunk's length field.</summary>
    public int ChunkStart { get; private set; }

    /// <summary>Gets the current chunk's type, its four letters read as a big-endian number.</summary>
    public uint Type { get; private set; }

    /// <summary>Gets the length of the current chunk's data, in bytes.</summary>
    public int Length { get; private set; }

    /// <summary>Gets the current chunk's data. Valid only after a successful <see cref="Read"/>.</summary>
    public readonly ReadOnlySpan<byte> Data => _png.Slice(ChunkStart + 8, Length);

    /// <summary>Gets whether every byte of the input has been read.</summary>
    public readonly bool IsAtEnd => Position == _png.Length;

    /// <summary>Reads the chunk at <see cref="Position"/> and moves past it.</summary>
    /// <returns>
    /// Success, or <c>InvalidData</c> when fewer than 12 bytes are left, the length is over 2^31 - 1 or runs past the
    /// input's end, the CRC-32 doesn't match, or the type isn't four ASCII letters. Each message names the rule.
    /// </returns>
    public Result Read()
    {
        ReadOnlySpan<byte> rest = _png[Position..];
        if (rest.Length < 12)
        {
            return Fail("PNG chunk is truncated: fewer than 12 bytes are left for its length, type and CRC-32.");
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(rest);
        if (length > PngLimits.MaxChunkLength)
        {
            return Fail("PNG chunk length is over the 2^31 - 1 limit.");
        }

        if (length > (uint)(rest.Length - 12))
        {
            return Fail("PNG chunk length runs past the end of the input.");
        }

        ReadOnlySpan<byte> typeAndData = rest.Slice(4, 4 + (int)length);
        if (Crc32.Compute(typeAndData) != BinaryPrimitives.ReadUInt32BigEndian(rest[(8 + (int)length)..]))
        {
            return Fail("PNG chunk CRC-32 doesn't match its type and data.");
        }

        foreach (byte letter in typeAndData[..4])
        {
            if (!char.IsAsciiLetter((char)letter))
            {
                return Fail("PNG chunk type isn't four ASCII letters.");
            }
        }

        ChunkStart = Position;
        Type = BinaryPrimitives.ReadUInt32BigEndian(typeAndData);
        Length = (int)length;
        Position += 12 + (int)length;
        return Result.Success;
    }

    private static Result Fail(string message) => new EngineError(ErrorKind.InvalidData, message);
}
