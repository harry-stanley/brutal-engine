using System;
using System.Buffers.Binary;

namespace BrutalEngine.Input.Recording;

/// <summary>Writes little-endian values one after the other, on every machine. Allocates nothing.</summary>
/// <param name="bytes">Where to write. Running past its end throws, so give it the exact size.</param>
internal ref struct ByteCursor(Span<byte> bytes)
{
    private Span<byte> _rest = bytes;

    /// <summary>Goes on without writing, so the bytes stay as they are.</summary>
    /// <param name="count">The number of bytes.</param>
    /// <returns>The bytes passed over.</returns>
    internal Span<byte> Skip(int count)
    {
        Span<byte> skipped = _rest[..count];
        _rest = _rest[count..];
        return skipped;
    }

    /// <summary>Writes one byte.</summary>
    /// <param name="value">The byte.</param>
    internal void WriteByte(byte value) => Skip(sizeof(byte))[0] = value;

    /// <summary>Writes two bytes.</summary>
    /// <param name="value">The value.</param>
    internal void WriteUInt16(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Skip(sizeof(ushort)), value);

    /// <summary>Writes four bytes.</summary>
    /// <param name="value">The value.</param>
    internal void WriteUInt32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Skip(sizeof(uint)), value);

    /// <summary>Writes a float's four bytes, so a NaN keeps its bits.</summary>
    /// <param name="value">The value.</param>
    internal void WriteSingle(float value) => BinaryPrimitives.WriteSingleLittleEndian(Skip(sizeof(float)), value);

    /// <summary>Writes bytes as they are.</summary>
    /// <param name="value">The bytes.</param>
    internal void WriteBytes(scoped ReadOnlySpan<byte> value) => value.CopyTo(Skip(value.Length));
}
