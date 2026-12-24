using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Atlases;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

public sealed class SpriteAtlasTests
{
    // The most regions a cooked atlas can have.
    private const int MostRegions = 65_535;

    private static readonly Lazy<SpriteAtlas> _large = new(() => OfMembers(MostRegions));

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

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(MostRegions)]
    public void Lookups_FindEveryRegion(int count)
    {
        SpriteAtlas atlas = count == MostRegions ? _large.Value : OfMembers(count);

        Assert.Equal(count, atlas.RegionCount);
        for (int i = 0; i < count; i++)
        {
            AssertFound(atlas, i);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(MostRegions)]
    public void Lookups_Miss(int count)
    {
        SpriteAtlas atlas = count == MostRegions ? _large.Value : OfMembers(count);

        // Beside every key and id of the atlas, one it hasn't got; and before the first and after the last of them.
        for (int i = 0; i < count; i++)
        {
            AssertNoRegion(atlas, Key(i, known: false));
            AssertNoMember(atlas, Member(i, known: false));
        }

        AssertNoRegion(atlas, default);
        AssertNoRegion(atlas, new SpriteRegionKey(uint.MaxValue - 1));
        AssertNoMember(atlas, default);
        AssertNoMember(atlas, AssetId.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"));
    }

    [Fact]
    public void TryFindMember_OnlyMembersHaveIds()
    {
        // No cooked atlas is like this one: a frame and a slice with an id, and a member without. The ids stay out all the
        // same, and nothing is found for none.
        SpriteRegion[] regions =
        [
            new() { Key = Key(0), Kind = SpriteRegionKind.Frame, Member = Member(0) },
            new() { Key = Key(1), Kind = SpriteRegionKind.Member },
            new() { Key = Key(2), Kind = SpriteRegionKind.Slice, Member = Member(2) },
            new() { Key = Key(3), Kind = SpriteRegionKind.Member, Member = Member(3) },
        ];
        SpriteAtlas atlas = new(_pages, regions, _regionNames, _tags, _tagNames);

        AssertNoMember(atlas, Member(0));
        AssertNoMember(atlas, default);
        AssertNoMember(atlas, Member(2));
        AssertFound(atlas, 3);

        // An Aseprite atlas has no members at all.
        AssertNoMember(new SpriteAtlas(_pages, regions[..1], ["walk 0"], [], []), Member(0));
    }

    [Fact]
    public void TryFindRegion_AnotherNameWithTheSameKey()
    {
        // The two words have the same FNV-1a hash, and only one of them is in the atlas.
        SpriteAtlas atlas = Small();

        Assert.True(atlas.TryFindRegion(SpriteRegionKey.FromName("costarring"), out int index));
        Assert.Equal("liquid", atlas.GetRegionName(index));
    }

    [Fact]
    public void Lookups_FromSeveralThreads()
    {
        const int Threads = 8;
        const int Regions = 5_000;

        // An atlas that nothing has looked into yet, so that work put off to the first lookup would show.
        SpriteAtlas atlas = OfMembers(Regions);
        ConcurrentQueue<Exception> failures = new();
        using Barrier start = new(Threads);
        CancellationToken token = TestContext.Current.CancellationToken;
        Thread[] threads = [.. Enumerable.Range(0, Threads).Select(t => new Thread(() =>
        {
            Exception? failure = Record.Exception(() =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(30), token));

                // Each thread looks for the same regions in another order.
                for (int i = 0; i < Regions; i++)
                {
                    AssertFound(atlas, (i + (t * (Regions / Threads))) % Regions);
                }
            });
            if (failure is not null)
            {
                failures.Enqueue(failure);
            }
        }))];

        foreach (Thread thread in threads)
        {
            thread.Start();
        }

        Assert.All(threads, thread => Assert.True(thread.Join(TimeSpan.FromSeconds(60))));
        Assert.Empty(failures);
    }

    [Theory]
    [InlineData(new uint[] { }, true)]
    [InlineData(new uint[] { 7 }, true)]
    [InlineData(new uint[] { 0, 1, 2 }, true)]
    [InlineData(new uint[] { 1, 1, 2 }, false)]
    [InlineData(new uint[] { 1, 2, 2 }, false)]
    public void AllDiffer_ComparesNeighbours(uint[] ascending, bool expected)
    {
        // What a debug build asserts of the keys and the member ids.
        Assert.Equal(expected, SpriteAtlas.AllDiffer<uint>(ascending));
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

    // Calls every member that doesn't throw, with a hit and a miss of each lookup, and folds each result into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Exercise(SpriteAtlas atlas, int rounds)
    {
        float checksum = 0f;
        for (int i = 0; i < rounds; i++)
        {
            checksum += atlas.PageCount + atlas.RegionCount + atlas.TagCount;
            checksum += atlas.GetPage(i % 2).Width + atlas.GetRegionName(i % 4).Length + atlas.GetTagName(i % 3).Length;
            checksum += atlas.GetRegion(i % 4).DurationMs + atlas.GetTag(i % 3).ToRegion;
            checksum += (atlas.TryFindRegion(new SpriteRegionKey(0x1B3B5C59), out int region) ? 1 : 0) + region;
            checksum += (atlas.TryFindRegion(new SpriteRegionKey((uint)i), out region) ? 1 : 0) + region;
            checksum += (atlas.TryFindMember(Member(0), out int member) ? 1 : 0) + member;
            checksum += (atlas.TryFindMember(Member(i, known: false), out member) ? 1 : 0) + member;
            checksum += (atlas.TryFindMember(default, out member) ? 1 : 0) + member;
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

    // Compares without an Assert call for each region, which would take most of the time of 65,535.
    private static void AssertFound(SpriteAtlas atlas, int region)
    {
        bool byKey = atlas.TryFindRegion(Key(region), out int keyRegion);
        bool byMember = atlas.TryFindMember(Member(region), out int memberRegion);
        if (!byKey || keyRegion != region || !byMember || memberRegion != region)
        {
            Assert.Fail($"Region {region}: by key {byKey}, {keyRegion}; by member id {byMember}, {memberRegion}.");
        }
    }

    private static void AssertNoRegion(SpriteAtlas atlas, SpriteRegionKey key)
    {
        if (atlas.TryFindRegion(key, out int region) || region != -1)
        {
            Assert.Fail($"{key} gives region {region}.");
        }
    }

    private static void AssertNoMember(SpriteAtlas atlas, AssetId member)
    {
        if (atlas.TryFindMember(member, out int region) || region != -1)
        {
            Assert.Fail($"{member} gives region {region}.");
        }
    }

    // An atlas of member regions whose keys and ids are in neither the regions' order nor each other's; with two regions,
    // both orders are the reverse.
    private static SpriteAtlas OfMembers(int count)
    {
        var regions = new SpriteRegion[count];
        for (int i = 0; i < count; i++)
        {
            regions[i] = new SpriteRegion { Key = Key(i), Member = Member(i) };
        }

        return new SpriteAtlas([Page(1)], regions, new string[count], [], []);
    }

    // The keys of the atlas's regions are odd and all differ; the even number below each is the key of none.
    private static SpriteRegionKey Key(int region, bool known = true) =>
        new(unchecked(((uint)~region * 0x9E37_79B1) << 1) | (known ? 1u : 0u));

    // Likewise the member ids. The ids of every third region share their upper half.
    private static AssetId Member(int region, bool known = true)
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteInt32BigEndian(bytes, 2 - (region % 3));
        BinaryPrimitives.WriteUInt32BigEndian(bytes[12..], unchecked(((uint)~region * 0x85EB_CA6B) << 1) | (known ? 1u : 0u));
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
