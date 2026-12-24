using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets;
using BrutalEngine.Rendering2D.Atlases;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

public sealed class AtlasValueTests
{
    [Fact]
    public void Enums_MatchTheNote()
    {
        // Written from docs/design/rendering2d.md section 5: enum SpriteRegionKind { Member = 0, Frame, Slice } and
        // enum SpriteTagDirection { Forward = 0, Reverse, PingPong, PingPongReverse }.
        AssertMembers<SpriteRegionKind>([("Member", 0), ("Frame", 1), ("Slice", 2)]);
        AssertMembers<SpriteTagDirection>([("Forward", 0), ("Reverse", 1), ("PingPong", 2), ("PingPongReverse", 3)]);
    }

    [Fact]
    public void Region_DefaultsAndEquality()
    {
        SpriteRegion zero = default;
        Assert.Equal(new SpriteRegionKey(0u), zero.Key);
        Assert.Equal(SpriteRegionKind.Member, zero.Kind);
        Assert.True(zero.Member.IsNone);
        Assert.Equal((0, 0, 0, 0, 0, 0), (zero.Page, zero.OffsetX, zero.OffsetY, zero.SourceWidth, zero.SourceHeight, zero.DurationMs));
        Assert.True(zero.Texels.IsEmpty);
        Assert.True(zero.Uv.IsEmpty);
        Assert.Equal(Vector2.Zero, zero.Pivot);
        Assert.True(zero.NineSlice.IsEmpty);

        SpriteRegion region = Region();
        SpriteRegion same = Region();
        Assert.True(region.Equals(same));
        Assert.True(region == same);
        Assert.Equal(region.GetHashCode(), same.GetHashCode());

        // One change per member, in the sketch's order.
        SpriteRegion[] changed =
        [
            region with { Key = new SpriteRegionKey(1u) },
            region with { Kind = SpriteRegionKind.Slice },
            region with { Member = default },
            region with { Page = 9 },
            region with { Texels = region.Texels with { Height = 9 } },
            region with { Uv = region.Uv with { Height = 0.5f } },
            region with { OffsetX = 9 },
            region with { OffsetY = 9 },
            region with { SourceWidth = 9 },
            region with { SourceHeight = 9 },
            region with { Pivot = new Vector2(8f, 9f) },
            region with { NineSlice = region.NineSlice with { Height = 9 } },
            region with { DurationMs = 9 },
        ];
        Assert.All(changed, other =>
        {
            Assert.False(region.Equals(other));
            Assert.True(region != other);
        });
    }

    [Fact]
    public void Tag_DefaultsAndEquality()
    {
        Assert.Equal(new SpriteTag(0, 0, SpriteTagDirection.Forward, 0), default);

        SpriteTag tag = new(2, 5, SpriteTagDirection.PingPong, 3);
        SpriteTag same = new(2, 5, SpriteTagDirection.PingPong, 3);
        Assert.True(tag == same);
        Assert.Equal(tag.GetHashCode(), same.GetHashCode());

        SpriteTag[] changed =
        [
            tag with { FromRegion = 5 },
            tag with { ToRegion = 2 },
            tag with { Direction = SpriteTagDirection.PingPongReverse },
            tag with { Repeat = 0 },
        ];
        Assert.All(changed, other => Assert.True(tag != other));
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxedRegion = Region();
        object boxedTag = new SpriteTag(2, 5, SpriteTagDirection.PingPong, 3);

        // Warm-up: every measured call once, so first-use runtime work (the equality comparers) stays outside the
        // window. A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        _ = Exercise(boxedRegion, boxedTag, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        float checksum = Exercise(boxedRegion, boxedTag, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0f, checksum);
    }

    // The design note's worked example as a region of page 1, with the members it leaves at zero set too.
    private static SpriteRegion Region() => new()
    {
        Key = SpriteRegionKey.FromName("hero"),
        Kind = SpriteRegionKind.Frame,
        Member = AssetId.FromGuid(new Guid("3e2a91c4-7b0d-4f52-8a61-b093d417e825")),
        Page = 1,
        Texels = new TexelRect(2, 1, 12, 14),
        Uv = new Rect2D(0.125f, 0.0625f, 0.75f, 0.875f),
        OffsetX = 2,
        OffsetY = 1,
        SourceWidth = 16,
        SourceHeight = 16,
        Pivot = new Vector2(8f, 16f),
        NineSlice = new TexelRect(4, 5, 6, 7),
        DurationMs = 100,
    };

    private static void AssertMembers<T>((string Name, int Value)[] expected)
        where T : struct, Enum
    {
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(T)));
        Assert.Equal(expected, Enum.GetValues<T>().Select(v => (v.ToString(), Convert.ToInt32(v, CultureInfo.InvariantCulture))));
    }

    // Builds each value, then calls every getter and equality member, folding each result into the checksum. ToString
    // is the one member documented as allocating.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Exercise(object boxedRegion, object boxedTag, int rounds)
    {
        float checksum = 0f;
        for (int i = 0; i < rounds; i++)
        {
            SpriteRegion region = Region() with { Page = i };
            SpriteRegion other = Region();
            checksum += region.Key.Value + (int)region.Kind + (region.Member.IsNone ? 1 : 0) + region.Page;
            checksum += region.Texels.Width + region.Uv.Width + region.OffsetX + region.OffsetY + region.Pivot.X;
            checksum += region.SourceWidth + region.SourceHeight + region.NineSlice.Width + region.DurationMs;
            checksum += (region.Equals(other) ? 1 : 0) + (region == other ? 1 : 0) + (region != other ? 1 : 0);
            checksum += (region.Equals(boxedRegion) ? 1 : 0) + (region.GetHashCode() & 0xFF);

            SpriteTag tag = default(SpriteTag) with { FromRegion = i, ToRegion = 5, Direction = SpriteTagDirection.PingPong, Repeat = 3 };
            SpriteTag otherTag = new(2, 5, SpriteTagDirection.PingPong, 3);
            (int from, int to, SpriteTagDirection direction, int repeat) = tag;
            checksum += from + to + (int)direction + repeat;
            checksum += (tag.Equals(otherTag) ? 1 : 0) + (tag == otherTag ? 1 : 0) + (tag != otherTag ? 1 : 0);
            checksum += (tag.Equals(boxedTag) ? 1 : 0) + (tag.GetHashCode() & 0xFF);
        }

        return checksum;
    }
}
