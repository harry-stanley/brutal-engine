using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace BrutalEngine.Assets.Tests.Packs;

/// <summary>
/// The header fields of section 6's table (docs/design/assets.md, "The pack format"), for <see cref="PackWriter"/>.
/// Defaults describe a valid pack with no entries.
/// </summary>
internal sealed record PackHeaderFields
{
    public uint FormatVersion { get; init; } = 1;

    public uint Flags { get; init; }

    public ulong FileLength { get; init; } = PackWriter.HeaderSize;

    public uint EntryCount { get; init; }

    public uint DependencyCount { get; init; }

    public uint PathTableLength { get; init; }

    public uint TocCrc32 { get; init; }

    public ulong DataStart { get; init; } = PackWriter.HeaderSize;
}

/// <summary>The entry table's <c>Compression</c> codes.</summary>
internal enum PackCompression : byte
{
    None = 0,
    Deflate = 1,
    Brotli = 2,
}

/// <summary>
/// One asset for <see cref="PackWriter.Write"/>: its id in GUID text form, its four-character kind and its uncompressed
/// bytes, stored with <see cref="Compression"/>, depending on <see cref="Dependencies"/> (ids in text form, in any
/// order), with an optional source <see cref="Path"/>, or raw <see cref="PathBytes"/> for the path rejection rows.
/// </summary>
internal sealed record PackEntry(string Id, string Kind, byte[] Content)
{
    public PackCompression Compression { get; init; }

    public IReadOnlyList<string> Dependencies { get; init; } = [];

    public string? Path { get; init; }

    /// <summary>The path table bytes to write instead of <see cref="Path"/> in UTF-8, when set: invalid UTF-8 included.</summary>
    public byte[]? PathBytes { get; init; }

    /// <summary>The bytes to store instead of the compressed <c>Content</c>, when set: for the stream rejection rows.</summary>
    public byte[]? Stored { get; init; }

    /// <summary>The <c>Length</c> field to write instead of the size of <c>Content</c>, when set.</summary>
    public int? Length { get; init; }
}

/// <summary>
/// The tests' own pack writer, written from section 6's tables independently of the reader: it shares no code with
/// <c>BrutalEngine.Assets</c>, and its CRC-32 is the bit-by-bit form of the polynomial, not the reader's table.
/// </summary>
internal static class PackWriter
{
    public const int HeaderSize = 64;
    public const int EntrySize = 64;
    public const int IdSize = 16;

    // Canonical id bytes order as unsigned bytes, first byte first (section 1).
    private static readonly Comparer<byte[]> _idOrder = Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b));

    /// <summary>
    /// Writes a pack: the entries sorted by id, then each entry's dependency ids (ascending) and the UTF-8 paths, zero
    /// padding to a multiple of 16, and each entry's stored bytes at the next multiple of 16 after the previous
    /// entry's. <paramref name="header"/> may change the computed header fields before the header and its CRC are
    /// written, for the rejection rows.
    /// </summary>
    public static byte[] Write(IReadOnlyList<PackEntry> entries, Func<PackHeaderFields, PackHeaderFields>? header = null)
    {
        PackEntry[] sorted = [.. entries.OrderBy(e => IdBytes(e.Id), _idOrder)];
        byte[][] stored = [.. sorted.Select(e => e.Stored ?? Compress(e.Content, e.Compression))];
        byte[][] paths = [.. sorted.Select(e => e.PathBytes ?? Encoding.UTF8.GetBytes(e.Path ?? string.Empty))];
        int dependencyCount = sorted.Sum(e => e.Dependencies.Count);
        int pathTableLength = paths.Sum(p => p.Length);
        int tocEnd = HeaderSize + (EntrySize * sorted.Length) + (IdSize * dependencyCount) + pathTableLength;
        int dataStart = RoundUp16(tocEnd);

        int[] offsets = new int[sorted.Length];
        int end = dataStart;
        for (int i = 0; i < sorted.Length; i++)
        {
            offsets[i] = i == 0 ? dataStart : RoundUp16(end);
            end = offsets[i] + stored[i].Length;
        }

        byte[] pack = new byte[end];
        int dependencyCursor = HeaderSize + (EntrySize * sorted.Length);
        int pathCursor = dependencyCursor + (IdSize * dependencyCount);
        int firstDependency = 0;
        int pathOffset = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            PackEntry e = sorted[i];
            Span<byte> entry = pack.AsSpan(HeaderSize + (EntrySize * i), EntrySize);
            IdBytes(e.Id).CopyTo(entry);
            Encoding.ASCII.GetBytes(e.Kind).CopyTo(entry[16..]);
            entry[20] = (byte)e.Compression;
            BinaryPrimitives.WriteUInt64LittleEndian(entry[24..], (ulong)offsets[i]);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[32..], (ulong)stored[i].Length);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[40..], (ulong)(e.Length ?? e.Content.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(entry[48..], BitwiseCrc32(stored[i]));
            BinaryPrimitives.WriteUInt32LittleEndian(entry[52..], (uint)firstDependency);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[56..], (ushort)e.Dependencies.Count);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[58..], (ushort)paths[i].Length);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[60..], (uint)pathOffset);

            foreach (byte[] dependency in e.Dependencies.Select(IdBytes).Order(_idOrder))
            {
                dependency.CopyTo(pack, dependencyCursor);
                dependencyCursor += IdSize;
            }

            paths[i].CopyTo(pack, pathCursor);
            pathCursor += paths[i].Length;
            stored[i].CopyTo(pack, offsets[i]);
            firstDependency += e.Dependencies.Count;
            pathOffset += paths[i].Length;
        }

        PackHeaderFields fields = new()
        {
            FileLength = (ulong)end,
            EntryCount = (uint)sorted.Length,
            DependencyCount = (uint)dependencyCount,
            PathTableLength = (uint)pathTableLength,
            TocCrc32 = BitwiseCrc32(pack.AsSpan(HeaderSize, tocEnd - HeaderSize)),
            DataStart = (ulong)dataStart,
        };
        Header(header is null ? fields : header(fields)).CopyTo(pack, 0);
        return pack;
    }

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

    /// <summary>Rewrites <c>HeaderCrc32</c> (bytes 60-63) for the pack's current bytes 0-59, after a test changes them.</summary>
    public static void UpdateHeaderCrc(byte[] pack) =>
        BinaryPrimitives.WriteUInt32LittleEndian(pack.AsSpan(60), BitwiseCrc32(pack.AsSpan(0, 60)));

    /// <summary>
    /// Writes <paramref name="bytes"/> into entry <paramref name="entry"/> of a written pack, at
    /// <paramref name="offset"/> within the entry, then rewrites <c>TocCrc32</c> and <c>HeaderCrc32</c> for the changed
    /// bytes, so only the entry rules can fail: for the entry rejection rows. Returns <paramref name="pack"/>.
    /// </summary>
    public static byte[] WithEntryBytes(byte[] pack, int entry, int offset, ReadOnlySpan<byte> bytes) =>
        WithTocBytes(pack, HeaderSize + (EntrySize * entry) + offset, bytes);

    /// <summary>
    /// Writes <paramref name="bytes"/> into a written pack's table of contents at file position
    /// <paramref name="position"/>, then rewrites <c>TocCrc32</c> and <c>HeaderCrc32</c> for the changed bytes: for the
    /// dependency table's rejection rows. Returns <paramref name="pack"/>.
    /// </summary>
    public static byte[] WithTocBytes(byte[] pack, int position, ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(pack.AsSpan(position));
        int tocEnd = HeaderSize
            + (EntrySize * (int)BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(24)))
            + (IdSize * (int)BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(28)))
            + (int)BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(32));
        BinaryPrimitives.WriteUInt32LittleEndian(pack.AsSpan(36), BitwiseCrc32(pack.AsSpan(HeaderSize, tocEnd - HeaderSize)));
        UpdateHeaderCrc(pack);
        return pack;
    }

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

    /// <summary>The canonical bytes of an id: the 16 bytes its GUID text spells, in order (section 1).</summary>
    public static byte[] IdBytes(string id) => Convert.FromHexString(id.Replace("-", string.Empty, StringComparison.Ordinal));

    /// <summary>The bytes <see cref="Write"/> stores for <paramref name="content"/> with <paramref name="compression"/>.</summary>
    public static byte[] Compress(byte[] content, PackCompression compression)
    {
        switch (compression)
        {
            case PackCompression.None:
                return content;
            case PackCompression.Deflate:
                // Disposing the DeflateStream flushes it and closes output, whose bytes ToArray still returns.
                var output = new MemoryStream();
                using (var deflate = new DeflateStream(output, CompressionLevel.Optimal))
                {
                    deflate.Write(content);
                }

                return output.ToArray();
            case PackCompression.Brotli:
                byte[] buffer = new byte[BrotliEncoder.GetMaxCompressedLength(content.Length)];
                return BrotliEncoder.TryCompress(content, buffer, out int written)
                    ? buffer[..written]
                    : throw new InvalidOperationException("Brotli compression failed.");
            default:
                throw new ArgumentOutOfRangeException(nameof(compression), compression, "Unknown compression.");
        }
    }

    private static int RoundUp16(int value) => (value + 15) / 16 * 16;
}
