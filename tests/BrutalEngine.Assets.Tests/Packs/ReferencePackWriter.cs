using System;
using System.Buffers.Binary;

namespace BrutalEngine.Assets.Tests.Packs;

/// <summary>
/// The header fields of section 6's table (docs/design/assets.md, "The pack format"), for <see cref="ReferencePackWriter"/>.
/// Defaults describe a valid pack with no entries.
/// </summary>
internal sealed record PackHeaderFields
{
    public uint FormatVersion { get; init; } = 1;

    public uint Flags { get; init; }

    public ulong FileLength { get; init; } = ReferencePackWriter.HeaderSize;

    public uint EntryCount { get; init; }

    public uint DependencyCount { get; init; }

    public uint PathTableLength { get; init; }

    public uint TocCrc32 { get; init; }

    public ulong DataStart { get; init; } = ReferencePackWriter.HeaderSize;
}

/// <summary>
/// The tests' own pack writer, written from section 6's header table independently of the reader: it shares no code
/// with <c>BrutalEngine.Assets</c>, and its CRC-32 is the bit-by-bit form of the polynomial, not the reader's table.
/// </summary>
internal static class ReferencePackWriter
{
    public const int HeaderSize = 64;

    /// <summary>Writes the 64-byte header: little-endian fields, zero reserved bytes, and <c>HeaderCrc32</c> over bytes 0-59.</summary>
    public static byte[] Header(PackHeaderFields fields)
    {
        byte[] header = new byte[HeaderSize];
        ReadOnlySpan<byte> magic = [0x89, 0x42, 0x45, 0x50, 0x4B, 0x0D, 0x0A, 0x1A];
        magic.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), fields.FormatVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), fields.Flags);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), fields.FileLength);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), fields.EntryCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), fields.DependencyCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), fields.PathTableLength);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), fields.TocCrc32);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(40), fields.DataStart);

        // Bytes 48-59 are reserved and stay zero.
        UpdateHeaderCrc(header);
        return header;
    }

    /// <summary>Rewrites <c>HeaderCrc32</c> (bytes 60-63) for the header's current bytes 0-59, after a test changes them.</summary>
    public static void UpdateHeaderCrc(byte[] header) =>
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), BitwiseCrc32(header.AsSpan(0, 60)));

    /// <summary>The CRC-32 computed one bit at a time: reflected polynomial 0xEDB88320, initial value and final XOR 0xFFFFFFFF.</summary>
    public static uint BitwiseCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 1 ? (crc >> 1) ^ 0xEDB8_8320 : crc >> 1;
            }
        }

        return crc ^ 0xFFFF_FFFF;
    }
}
