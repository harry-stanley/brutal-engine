using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Atlases;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

public sealed class SpriteAtlasTests
{
    // The tables of a small atlas: 2 pages, 4 regions of every kind and 3 tags, no two entries of a table alike.
    private readonly TextureAsset[] _pages = [Page(1), Page(2)];
    private readonly SpriteRegion[] _regions =
    [
        new()
        {
            Key = SpriteRegionKey.FromName("walk 0"),
            Kind = SpriteRegionKind.Frame,
            Page = 1,
            Texels = new TexelRect(1, 2, 3, 4),
            DurationMs = 100,
        },
        Hero(page: 0),
        new()
        {
            Key = SpriteRegionKey.FromName("hat"),
            Kind = SpriteRegionKind.Slice,
            Page = 1,
            Texels = new TexelRect(6, 1, 11, 13),
            Uv = new Rect2D(0.375f, 0.0625f, 0.6875f, 0.8125f),
            OffsetX = 40,
            OffsetY = 7,
            SourceWidth = 64,
            SourceHeight = 32,
            Pivot = new Vector2(0.1f, -4.1f),
        },
        new() { Key = SpriteRegionKey.FromName("liquid"), Kind = SpriteRegionKind.Member, Member = Member(0) },
    ];

    private readonly string[] _regionNames = ["walk 0", "hero", "hat", "liquid"];
    private readonly SpriteTag[] _tags =
        [new(0, 0, SpriteTagDirection.Forward, 0), new(1, 2, SpriteTagDirection.PingPong, 2), new(0, 3, SpriteTagDirection.Reverse, 1)];

    private readonly string[] _tagNames = ["walk", "turn", "all"];

    [Fact]
    public void Getters_ReturnTheTables()
    {
        SpriteAtlas atlas = Small();

        Assert.Equal((2, 4, 3), (atlas.PageCount, atlas.RegionCount, atlas.TagCount));
        Assert.All(_pages, (page, i) => Assert.Same(page, atlas.GetPage(i)));
        Assert.All(_regions, (region, i) => Assert.Equal(region, atlas.GetRegion(i)));
        Assert.All(_regionNames, (name, i) => Assert.Same(name, atlas.GetRegionName(i)));
        Assert.All(_tags, (tag, i) => Assert.Equal(tag, atlas.GetTag(i)));
        Assert.All(_tagNames, (name, i) => Assert.Same(name, atlas.GetTagName(i)));

        // Where the atlas keeps them, not copies.
        Assert.True(Unsafe.AreSame(in atlas.GetRegion(2), in atlas.GetRegion(2)));
        Assert.True(Unsafe.AreSame(in atlas.GetTag(1), in atlas.GetTag(1)));
    }

    [Theory]
    [InlineData("GetPage", "index", "PageCount", 2)]
    [InlineData("GetRegion", "index", "RegionCount", 4)]
    [InlineData("GetRegionName", "index", "RegionCount", 4)]
    [InlineData("GetTag", "index", "TagCount", 3)]
    [InlineData("GetTagName", "index", "TagCount", 3)]
    [InlineData("GetTag", "index", "TagCount", 0)]
    public void IndexOutOfRange_Throws(string member, string parameter, string table, int count)
    {
        SpriteAtlas atlas = count == 0 ? new(_pages, _regions, _regionNames, [], []) : Small();
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        CultureInfo before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            Assert.All([-1, count, int.MinValue, int.MaxValue], index =>
            {
                ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(() => Call(atlas, member, index));

                Assert.Equal((parameter, index), (thrown.ParamName, thrown.ActualValue));
                Assert.StartsWith(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The index is {index}, but must be at least 0 and below {table}, which is {count}. (Parameter '{parameter}')"),
                    thrown.Message,
                    StringComparison.Ordinal);
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        SpriteAtlas atlas = Small();

        // Warm-up: every measured call once, so that first-use runtime work stays outside the window. A collection in between
        // rebuilds any cache that only a weak handle keeps.
        _ = Exercise(atlas, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        float checksum = Exercise(atlas, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0f, checksum);
    }

    // Calls every member and folds each result into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Exercise(SpriteAtlas atlas, int rounds)
    {
        float checksum = 0f;
        for (int i = 0; i < rounds; i++)
        {
            checksum += atlas.PageCount + atlas.RegionCount + atlas.TagCount;
            checksum += atlas.GetPage(i % 2).Width + atlas.GetRegionName(i % 4).Length + atlas.GetTagName(i % 3).Length;
            checksum += atlas.GetRegion(i % 4).DurationMs + atlas.GetTag(i % 3).ToRegion;
        }

        return checksum;
    }

    private static object Call(SpriteAtlas atlas, string member, int index) => member switch
    {
        "GetPage" => atlas.GetPage(index),
        "GetRegion" => atlas.GetRegion(index),
        "GetRegionName" => atlas.GetRegionName(index),
        "GetTag" => atlas.GetTag(index),
        _ => atlas.GetTagName(index),
    };

    // The member ids of the regions all differ, and those of every third region share their upper half.
    private static AssetId Member(int region)
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteInt32BigEndian(bytes, 2 - (region % 3));
        BinaryPrimitives.WriteUInt32BigEndian(bytes[12..], unchecked(((uint)~region * 0x85EB_CA6B) << 1) | 1u);
        return AssetId.ReadBytes(bytes);
    }

    private static TextureAsset Page(ulong slot) => new(
        Unsafe.BitCast<ulong, TextureHandle>((3ul << 32) | slot),
        Unsafe.BitCast<ulong, TextureViewHandle>((4ul << 32) | slot),
        16,
        16,
        TextureFormat.Rgba8UnormSrgb);

    // The region of the design note's worked example.
    private static SpriteRegion Hero(int page) => new()
    {
        Key = SpriteRegionKey.FromName("hero"),
        Member = AssetId.Parse("3e2a91c4-7b0d-4f52-8a61-b093d417e825"),
        Page = page,
        Texels = new TexelRect(2, 1, 12, 14),
        Uv = new Rect2D(0.125f, 0.0625f, 0.75f, 0.875f),
        OffsetX = 2,
        OffsetY = 1,
        SourceWidth = 16,
        SourceHeight = 16,
        Pivot = new Vector2(8f, 16f),
    };

    private SpriteAtlas Small() => new(_pages, _regions, _regionNames, _tags, _tagNames);
}
