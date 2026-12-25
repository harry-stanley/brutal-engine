using System;
using System.Buffers.Binary;
using BrutalEngine.Core;
using static System.FormattableString;

namespace BrutalEngine.Rendering2D.Atlases.Internal;

/// <summary>The animation tags of a cooked sprite atlas.</summary>
/// <param name="Tags">The tags, in the file's order.</param>
/// <param name="Names">The name of each, at the same place.</param>
internal readonly record struct AtlasTags(SpriteTag[] Tags, string[] Names);

/// <summary>
/// Reads the animation tags of a cooked sprite atlas (docs/design/rendering2d.md, section 5). Stateless; any thread may
/// use it.
/// </summary>
internal static class AtlasTagReader
{
    // The offsets of an entry's fields; the name's offset is at 0. Two fields are reserved.
    private const int NameLengthOffset = 4;
    private const int DirectionOffset = 6;
    private const int FirstReservedOffset = 7;
    private const int FromOffset = 8;
    private const int ToOffset = 10;
    private const int RepeatOffset = 12;
    private const int SecondReservedOffset = 14;

    /// <summary>Checks and reads the tags' table and the names in it.</summary>
    /// <param name="payload">The payload that <paramref name="header"/> was read from.</param>
    /// <param name="header">A header that <see cref="AtlasHeader.Read"/> returned.</param>
    /// <returns>
    /// The tags, none for an atlas without them, or the first failed check's <see cref="ErrorKind.InvalidData"/>. Its message
    /// names the tag's index and the field, the value and what is allowed. The checks, tag by tag, in order:
    /// <list type="number">
    /// <item>The name passes <see cref="AtlasHeader.ReadName"/>.</item>
    /// <item>The direction is 0 to 3.</item>
    /// <item>The first region isn't behind the last, and the last is one of the atlas's.</item>
    /// <item>The two reserved fields are 0.</item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// Two tags may have one name. The regions themselves aren't looked at, so a tag may also hold members and slices, whose
    /// duration is 0. Allocates the arrays and the names; a failure also allocates its message.
    /// </remarks>
    internal static Result<AtlasTags> ReadAll(ReadOnlySpan<byte> payload, in AtlasHeader header)
    {
        var tags = new SpriteTag[header.TagCount];
        string[] names = new string[header.TagCount];
        for (int i = 0; i < tags.Length; i++)
        {
            ReadOnlySpan<byte> entry = payload.Slice(header.TagOffset + (AtlasHeader.TagSize * i), AtlasHeader.TagSize);
            byte direction = entry[DirectionOffset];
            (int from, int to) = (U16(entry, FromOffset), U16(entry, ToOffset));
            string? problem = header.ReadName(payload, BinaryPrimitives.ReadUInt32LittleEndian(entry), U16(entry, NameLengthOffset), out names[i])
                ?? (direction <= (int)SpriteTagDirection.PingPongReverse ? null : Invariant($"direction {direction}, expected 0 to {(int)SpriteTagDirection.PingPongReverse}"))
                ?? (from <= to ? null : Invariant($"from {from}, expected at most {to}, the tag's to"))
                ?? (to < header.RegionCount ? null : Invariant($"to {to}, expected below {header.RegionCount}, the RegionCount"))
                ?? ReservedProblem(FirstReservedOffset, entry[FirstReservedOffset])
                ?? ReservedProblem(SecondReservedOffset, U16(entry, SecondReservedOffset));
            if (problem is not null)
            {
                return AtlasHeader.Invalid("tags", i, problem);
            }

            tags[i] = new SpriteTag(from, to, (SpriteTagDirection)direction, U16(entry, RepeatOffset));
        }

        return new AtlasTags(tags, names);
    }

    private static string? ReservedProblem(int offset, int value) =>
        value == 0 ? null : Invariant($"reserved at {offset} is 0x{value:x4}, expected 0");

    private static ushort U16(ReadOnlySpan<byte> entry, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(entry[offset..]);
}
