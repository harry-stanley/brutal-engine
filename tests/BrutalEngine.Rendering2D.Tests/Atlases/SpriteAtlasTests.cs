using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Atlases;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Tests.Planning;
using CsCheck;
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
    [InlineData("CreateSprite", "region", "RegionCount", 4)]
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
    public void CreateSprite_WorkedExample()
    {
        // The atlas of the design note's example: one page of 16 x 16 texels and one region, trimmed from 16 x 16 to 12 x 14.
        SpriteAtlas atlas = new([Page(1)], [Hero(page: 0)], ["hero"], [], []);

        Sprite2D sprite = atlas.CreateSprite(0, 1f, Matrix3x2.Identity);

        Assert.Equal(new Rect2D(-6f, -15f, 12f, 14f), sprite.Quad);
        Assert.Equal(new Rect2D(0.125f, 0.0625f, 0.75f, 0.875f), sprite.Uv);
        Assert.Equal(atlas.GetPage(0).View, sprite.Texture);
        Assert.Equal(Matrix3x2.Identity, sprite.Transform);
        Assert.Equal(0xFFFFFFFF, sprite.Color);
        Assert.Equal((SpriteFlags.None, default(RenderLayer), (short)0), (sprite.Flags, sprite.Layer, sprite.Order));
        Assert.Equal((default(MaterialHandle), 0u, 0ul), (sprite.Material, sprite.MaterialData, sprite.PickId));
    }

    [Fact]
    public void CreateSprite_RoundsOnce()
    {
        // Region 2 is on the second page, its frame is larger than what trimming left, and its pivot is no whole number.
        // Expected: the nearest floats to (40 - 0.1f) / 7, (7 + 4.1f) / 7, 11 / 7 and 13 / 7, from exact fractions. A float
        // in between, for the difference or for 1 / 7, gives a neighbour of them.
        Matrix3x2 transform = new(1f, 2f, 3f, 4f, 5f, 6f);

        Sprite2D sprite = Small().CreateSprite(2, 7f, transform);

        Assert.Equal(new Rect2D(5.6999998f, 1.5857142f, 1.5714285f, 1.8571428f), sprite.Quad);
        Assert.Equal(_regions[2].Uv, sprite.Uv);
        Assert.Equal(_pages[1].View, sprite.Texture);
        Assert.Equal(transform, sprite.Transform);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 5)]
    [InlineData(5, 0)]
    public void CreateSprite_EmptyRegion(int width, int height)
    {
        SpriteRegion trimmed = Hero(page: 0) with { Texels = new TexelRect(2, 1, width, height) };
        SpriteRegion atItsPivot = trimmed with { Key = Key(1), Member = Member(1), Pivot = new Vector2(2f, 1f) };
        SpriteAtlas atlas = new(_pages, [trimmed, atItsPivot], ["hero", "dot"], [], []);

        Sprite2D sprite = atlas.CreateSprite(0, 2f, Matrix3x2.Identity);

        // It is placed as any other region is: at the origin when its pivot is its own corner.
        Assert.Equal(new Rect2D(-3f, -7.5f, width / 2f, height / 2f), sprite.Quad);
        Assert.Equal(new Rect2D(0f, 0f, width / 2f, height / 2f), atlas.CreateSprite(1, 2f, Matrix3x2.Identity).Quad);
        Assert.True(sprite.Quad.IsEmpty);
        Assert.Empty(Kept(sprite));
    }

    [Fact]
    public void CreateSprite_TrimmingKeepsThePlace()
    {
        // Pivots in eighths of a texel, also outside the frame, and scales that are powers of 2: a float holds every number
        // here exactly, so that the two places can be compared as they are.
        var axes = Gen.Select(
            Gen.Int[1, 16_384],
            Gen.Int[0, 16_383],
            Gen.Int[0, 16_384],
            Gen.Int[-65_536, 131_072],
            (frame, start, size, pivot) =>
                (Frame: frame, Offset: start % frame, Size: size % (frame - (start % frame) + 1), Pivot: pivot / 8f));
        Gen<float> scales = Gen.Int[-4, 8].Select(exponent => MathF.ScaleB(1f, exponent));

        Gen.Select(axes, axes, scales).Sample((x, y, pixelsPerUnit) =>
        {
            SpriteRegion untrimmed = new()
            {
                Texels = new TexelRect(0, 0, x.Frame, y.Frame),
                SourceWidth = x.Frame,
                SourceHeight = y.Frame,
                Pivot = new Vector2(x.Pivot, y.Pivot),
            };
            SpriteRegion trimmed = untrimmed with
            {
                Key = Key(1),
                Member = Member(1),
                Texels = new TexelRect(0, 0, x.Size, y.Size),
                OffsetX = x.Offset,
                OffsetY = y.Offset,
            };
            SpriteAtlas atlas = new(_pages, [untrimmed, trimmed], ["untrimmed", "trimmed"], [], []);

            Rect2D whole = atlas.CreateSprite(0, pixelsPerUnit, Matrix3x2.Identity).Quad;
            Rect2D part = atlas.CreateSprite(1, pixelsPerUnit, Matrix3x2.Identity).Quad;

            // The pivot is the origin, and the part starts and ends at its own texels of the whole.
            float texel = 1f / pixelsPerUnit;
            Assert.Equal(new Rect2D(-x.Pivot * texel, -y.Pivot * texel, x.Frame * texel, y.Frame * texel), whole);
            Assert.Equal((whole.X + (x.Offset * texel), whole.Y + (y.Offset * texel)), (part.X, part.Y));
            Assert.Equal((whole.X + ((x.Offset + x.Size) * texel), whole.Y + ((y.Offset + y.Size) * texel)), (part.MaxX, part.MaxY));
        });
    }

    [Theory]
    [InlineData(0f, false)]
    [InlineData(-float.Epsilon, false)]
    [InlineData(-1f, false)]
    [InlineData(float.NaN, false)]
    [InlineData(float.PositiveInfinity, false)]
    [InlineData(float.NegativeInfinity, false)]
    [InlineData(float.Epsilon, true)]
    [InlineData(float.MaxValue, true)]
    public void PixelsPerUnit_Limits(float pixelsPerUnit, bool allowed)
    {
        SpriteAtlas atlas = Small();
        if (allowed)
        {
            // The largest scale gives a tiny sprite, which the planner keeps, and the smallest one an endless sprite, which
            // it culls.
            Sprite2D sprite = atlas.CreateSprite(1, pixelsPerUnit, Matrix3x2.Identity);
            Assert.Equal(new Rect2D(-6f / pixelsPerUnit, -15f / pixelsPerUnit, 12f / pixelsPerUnit, 14f / pixelsPerUnit), sprite.Quad);
            Assert.Equal(pixelsPerUnit == float.MaxValue ? 1 : 0, Kept(sprite).Length);
            return;
        }

        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(
            () => atlas.CreateSprite(1, pixelsPerUnit, Matrix3x2.Identity));
        Assert.Equal(("pixelsPerUnit", pixelsPerUnit), (thrown.ParamName, thrown.ActualValue));
        Assert.StartsWith("The pixels per unit must be finite and above 0.", thrown.Message, StringComparison.Ordinal);

        // The region is checked first.
        Assert.Throws<ArgumentOutOfRangeException>("region", () => atlas.CreateSprite(4, pixelsPerUnit, Matrix3x2.Identity));
    }

    [Theory]
    [InlineData(float.Epsilon)]
    [InlineData(3e-38f)] // 8 texels fit a float, 12 don't
    public void CreateSprite_QuadOverflows_Culled(float pixelsPerUnit)
    {
        // An axis of the region: its pivot is 8, so it starts before, at or after the pivot, with texels and without. The last
        // one's two edges are finite at 3e-38, 5 and 8 texels from the pivot and the near edge, but not the sum of them.
        (int Offset, int Size)[] axes = [(2, 12), (8, 12), (9, 12), (2, 0), (8, 0), (9, 0), (13, 8)];
        Matrix3x2[] transforms = [Matrix3x2.Identity, Matrix3x2.CreateRotation(0.5f), Matrix3x2.CreateScale(1e-30f, -1e-30f), default];
        SpriteRegion[] regions =
        [
            .. from x in axes
               from y in axes
               select Hero(page: 0) with
               {
                   Texels = new TexelRect(0, 0, x.Size, y.Size),
                   OffsetX = x.Offset,
                   OffsetY = y.Offset,
                   Pivot = new Vector2(8f),
               },
        ];
        List<Sprite2D> sprites = [];
        Assert.All(regions, region =>
        {
            SpriteAtlas atlas = new(_pages, [region], ["hero"], [], []);
            foreach (Matrix3x2 transform in transforms)
            {
                Sprite2D sprite = atlas.CreateSprite(0, pixelsPerUnit, transform);
                Rect2D quad = sprite.Quad;
                Assert.DoesNotContain(float.NaN, new[] { quad.X, quad.Y, quad.Width, quad.Height });
                sprites.Add(sprite);
                sprites.Add(sprite with { Flags = SpriteFlags.FlipX });
                sprites.Add(sprite with { Flags = SpriteFlags.FlipX | SpriteFlags.FlipY });
            }

            // At a usual scale the planner keeps it, unless it is empty.
            Assert.Equal(region.Texels.IsEmpty ? 0 : 1, Kept(atlas.CreateSprite(0, 1f, Matrix3x2.Identity)).Length);
        });

        Assert.Equal(49 * 4 * 3, sprites.Count);
        Assert.Empty(Kept([.. sprites]));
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

    [Fact]
    public void TryFind_FirstSearch_DoesNotAllocate()
    {
        // No warm-up of the search: nothing else has looked for a value of this type, so this is the process's first one.
        Unsearched[] values = [new(1), new(2)];
        int[] regions = [7, 8];
        _ = GC.GetAllocatedBytesForCurrentThread();
        long before = GC.GetAllocatedBytesForCurrentThread();

        bool found = SpriteAtlas.TryFind(values, regions, new Unsearched(2), out int region);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal((true, 8, 0L), (found, region, allocated));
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
            checksum += atlas.CreateSprite(i % 4, 16f, Matrix3x2.Identity).Quad.X;
        }

        return checksum;
    }

    private static object Call(SpriteAtlas atlas, string member, int index) => member switch
    {
        "GetPage" => atlas.GetPage(index),
        "GetRegion" => atlas.GetRegion(index),
        "GetRegionName" => atlas.GetRegionName(index),
        "GetTag" => atlas.GetTag(index),
        "GetTagName" => atlas.GetTagName(index),
        _ => atlas.CreateSprite(index, 1f, Matrix3x2.Identity),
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

    // The sprites that a view of 2,000 by 2,000 units around the origin keeps.
    private static uint[] Kept(params Sprite2D[] sprites)
    {
        using SpritePlanScratch scratch = new(new PlanningAllocator(), 1);
        return SpritePlanner.Cull(sprites, new Rect2D(-1_000f, -1_000f, 2_000f, 2_000f), 0, scratch).ToArray();
    }

    private SpriteAtlas Small() => new(_pages, _regions, _regionNames, _tags, _tagNames);

    private readonly record struct Unsearched(int Value) : IComparable<Unsearched>
    {
        public int CompareTo(Unsearched other) => Value.CompareTo(other.Value);
    }
}
