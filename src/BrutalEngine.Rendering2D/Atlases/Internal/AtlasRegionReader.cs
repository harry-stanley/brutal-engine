using System;
using System.Buffers.Binary;
using System.Linq;
using System.Numerics;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Rendering2D.Materials;
using static System.FormattableString;

namespace BrutalEngine.Rendering2D.Atlases.Internal;

/// <summary>The regions of a cooked sprite atlas.</summary>
/// <param name="Regions">The regions, in the file's order.</param>
/// <param name="Names">The name of each, at the same place.</param>
internal readonly record struct AtlasRegions(SpriteRegion[] Regions, string[] Names);

/// <summary>
/// Reads the regions of a cooked sprite atlas (docs/design/rendering2d.md, section 5). Nothing reads its tags yet.
/// Stateless; any thread may use it.
/// </summary>
internal static class AtlasRegionReader
{
    // The offsets of an entry's fields; the key is at 0. A rectangle is X, Y, Width and Height, 16 bits each.
    private const int NameOffset = 4;
    private const int NameLengthOffset = 8;
    private const int KindOffset = 9;
    private const int PageOffset = 10;
    private const int TexelsOffset = 12;
    private const int OffsetXOffset = 20;
    private const int OffsetYOffset = 22;
    private const int SourceWidthOffset = 24;
    private const int SourceHeightOffset = 26;
    private const int PivotXOffset = 28;
    private const int PivotYOffset = 32;
    private const int SliceOffset = 36;
    private const int DurationOffset = 44;
    private const int MemberOffset = 48;

    private const int MaxSourceSize = 16_384;

    /// <summary>Checks and reads the regions' table and the names in it.</summary>
    /// <param name="payload">The payload that <paramref name="header"/> was read from.</param>
    /// <param name="header">A header that <see cref="AtlasHeader.Read"/> returned.</param>
    /// <param name="pages">The pages that <see cref="AtlasPage.ReadAll"/> returned for the same payload.</param>
    /// <returns>
    /// The regions, at least one, or the first failed check's <see cref="ErrorKind.InvalidData"/>. Its message names the
    /// region's index and the field, the value and what is allowed. The checks, region by region, in order:
    /// <list type="number">
    /// <item>The kind is 0 to 2, and the page is one of <paramref name="pages"/>.</item>
    /// <item>The rectangle ends inside its page, also when it is empty.</item>
    /// <item>The source frame's sides are 1 to 16,384, and the rectangle, at its offset, ends inside the frame.</item>
    /// <item>The pivot is finite.</item>
    /// <item>The nine-slice centre is all 0, or has a width and a height and ends inside the source frame.</item>
    /// <item>The duration is 1 to 2,147,483,647 ms for a frame, and 0 for the other kinds.</item>
    /// <item>The name passes <see cref="AtlasHeader.ReadName"/>, and the key is its hash.</item>
    /// <item>The member's id is set for a member, and none for the other kinds.</item>
    /// </list>
    /// Then, over all regions, no two have the same key, and after that no two members the same id. The message names the
    /// region with the lowest index that repeats an earlier one's value, and the first region with that value. For a key it
    /// says whether the two have one name, or two names with the same hash.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Names may overlap in the string table, so they can take more memory than it: at most 255 characters for each of
    /// 65,535 regions, about 33 MB. Bytes that no name uses aren't an error.
    /// </para>
    /// <para>
    /// The region's UV is worked out here: each of its four numbers is a quotient of whole texels, worked out as a
    /// <see cref="double"/> and rounded to a <see cref="float"/> once.
    /// </para>
    /// </remarks>
    internal static Result<AtlasRegions> ReadAll(ReadOnlySpan<byte> payload, in AtlasHeader header, ReadOnlySpan<AtlasPage> pages)
    {
        var regions = new SpriteRegion[header.RegionCount];
        string[] names = new string[header.RegionCount];
        for (int i = 0; i < regions.Length; i++)
        {
            ReadOnlySpan<byte> entry = payload.Slice(header.RegionOffset + (AtlasHeader.RegionSize * i), AtlasHeader.RegionSize);
            if (Read(entry, payload, header, pages, out regions[i], out names[i]) is { } problem)
            {
                return AtlasHeader.Invalid("regions", i, problem);
            }
        }

        // Equal names have equal keys, so the keys show both. Names are compared only for the first repeated key.
        if (FindRepeat([.. regions.Select((region, i) => (region.Key.Value, i))]) is { } key)
        {
            string name = Shader2D.Shown(names[key.Region]);
            return AtlasHeader.Invalid("regions", key.Region, names[key.Region] == names[key.First]
                ? Invariant($"name '{name}' is also regions[{key.First}]'s, expected another")
                : Invariant($"key 0x{regions[key.Region].Key.Value:x8} of '{name}' is also regions[{key.First}]'s, of '{Shader2D.Shown(names[key.First])}', expected another"));
        }

        return FindRepeat([.. regions.Index().Where(region => region.Item.Kind == SpriteRegionKind.Member).Select(region => (region.Item.Member, region.Index))]) is { } member
            ? AtlasHeader.Invalid("regions", member.Region, Invariant($"memberId {regions[member.Region].Member} is also regions[{member.First}]'s, expected another"))
            : new AtlasRegions(regions, names);
    }

    // The region, or what is wrong with it, from the field's name on.
    private static string? Read(
        ReadOnlySpan<byte> entry, ReadOnlySpan<byte> payload, in AtlasHeader header, ReadOnlySpan<AtlasPage> pages, out SpriteRegion region, out string name)
    {
        region = default;
        name = string.Empty;
        var kind = (SpriteRegionKind)entry[KindOffset];
        if (kind > SpriteRegionKind.Slice)
        {
            return Invariant($"kind {(int)kind}, expected 0 to {(int)SpriteRegionKind.Slice}");
        }

        int page = U16(entry, PageOffset);
        if (page >= pages.Length)
        {
            return Invariant($"page {page}, expected below {pages.Length}, the PageCount");
        }

        (int pageWidth, int pageHeight) = (pages[page].Width, pages[page].Height);
        TexelRect texels = ReadRect(entry[TexelsOffset..]);
        (int offsetX, int offsetY) = (U16(entry, OffsetXOffset), U16(entry, OffsetYOffset));
        (int sourceWidth, int sourceHeight) = (U16(entry, SourceWidthOffset), U16(entry, SourceHeightOffset));
        Vector2 pivot = new(
            BinaryPrimitives.ReadSingleLittleEndian(entry[PivotXOffset..]), BinaryPrimitives.ReadSingleLittleEndian(entry[PivotYOffset..]));
        TexelRect slice = ReadRect(entry[SliceOffset..]);
        uint duration = U32(entry, DurationOffset);
        SpriteRegionKey key = new(U32(entry, 0));
        var member = AssetId.ReadBytes(entry[MemberOffset..]);

        string? problem = EndProblem("width", texels.Width, "x", texels.X, pageWidth, "the width of its page")
            ?? EndProblem("height", texels.Height, "y", texels.Y, pageHeight, "the height of its page")
            ?? SourceProblem("sourceWidth", sourceWidth)
            ?? SourceProblem("sourceHeight", sourceHeight)
            ?? EndProblem("width", texels.Width, "offsetX", offsetX, sourceWidth, "the sourceWidth")
            ?? EndProblem("height", texels.Height, "offsetY", offsetY, sourceHeight, "the sourceHeight")
            ?? PivotProblem("pivotX", pivot.X)
            ?? PivotProblem("pivotY", pivot.Y)
            ?? SliceProblem(slice, sourceWidth, sourceHeight)
            ?? DurationProblem(kind, duration)
            ?? header.ReadName(payload, U32(entry, NameOffset), entry[NameLengthOffset], out name)
            ?? KeyProblem(key, name)
            ?? MemberProblem(kind, member);
        if (problem is not null)
        {
            return problem;
        }

        region = new SpriteRegion
        {
            Key = key,
            Kind = kind,
            Member = member,
            Page = page,
            Texels = texels,
            Uv = new Rect2D(
                (float)(texels.X / (double)pageWidth),
                (float)(texels.Y / (double)pageHeight),
                (float)(texels.Width / (double)pageWidth),
                (float)(texels.Height / (double)pageHeight)),
            OffsetX = offsetX,
            OffsetY = offsetY,
            SourceWidth = sourceWidth,
            SourceHeight = sourceHeight,
            Pivot = pivot,
            NineSlice = slice,
            DurationMs = (int)duration,
        };
        return null;
    }

    private static string? EndProblem(string sizeField, int size, string startField, int start, int limit, string what)
    {
        long end = (long)start + size;
        return end <= limit ? null : Invariant($"{sizeField} {size} from {startField} {start} ends at {end}, expected at most {limit}, {what}");
    }

    private static string? SourceProblem(string field, int size) =>
        size is >= 1 and <= MaxSourceSize ? null : Invariant($"{field} {size}, expected 1 to {MaxSourceSize}");

    private static string? PivotProblem(string field, float value) =>
        float.IsFinite(value) ? null : Invariant($"{field} {value}, expected a finite number");

    private static string? SliceProblem(TexelRect slice, int sourceWidth, int sourceHeight)
    {
        if (slice == default)
        {
            return null;
        }

        if (slice.IsEmpty)
        {
            return Invariant($"{(slice.Width == 0 ? "sliceWidth" : "sliceHeight")} 0, expected at least 1, or 0 in all four fields of the slice");
        }

        return EndProblem("sliceWidth", slice.Width, "sliceX", slice.X, sourceWidth, "the sourceWidth")
            ?? EndProblem("sliceHeight", slice.Height, "sliceY", slice.Y, sourceHeight, "the sourceHeight");
    }

    private static string? DurationProblem(SpriteRegionKind kind, uint duration)
    {
        if (kind == SpriteRegionKind.Frame)
        {
            return duration is >= 1 and <= int.MaxValue ? null : Invariant($"durationMs {duration}, expected 1 to {int.MaxValue} for a frame");
        }

        return duration == 0 ? null : Invariant($"durationMs {duration}, expected 0 for kind {(int)kind}, which isn't a frame");
    }

    private static string? KeyProblem(SpriteRegionKey key, string name)
    {
        var expected = SpriteRegionKey.FromName(name);
        return key == expected ? null : Invariant($"key 0x{key.Value:x8}, expected 0x{expected.Value:x8}, the hash of its name '{Shader2D.Shown(name)}'");
    }

    private static string? MemberProblem(SpriteRegionKind kind, AssetId member)
    {
        if (kind == SpriteRegionKind.Member)
        {
            return member.IsNone ? "memberId is none, expected the member's asset id" : null;
        }

        return member.IsNone ? null : Invariant($"memberId {member}, expected none for kind {(int)kind}, which isn't a member");
    }

    // The region with the lowest index that has the value of an earlier one, and the first region with that value.
    private static (int Region, int First)? FindRepeat<T>((T Value, int Region)[] entries)
        where T : IEquatable<T>
    {
        // By value, and by index where the values are the same. So in a run of one value the first two are the answer for it.
        Array.Sort(entries);
        (int Region, int First)? repeat = null;
        for (int i = 1; i < entries.Length; i++)
        {
            if (entries[i].Value.Equals(entries[i - 1].Value) && (repeat is null || entries[i].Region < repeat.Value.Region))
            {
                repeat = (entries[i].Region, entries[i - 1].Region);
            }
        }

        return repeat;
    }

    private static TexelRect ReadRect(ReadOnlySpan<byte> fields) => new(U16(fields, 0), U16(fields, 2), U16(fields, 4), U16(fields, 6));

    private static ushort U16(ReadOnlySpan<byte> entry, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(entry[offset..]);

    private static uint U32(ReadOnlySpan<byte> entry, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(entry[offset..]);
}
