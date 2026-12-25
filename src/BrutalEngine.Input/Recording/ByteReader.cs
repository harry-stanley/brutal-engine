using System;
using System.Buffers.Binary;

namespace BrutalEngine.Input.Recording;

/// <summary>Reads little-endian values one after the other, on every machine. Allocates nothing.</summary>
/// <param name="bytes">What to read. Running past its end throws: it is for bytes that have been checked.</param>
internal ref struct ByteReader(ReadOnlySpan<byte> bytes)
{
    private ReadOnlySpan<byte> _rest = bytes;

    /// <summary>Reads bytes as they are.</summary>
    /// <param name="count">The number of bytes.</param>
    /// <returns>The bytes.</returns>
    internal ReadOnlySpan<byte> ReadBytes(int count)
    {
        ReadOnlySpan<byte> read = _rest[..count];
        _rest = _rest[count..];
        return read;
    }

    /// <summary>Reads one byte.</summary>
    /// <returns>The byte.</returns>
    internal byte ReadByte() => ReadBytes(sizeof(byte))[0];

    /// <summary>Reads two bytes.</summary>
    /// <returns>The value.</returns>
    internal ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(sizeof(ushort)));

    /// <summary>Reads four bytes.</summary>
    /// <returns>The value.</returns>
    internal uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(sizeof(uint)));

    /// <summary>Reads eight bytes.</summary>
    /// <returns>The value.</returns>
    internal long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(sizeof(long)));

    /// <summary>Reads a float's four bytes, so a NaN keeps its bits.</summary>
    /// <returns>The value.</returns>
    internal float ReadSingle() => BinaryPrimitives.ReadSingleLittleEndian(ReadBytes(sizeof(float)));
}
