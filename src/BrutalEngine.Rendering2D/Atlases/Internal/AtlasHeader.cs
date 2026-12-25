using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Unicode;
using BrutalEngine.Core;
using static System.FormattableString;

namespace BrutalEngine.Rendering2D.Atlases.Internal;

/// <summary>
/// The checked header of a cooked sprite atlas, kind <c>ATLS</c> version 1 (docs/design/rendering2d.md, section 5). The
/// tables of the pages, regions and tags follow it, then the string table.
/// </summary>
/// <param name="PageCount">The number of pages, 1 to 64.</param>
/// <param name="RegionCount">The number of regions, 1 to 65,535.</param>
/// <param name="TagCount">The number of tags, 0 to 4,096.</param>
/// <param name="StringBytes">The size of the string table in bytes.</param>
/// <remarks>
/// The payload is little-endian, whatever the machine is. A header from <see cref="Read"/> fits its payload: the four
/// tables are inside it, and nothing is after them. What they hold isn't checked here. Immutable; any thread may use it.
/// </remarks>
internal readonly record struct AtlasHeader(int PageCount, int RegionCount, int TagCount, int StringBytes)
{
    /// <summary>The size of the header in bytes, and so the offset of the pages' table.</summary>
    internal const int Size = 32;

    /// <summary>The size of a region's entry in bytes.</summary>
    internal const int RegionSize = 64;

    /// <summary>The size of a tag's entry in bytes.</summary>
    internal const int TagSize = 16;

    // The offsets of the fields; Version is at 0. The reserved bytes are the rest of the header.
    private const int FlagsOffset = 2;
    private const int PageCountOffset = 4;
    private const int RegionCountOffset = 8;
    private const int TagCountOffset = 12;
    private const int StringBytesOffset = 16;
    private const int ReservedOffset = 20;

    private const int SupportedVersion = 1;
    private const int MaxPages = 64;
    private const int MaxRegions = 65_535;
    private const int MaxTags = 4_096;
    private const int MaxNameBytes = 255;

    /// <summary>The offset of the regions' table in the payload.</summary>
    public int RegionOffset => Size + (AtlasPage.EntrySize * PageCount);

    /// <summary>The offset of the tags' table in the payload.</summary>
    public int TagOffset => RegionOffset + (RegionSize * RegionCount);

    /// <summary>The offset of the string table in the payload.</summary>
    public int StringOffset => TagOffset + (TagSize * TagCount);

    /// <summary>Checks the header of a whole payload and its length, and reads it.</summary>
    /// <param name="payload">The whole payload.</param>
    /// <returns>
    /// The header, or the first failed check's error. Its message names the field, its value and what is allowed. The
    /// checks, in order, each <see cref="ErrorKind.InvalidData"/> except for a newer version:
    /// <list type="number">
    /// <item>The payload is at least as long as the header.</item>
    /// <item>The version is 1; a newer one is <see cref="ErrorKind.Unsupported"/>.</item>
    /// <item>The flags are 0.</item>
    /// <item>There are 1 to 64 pages, then 1 to 65,535 regions, then at most 4,096 tags.</item>
    /// <item>The payload is exactly the header, the tables and the strings.</item>
    /// <item>The 12 reserved bytes are 0.</item>
    /// </list>
    /// </returns>
    /// <remarks>Success allocates nothing; a failure allocates its message, which quotes only numbers.</remarks>
    internal static Result<AtlasHeader> Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < Size)
        {
            return Fail(ErrorKind.InvalidData, $"length {payload.Length}, shorter than the {Size}-byte header");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        if (version == 0)
        {
            return Fail(ErrorKind.InvalidData, $"Version 0, expected {SupportedVersion}");
        }

        if (version > SupportedVersion)
        {
            return Fail(ErrorKind.Unsupported, $"Version {version}, newer than this engine reads ({SupportedVersion})");
        }

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(payload[FlagsOffset..]);
        if (flags != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Flags 0x{flags:x4}, expected 0");
        }

        uint pages = BinaryPrimitives.ReadUInt32LittleEndian(payload[PageCountOffset..]);
        if (pages is 0 or > MaxPages)
        {
            return Fail(ErrorKind.InvalidData, $"PageCount {pages}, expected 1 to {MaxPages}");
        }

        uint regions = BinaryPrimitives.ReadUInt32LittleEndian(payload[RegionCountOffset..]);
        if (regions is 0 or > MaxRegions)
        {
            return Fail(ErrorKind.InvalidData, $"RegionCount {regions}, expected 1 to {MaxRegions}");
        }

        uint tags = BinaryPrimitives.ReadUInt32LittleEndian(payload[TagCountOffset..]);
        if (tags > MaxTags)
        {
            return Fail(ErrorKind.InvalidData, $"TagCount {tags}, expected 0 to {MaxTags}");
        }

        // 64-bit, so that no number of string bytes can make the sum wrap to the payload's length. No range is given for
        // that number, but past this check it is at most the payload's length, and so it fits an int.
        uint stringBytes = BinaryPrimitives.ReadUInt32LittleEndian(payload[StringBytesOffset..]);
        long length = Size + (AtlasPage.EntrySize * pages) + (RegionSize * regions) + (TagSize * tags) + (long)stringBytes;
        if (payload.Length != length)
        {
            return Fail(
                ErrorKind.InvalidData,
                $"length {payload.Length}, expected {length} ({Size} + {AtlasPage.EntrySize} x {pages} pages + {RegionSize} x {regions} regions + {TagSize} x {tags} tags + {stringBytes} string bytes)");
        }

        for (int i = ReservedOffset; i < Size; i++)
        {
            if (payload[i] != 0)
            {
                return Fail(ErrorKind.InvalidData, $"Reserved at {i} is 0x{payload[i]:x2}, expected 0");
            }
        }

        return new AtlasHeader((int)pages, (int)regions, (int)tags, (int)stringBytes);
    }

    /// <summary>Checks and reads the name of a region or a tag.</summary>
    /// <param name="payload">The payload that this header was read from.</param>
    /// <param name="offset">Where the name starts in the string table, in bytes, as the entry has it.</param>
    /// <param name="length">The length of the name in bytes, as the entry has it.</param>
    /// <param name="name">Receives the name, or an empty text when a check fails.</param>
    /// <returns>
    /// <see langword="null"/>, or what is wrong, from the field's name on. The checks, in order: the name has 1 to 255
    /// bytes, it ends inside the string table, and it is valid UTF-8. It may hold any character, U+0000 too.
    /// </returns>
    /// <remarks>Allocates the name, or the text of the failed check.</remarks>
    internal string? ReadName(ReadOnlySpan<byte> payload, uint offset, int length, out string name)
    {
        name = string.Empty;
        if (length is < 1 or > MaxNameBytes)
        {
            return Invariant($"nameLength {length}, expected 1 to {MaxNameBytes}");
        }

        // 64-bit, so that no offset can make the sum wrap to a place inside the table.
        long end = (long)offset + length;
        if (end > StringBytes)
        {
            return Invariant($"nameLength {length} from nameOffset {offset} ends at {end}, expected at most {StringBytes}, the StringBytes");
        }

        ReadOnlySpan<byte> bytes = payload.Slice(StringOffset + (int)offset, length);
        if (!Utf8.IsValid(bytes))
        {
            return Invariant($"name, {length} bytes from {offset} in the string table, expected valid UTF-8");
        }

        name = Encoding.UTF8.GetString(bytes);
        return null;
    }

    /// <summary>The error for an entry of a table.</summary>
    /// <param name="table">The table's name.</param>
    /// <param name="index">The entry's index.</param>
    /// <param name="problem">What is wrong, from the field's name on.</param>
    /// <returns>An <see cref="ErrorKind.InvalidData"/> such as <c>atlas payload: regions[12].kind 3, expected 0 to 2</c>.</returns>
    internal static EngineError Invalid(string table, int index, string problem) =>
        new(ErrorKind.InvalidData, Invariant($"atlas payload: {table}[{index}].{problem}"));

    private static EngineError Fail(ErrorKind kind, FormattableString detail) =>
        new(kind, string.Concat("atlas payload: ", detail.ToString(CultureInfo.InvariantCulture)));
}
