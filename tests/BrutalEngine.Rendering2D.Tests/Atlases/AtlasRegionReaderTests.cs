using System;
using System.Linq;
using System.Numerics;
using System.Text;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Rendering2D.Atlases;
using BrutalEngine.Rendering2D.Atlases.Internal;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

/// <summary>The regions of a cooked atlas (docs/design/rendering2d.md, section 5).</summary>
public sealed class AtlasRegionReaderTests
{
    private const int Regions = 300;

    // In ascending order; the sizes let every limit of a region be its own.
    private static readonly (string Texture, uint Width, uint Height)[] _pages =
    [
        (PageId(1), 64, 48),
        (PageId(2), 200, 100),
        (PageId(3), 400, 300),
    ];

    [Theory]
    [InlineData("example")]
    [InlineData("kinds")]
    [InlineData("wide")]
    [InlineData("most")]
    public void ValidRegions_AreRead(string atlas)
    {
        AtlasPayloadBuilder builder = atlas switch
        {
            "example" => new(),
            "kinds" => Kinds(),
            "wide" => Wide(),
            _ => Most(),
        };

        byte[] payload = builder.Build();

        AtlasRegions read = Read(payload).Value;

        Assert.Equal(builder.Regions.Select(region => region.Name), read.Names);
        Assert.Equal(Enumerable.Range(0, builder.Regions.Count).Select(i => RegionAt(payload, i)), read.Regions);
        if (atlas == "example")
        {
            // From the note, by hand.
            Assert.Equal(
                new SpriteRegion
                {
                    Key = new SpriteRegionKey(0x1B3B_5C59),
                    Member = AssetId.Parse("3e2a91c4-7b0d-4f52-8a61-b093d417e825"),
                    Texels = new TexelRect(2, 1, 12, 14),
                    Uv = new Rect2D(0.125f, 0.0625f, 0.75f, 0.875f),
                    OffsetX = 2,
                    OffsetY = 1,
                    SourceWidth = 16,
                    SourceHeight = 16,
                    Pivot = new Vector2(8f, 16f),
                },
                Assert.Single(read.Regions));
        }
    }

    // One of 300 regions is changed, the first and then the last: a frame of 40 x 50 texels at (20, 30) on a page of
    // 200 x 100, at (3, 4) in a source of 300 x 400, its slice 10 x 20 at (5, 6). The changes are an offset in the region's
    // entry, a size and a value each; without a message the region is read with them.
    [Theory]
    [InlineData(new uint[] { 9, 1, 3 }, "kind 3, expected 0 to 2")]
    [InlineData(new uint[] { 9, 1, 255 }, "kind 255, expected 0 to 2")]
    [InlineData(new uint[] { 10, 2, 2 }, null)]
    [InlineData(new uint[] { 10, 2, 3 }, "page 3, expected below 3, the PageCount")]
    [InlineData(new uint[] { 10, 2, 257 }, "page 257, expected below 3, the PageCount")]
    [InlineData(new uint[] { 12, 2, 160 }, null)]
    [InlineData(new uint[] { 12, 2, 161 }, "width 40 from x 161 ends at 201, expected at most 200, the width of its page")]
    [InlineData(new uint[] { 12, 2, 65_535 }, "width 40 from x 65535 ends at 65575, expected at most 200, the width of its page")]
    [InlineData(new uint[] { 16, 2, 0 }, null)]
    [InlineData(new uint[] { 16, 2, 180 }, null)]
    [InlineData(new uint[] { 16, 2, 181 }, "width 181 from x 20 ends at 201, expected at most 200, the width of its page")]
    [InlineData(new uint[] { 12, 2, 201, 16, 2, 0 }, "width 0 from x 201 ends at 201, expected at most 200, the width of its page")]
    [InlineData(new uint[] { 14, 2, 50 }, null)]
    [InlineData(new uint[] { 14, 2, 51 }, "height 50 from y 51 ends at 101, expected at most 100, the height of its page")]
    [InlineData(new uint[] { 18, 2, 0 }, null)]
    [InlineData(new uint[] { 18, 2, 70 }, null)]
    [InlineData(new uint[] { 18, 2, 71 }, "height 71 from y 30 ends at 101, expected at most 100, the height of its page")]
    [InlineData(new uint[] { 24, 2, 0 }, "sourceWidth 0, expected 1 to 16384")]
    [InlineData(new uint[] { 24, 2, 16_384 }, null)]
    [InlineData(new uint[] { 24, 2, 16_385 }, "sourceWidth 16385, expected 1 to 16384")]
    [InlineData(new uint[] { 26, 2, 0 }, "sourceHeight 0, expected 1 to 16384")]
    [InlineData(new uint[] { 26, 2, 16_384 }, null)]
    [InlineData(new uint[] { 26, 2, 16_385 }, "sourceHeight 16385, expected 1 to 16384")]
    [InlineData(new uint[] { 24, 2, 43 }, null)]
    [InlineData(new uint[] { 24, 2, 42 }, "width 40 from offsetX 3 ends at 43, expected at most 42, the sourceWidth")]
    [InlineData(new uint[] { 20, 2, 260 }, null)]
    [InlineData(new uint[] { 20, 2, 261 }, "width 40 from offsetX 261 ends at 301, expected at most 300, the sourceWidth")]
    [InlineData(new uint[] { 16, 2, 0, 20, 2, 300 }, null)]
    [InlineData(new uint[] { 16, 2, 0, 20, 2, 301 }, "width 0 from offsetX 301 ends at 301, expected at most 300, the sourceWidth")]
    [InlineData(new uint[] { 26, 2, 54 }, null)]
    [InlineData(new uint[] { 26, 2, 53 }, "height 50 from offsetY 4 ends at 54, expected at most 53, the sourceHeight")]
    [InlineData(new uint[] { 22, 2, 350 }, null)]
    [InlineData(new uint[] { 22, 2, 351 }, "height 50 from offsetY 351 ends at 401, expected at most 400, the sourceHeight")]
    [InlineData(new uint[] { 28, 4, 0x7F7F_FFFF }, null)]
    [InlineData(new uint[] { 28, 4, 0x7F80_0000 }, "pivotX Infinity, expected a finite number")]
    [InlineData(new uint[] { 28, 4, 0xFF80_0000 }, "pivotX -Infinity, expected a finite number")]
    [InlineData(new uint[] { 28, 4, 0x7FC0_0000 }, "pivotX NaN, expected a finite number")]
    [InlineData(new uint[] { 32, 4, 0xFF7F_FFFF }, null)]
    [InlineData(new uint[] { 32, 4, 0x7F80_0000 }, "pivotY Infinity, expected a finite number")]
    [InlineData(new uint[] { 32, 4, 0xFFC0_0000 }, "pivotY NaN, expected a finite number")]
    [InlineData(new uint[] { 36, 4, 0, 40, 4, 0 }, null)]
    [InlineData(new uint[] { 36, 4, 1, 40, 4, 0 }, "sliceWidth 0, expected at least 1, or 0 in all four fields of the slice")]
    [InlineData(new uint[] { 36, 4, 0x1_0000, 40, 4, 0 }, "sliceWidth 0, expected at least 1, or 0 in all four fields of the slice")]
    [InlineData(new uint[] { 36, 4, 0, 40, 4, 1 }, "sliceHeight 0, expected at least 1, or 0 in all four fields of the slice")]
    [InlineData(new uint[] { 36, 4, 0, 40, 4, 0x1_0000 }, "sliceWidth 0, expected at least 1, or 0 in all four fields of the slice")]
    [InlineData(new uint[] { 36, 4, 0, 40, 4, 0x1_0001 }, null)]
    [InlineData(new uint[] { 40, 2, 0 }, "sliceWidth 0, expected at least 1, or 0 in all four fields of the slice")]
    [InlineData(new uint[] { 42, 2, 0 }, "sliceHeight 0, expected at least 1, or 0 in all four fields of the slice")]
    [InlineData(new uint[] { 36, 2, 290 }, null)]
    [InlineData(new uint[] { 36, 2, 291 }, "sliceWidth 10 from sliceX 291 ends at 301, expected at most 300, the sourceWidth")]
    [InlineData(new uint[] { 40, 2, 295 }, null)]
    [InlineData(new uint[] { 40, 2, 296 }, "sliceWidth 296 from sliceX 5 ends at 301, expected at most 300, the sourceWidth")]
    [InlineData(new uint[] { 38, 2, 380 }, null)]
    [InlineData(new uint[] { 38, 2, 381 }, "sliceHeight 20 from sliceY 381 ends at 401, expected at most 400, the sourceHeight")]
    [InlineData(new uint[] { 42, 2, 394 }, null)]
    [InlineData(new uint[] { 42, 2, 395 }, "sliceHeight 395 from sliceY 6 ends at 401, expected at most 400, the sourceHeight")]
    [InlineData(new uint[] { 44, 4, 0 }, "durationMs 0, expected 1 to 2147483647 for a frame")]
    [InlineData(new uint[] { 44, 4, 1 }, null)]
    [InlineData(new uint[] { 44, 4, 0x7FFF_FFFF }, null)]
    [InlineData(new uint[] { 44, 4, 0x8000_0000 }, "durationMs 2147483648, expected 1 to 2147483647 for a frame")]
    [InlineData(new uint[] { 44, 4, 0xFFFF_FFFF }, "durationMs 4294967295, expected 1 to 2147483647 for a frame")]
    [InlineData(new uint[] { 48, 1, 1 }, "memberId 01000000-0000-0000-0000-000000000000, expected none for kind 1, which isn't a member")]
    [InlineData(new uint[] { 63, 1, 1 }, "memberId 00000000-0000-0000-0000-000000000001, expected none for kind 1, which isn't a member")]

    // Another kind, with and without what goes with it.
    [InlineData(new uint[] { 9, 1, 0, 44, 4, 0, 48, 1, 1 }, null)]
    [InlineData(new uint[] { 9, 1, 0, 44, 4, 0, 63, 1, 1 }, null)]
    [InlineData(new uint[] { 9, 1, 0, 44, 4, 0 }, "memberId is none, expected the member's asset id")]
    [InlineData(new uint[] { 9, 1, 0, 44, 4, 1, 48, 1, 1 }, "durationMs 1, expected 0 for kind 0, which isn't a frame")]
    [InlineData(new uint[] { 9, 1, 2, 44, 4, 0 }, null)]
    [InlineData(new uint[] { 9, 1, 2, 44, 4, 1 }, "durationMs 1, expected 0 for kind 2, which isn't a frame")]
    [InlineData(new uint[] { 9, 1, 2, 44, 4, 0x8000_0000 }, "durationMs 2147483648, expected 0 for kind 2, which isn't a frame")]
    [InlineData(new uint[] { 9, 1, 2, 44, 4, 0, 55, 1, 1 }, "memberId 00000000-0000-0001-0000-000000000000, expected none for kind 2, which isn't a member")]
    public void BrokenField_NamesIt(uint[] changes, string? message)
    {
        foreach (int index in new[] { 0, Regions - 1 })
        {
            byte[] payload = Many().Build();
            Break(payload, index, changes);

            Result<AtlasRegions> read = Read(payload);

            Assert.True(read.IsSuccess == (message is null), read.ToString());
            if (message is null)
            {
                Assert.Equal(Enumerable.Range(0, Regions).Select(i => RegionAt(payload, i)), read.Value.Regions);
            }
            else
            {
                AssertFails($"regions[{index}].{message}", read);
            }
        }
    }

    // Region 0 is "r0", whose key is 0x0d53ff3f. Each change is a region, and an offset, a size and a value in its entry.
    [Theory]
    [InlineData(new uint[] { 0, 9, 1, 3, 0, 10, 2, 3 }, "regions[0].kind 3, expected 0 to 2")]
    [InlineData(new uint[] { 0, 10, 2, 3, 0, 24, 2, 0 }, "regions[0].page 3, expected below 3, the PageCount")]
    [InlineData(new uint[] { 0, 12, 2, 161, 0, 14, 2, 51 }, "regions[0].width 40 from x 161 ends at 201, expected at most 200, the width of its page")]
    [InlineData(new uint[] { 0, 14, 2, 51, 0, 24, 2, 0 }, "regions[0].height 50 from y 51 ends at 101, expected at most 100, the height of its page")]
    [InlineData(new uint[] { 0, 24, 2, 0, 0, 26, 2, 0 }, "regions[0].sourceWidth 0, expected 1 to 16384")]
    [InlineData(new uint[] { 0, 26, 2, 0, 0, 20, 2, 261 }, "regions[0].sourceHeight 0, expected 1 to 16384")]
    [InlineData(new uint[] { 0, 20, 2, 261, 0, 22, 2, 351 }, "regions[0].width 40 from offsetX 261 ends at 301, expected at most 300, the sourceWidth")]
    [InlineData(new uint[] { 0, 22, 2, 351, 0, 28, 4, 0x7FC0_0000 }, "regions[0].height 50 from offsetY 351 ends at 401, expected at most 400, the sourceHeight")]
    [InlineData(new uint[] { 0, 28, 4, 0x7FC0_0000, 0, 32, 4, 0x7F80_0000 }, "regions[0].pivotX NaN, expected a finite number")]
    [InlineData(new uint[] { 0, 32, 4, 0x7F80_0000, 0, 40, 2, 0 }, "regions[0].pivotY Infinity, expected a finite number")]
    [InlineData(new uint[] { 0, 42, 2, 0, 0, 36, 2, 291 }, "regions[0].sliceHeight 0, expected at least 1, or 0 in all four fields of the slice")]
    [InlineData(new uint[] { 0, 36, 2, 291, 0, 38, 2, 381 }, "regions[0].sliceWidth 10 from sliceX 291 ends at 301, expected at most 300, the sourceWidth")]
    [InlineData(new uint[] { 0, 38, 2, 381, 0, 44, 4, 0 }, "regions[0].sliceHeight 20 from sliceY 381 ends at 401, expected at most 400, the sourceHeight")]
    [InlineData(new uint[] { 0, 44, 4, 0, 0, 8, 1, 0 }, "regions[0].durationMs 0, expected 1 to 2147483647 for a frame")]
    [InlineData(new uint[] { 0, 8, 1, 0, 0, 0, 4, 1 }, "regions[0].nameLength 0, expected 1 to 255")]
    [InlineData(new uint[] { 0, 0, 4, 1, 0, 63, 1, 1 }, "regions[0].key 0x00000001, expected 0x0d53ff3f, the hash of its name 'r0'")]

    // In two regions: the first one's last check comes before the second one's first; and every region's before a shared
    // name, which region 1 has here with region 0.
    [InlineData(new uint[] { 298, 48, 4, 0, 298, 52, 4, 0, 298, 56, 4, 0, 298, 60, 4, 0, 299, 9, 1, 3 }, "regions[298].memberId is none, expected the member's asset id")]
    [InlineData(new uint[] { 1, 0, 4, 0x0d53_ff3f, 1, 4, 4, 0, 1, 8, 1, 2 }, "regions[1].name 'r0' is also regions[0]'s, expected another")]
    [InlineData(new uint[] { 1, 0, 4, 0x0d53_ff3f, 1, 4, 4, 0, 1, 8, 1, 2, 299, 63, 1, 1 }, "regions[299].memberId 00000000-0000-0000-0000-000000000001, expected none for kind 1, which isn't a member")]
    public void FirstFailure_Counts(uint[] changes, string message)
    {
        byte[] payload = Many().Build();
        for (int i = 0; i < changes.Length; i += 4)
        {
            Break(payload, (int)changes[i], changes[(i + 1)..(i + 4)]);
        }

        AssertFails(message, Read(payload));
    }

    // One region over the given string table; without a message it has the given name.
    [Theory]
    [InlineData("61", 0u, 1, "a", null)]
    [InlineData("78786865726f", 2u, 4, "hero", null)]
    [InlineData("78786865726f", 2u, 5, "", "nameLength 5 from nameOffset 2 ends at 7, expected at most 6, the StringBytes")]
    [InlineData("78786865726f", 6u, 1, "", "nameLength 1 from nameOffset 6 ends at 7, expected at most 6, the StringBytes")]
    [InlineData("78786865726f", 0u, 0, "", "nameLength 0, expected 1 to 255")]
    [InlineData("78786865726f", 7u, 0, "", "nameLength 0, expected 1 to 255")]
    [InlineData("78786865726f", 0x1_0000u, 4, "", "nameLength 4 from nameOffset 65536 ends at 65540, expected at most 6, the StringBytes")]
    [InlineData("78786865726f", 0xFFFF_FFFFu, 1, "", "nameLength 1 from nameOffset 4294967295 ends at 4294967296, expected at most 6, the StringBytes")]
    [InlineData("78786865726f", 0xFFFF_FFFFu, 5, "", "nameLength 5 from nameOffset 4294967295 ends at 4294967300, expected at most 6, the StringBytes")]
    [InlineData("", 0u, 1, "", "nameLength 1 from nameOffset 0 ends at 1, expected at most 0, the StringBytes")]
    [InlineData("61c3a962", 1u, 2, "é", null)]
    [InlineData("61c3a962", 0u, 2, "", "name, 2 bytes from 0 in the string table, expected valid UTF-8")]
    [InlineData("61c3a962", 2u, 2, "", "name, 2 bytes from 2 in the string table, expected valid UTF-8")]
    [InlineData("61c3a962", 1u, 3, "éb", null)]
    [InlineData("f09f9880", 0u, 4, "\U0001F600", null)]
    [InlineData("f09f9880", 0u, 3, "", "name, 3 bytes from 0 in the string table, expected valid UTF-8")]
    [InlineData("eda080", 0u, 3, "", "name, 3 bytes from 0 in the string table, expected valid UTF-8")]
    [InlineData("c080", 0u, 2, "", "name, 2 bytes from 0 in the string table, expected valid UTF-8")]
    [InlineData("efbbbf61", 0u, 4, "\uFEFFa", null)]
    [InlineData("610062", 0u, 3, "a\0b", null)]
    [InlineData("ff6100", 1u, 1, "a", null)]
    public void Names(string strings, uint offset, int length, string name, string? message)
    {
        byte[] bytes = Convert.FromHexString(strings);
        byte[] payload = [.. new AtlasPayloadBuilder().Build()[..120], .. bytes];
        AtlasPayloadBuilder.Replace(payload, 16, 4, (uint)bytes.Length);
        Break(payload, 0, [0, 4, Fnv(Encoding.UTF8.GetBytes(name)), 4, 4, offset, 8, 1, (uint)length]);

        Result<AtlasRegions> read = Read(payload);

        if (message is null)
        {
            Assert.Equal([name], read.Value.Names);
        }
        else
        {
            AssertFails("regions[0]." + message, read);
        }
    }

    // The longest name; names that overlap, and three bytes that no name uses.
    [Fact]
    public void LongAndOverlappingNames_AreRead()
    {
        string longest = string.Concat(Enumerable.Repeat("é", 127)) + "z";
        PackedRegion[] regions = [new("hero"), new("ero"), new(longest)];
        byte[] payload = new AtlasPayloadBuilder { Regions = [.. regions.Select(region => region with { Kind = 2 })] }.Build();
        Break(payload, 1, [4, 4, 1]);

        Assert.Equal(["hero", "ero", longest], Read(payload).Value.Names);
        Assert.Equal(255, payload[56 + 128 + 8]);
    }

    // Each bit of the key counts.
    [Fact]
    public void Key_HasToBeTheNamesHash()
    {
        byte[] payload = Many().Build();
        foreach (int index in new[] { 0, Regions - 1 })
        {
            uint key = (uint)I32(payload, 32 + (24 * 3) + (64 * index));
            for (int bit = 0; bit < 32; bit++)
            {
                Break(payload, index, [0, 4, key ^ (1u << bit)]);
                AssertFails($"regions[{index}].key 0x{key ^ (1u << bit):x8}, expected 0x{key:x8}, the hash of its name 'r{index}'", Read(payload));
            }

            Break(payload, index, [0, 4, key]);
        }
    }

    // The names, and a member's number each, or 0 for a frame. "costarring" and "liquid" have one hash, 0x5e4daa9d.
    [Theory]
    [InlineData("hero,Hero", "1,2", null)]
    [InlineData("a,b,c", "0,0,0", null)]
    [InlineData("hero,hero", "1,2", "regions[1].name 'hero' is also regions[0]'s, expected another")]
    [InlineData("hero,coin,hero", "1,0,2", "regions[2].name 'hero' is also regions[0]'s, expected another")]
    [InlineData("a,b,a,a", "0,0,0,0", "regions[2].name 'a' is also regions[0]'s, expected another")]
    [InlineData("a,b,b,a", "0,0,0,0", "regions[2].name 'b' is also regions[1]'s, expected another")]
    [InlineData("b,a,a,b", "0,0,0,0", "regions[2].name 'a' is also regions[1]'s, expected another")]
    [InlineData("costarring,coin,liquid", "1,2,3", "regions[2].key 0x5e4daa9d of 'liquid' is also regions[0]'s, of 'costarring', expected another")]
    [InlineData("liquid,costarring,liquid", "1,2,3", "regions[1].key 0x5e4daa9d of 'costarring' is also regions[0]'s, of 'liquid', expected another")]
    [InlineData("coin,costarring,liquid,coin", "0,0,0,0", "regions[2].key 0x5e4daa9d of 'liquid' is also regions[1]'s, of 'costarring', expected another")]
    [InlineData("coin,costarring,coin,liquid", "0,0,0,0", "regions[2].name 'coin' is also regions[0]'s, expected another")]
    [InlineData("TreasuRe_cHeSt_OpeNed,tREasuRe_chest_OpeNeD", "0,0", "regions[1].key 0xa5d175a2 of 'tREasuRe_chest_OpeNeD' is also regions[0]'s, of 'TreasuRe_cHeSt_OpeNed', expected another")]
    [InlineData("a,b", "7,7", "regions[1].memberId 00000007-0000-4000-8000-000000000000 is also regions[0]'s, expected another")]
    [InlineData("a,b,c,d,e", "0,7,0,8,7", "regions[4].memberId 00000007-0000-4000-8000-000000000000 is also regions[1]'s, expected another")]
    [InlineData("a,b,c,d", "7,8,8,7", "regions[2].memberId 00000008-0000-4000-8000-000000000000 is also regions[1]'s, expected another")]
    [InlineData("a,b,c,d", "8,7,7,8", "regions[2].memberId 00000007-0000-4000-8000-000000000000 is also regions[1]'s, expected another")]
    [InlineData("a,b,c,a", "7,7,8,9", "regions[3].name 'a' is also regions[0]'s, expected another")]
    [InlineData("a,costarring,b,liquid", "7,8,7,9", "regions[3].key 0x5e4daa9d of 'liquid' is also regions[1]'s, of 'costarring', expected another")]
    public void SharedValues_AreRefused(string names, string members, string? message)
    {
        int[] ids = [.. members.Split(',').Select(member => member[0] - '0')];
        Result<AtlasRegions> read = Read(new AtlasPayloadBuilder
        {
            Regions = [.. names.Split(',').Zip(ids, (name, id) => id == 0 ? new PackedRegion(name) { Kind = 1, DurationMs = 1 } : new PackedRegion(name) { Member = MemberId(id) })],
        }.Build());

        if (message is null)
        {
            Assert.Equal(names.Split(','), read.Value.Names);
        }
        else
        {
            AssertFails(message, read);
        }
    }

    // A line break and 100 characters behind each name: what is shown is one line, and its first 64 characters.
    [Fact]
    public void CraftedNames_AreShownEscapedAndCut()
    {
        string tail = "\n" + new string('x', 100);
        string costarring = $"'costarring\\u000A{new string('x', 53)}...'";
        string liquid = $"'liquid\\u000A{new string('x', 57)}...'";

        AssertFails($"regions[1].name {liquid} is also regions[0]'s, expected another", Read(Slices("liquid" + tail, "liquid" + tail)));
        AssertFails($"regions[1].key 0xad9f2bc5 of {liquid} is also regions[0]'s, of {costarring}, expected another", Read(Slices("costarring" + tail, "liquid" + tail)));
        byte[] payload = Slices("liquid" + tail);
        Break(payload, 0, [0, 4, 0]);
        AssertFails($"regions[0].key 0x00000000, expected 0xad9f2bc5, the hash of its name {liquid}", Read(payload));

        static byte[] Slices(params string[] names) => new AtlasPayloadBuilder { Regions = [.. names.Select(name => new PackedRegion(name) { Kind = 2 })] }.Build();
    }

    // The region as the note's table has it, read without the code under test.
    private static SpriteRegion RegionAt(byte[] payload, int index)
    {
        int entry = 32 + (24 * I32(payload, 4)) + (64 * index);
        int page = U16(payload, entry + 10);
        (double width, double height) = (I32(payload, 48 + (24 * page)), I32(payload, 52 + (24 * page)));
        TexelRect texels = Rect(entry + 12);
        return new SpriteRegion
        {
            Key = new SpriteRegionKey((uint)I32(payload, entry)),
            Kind = (SpriteRegionKind)payload[entry + 9],
            Member = AssetId.ReadBytes(payload.AsSpan(entry + 48)),
            Page = page,
            Texels = texels,
            Uv = new Rect2D((float)(texels.X / width), (float)(texels.Y / height), (float)(texels.Width / width), (float)(texels.Height / height)),
            OffsetX = U16(payload, entry + 20),
            OffsetY = U16(payload, entry + 22),
            SourceWidth = U16(payload, entry + 24),
            SourceHeight = U16(payload, entry + 26),
            Pivot = new Vector2(BitConverter.Int32BitsToSingle(I32(payload, entry + 28)), BitConverter.Int32BitsToSingle(I32(payload, entry + 32))),
            NineSlice = Rect(entry + 36),
            DurationMs = I32(payload, entry + 44),
        };

        TexelRect Rect(int offset) => new(U16(payload, offset), U16(payload, offset + 2), U16(payload, offset + 4), U16(payload, offset + 6));
    }

    private static int I32(byte[] payload, int offset) => U16(payload, offset) | (U16(payload, offset + 2) << 16);

    private static int U16(byte[] payload, int offset) => payload[offset] | (payload[offset + 1] << 8);

    private static uint Fnv(byte[] bytes) => bytes.Aggregate(0x811C_9DC5u, (hash, value) => unchecked((hash ^ value) * 0x0100_0193u));

    private static string PageId(int number) => $"00000000-0000-4000-9000-{number:x12}";

    private static string MemberId(int number) => $"{number:x8}-0000-4000-8000-000000000000";

    // Every kind, empty regions at the ends of their pages, slices of every kind, and pivots at the ends of their range.
    private static AtlasPayloadBuilder Kinds() => new()
    {
        Pages = _pages,
        Regions =
        [
            new("frame 1") { Kind = 1, DurationMs = 1, Texels = (0, 0, 64, 48), Source = (64, 48), Slice = (0, 0, 64, 48) },
            new("frame 2") { Kind = 1, DurationMs = int.MaxValue, Page = 1, Texels = (199, 99, 1, 1), Pivot = new Vector2(float.MaxValue, float.MinValue) },
            new("frame 3") { Kind = 1, DurationMs = 100, Page = 1, Texels = (200, 100, 0, 0), Offset = (1, 1) },
            new("slice 1") { Kind = 2, Page = 2, Texels = (400, 7, 0, 9), Offset = (30, 0), Source = (30, 9), Pivot = new Vector2(-1.5f, 2.25f) },
            new("slice 2") { Kind = 2, Page = 2, Texels = (3, 300, 11, 0), Offset = (0, 9), Source = (11, 9), Slice = (10, 8, 1, 1) },
            new("ünï/cödé") { Page = 2, Texels = (17, 19, 23, 29), Offset = (2, 3), Source = (31, 37), Slice = (4, 5, 6, 7), Member = MemberId(1) },
            new("a\0b") { Member = MemberId(2) },
        ],
        Tags = [new("a", 0, 0, 0), new("a", 0, 1, 1, 1), new("b", 1, 2, 2, 300), new("frame 1", 2, 6, 3, 65_535)],
    };

    // Every field of the geometry above 255, no two alike, on the largest page.
    private static AtlasPayloadBuilder Wide() => new()
    {
        Pages = [(PageId(1), 16_384, 16_383)],
        Regions =
        [
            new(new string('n', 255))
            {
                Kind = 1,
                Texels = (301, 402, 8_003, 9_004),
                Offset = (505, 606),
                Source = (16_384, 16_381),
                Pivot = new Vector2(12_345.5f, -6_789.25f),
                Slice = (707, 808, 10_009, 11_010),
                DurationMs = 70_000,
            },
        ],
    };

    // The most regions; every second one is a member.
    private static AtlasPayloadBuilder Most() => new()
    {
        Regions =
        [
            .. Enumerable.Range(0, 65_535).Select(i => i % 2 == 0
                ? new PackedRegion($"r{i}") { Member = MemberId(65_535 - i) }
                : new PackedRegion($"r{i}") { Kind = 1, DurationMs = (uint)i }),
        ],
    };

    // Regions of both other kinds between the two frames whose fields the rows change.
    private static AtlasPayloadBuilder Many() => new()
    {
        Pages = _pages,
        Regions =
        [
            .. Enumerable.Range(0, Regions).Select(i => i is 0 or Regions - 1
                ? new PackedRegion($"r{i}")
                {
                    Kind = 1,
                    Page = 1,
                    Texels = (20, 30, 40, 50),
                    Offset = (3, 4),
                    Source = (300, 400),
                    Pivot = new Vector2(1.5f, 2.5f),
                    Slice = (5, 6, 10, 20),
                    DurationMs = 250,
                }
                : new PackedRegion($"r{i}") { Kind = (byte)(i % 2 * 2), Page = (ushort)(i % 3), Member = i % 2 == 0 ? MemberId(i) : AtlasPayloadBuilder.NoId }),
        ],
    };

    // The changes are an offset in the region's entry, a size and a value each.
    private static void Break(byte[] payload, int region, uint[] changes)
    {
        int entry = 32 + (24 * I32(payload, 4)) + (64 * region);
        for (int i = 0; i < changes.Length; i += 3)
        {
            AtlasPayloadBuilder.Replace(payload, entry + (int)changes[i], (int)changes[i + 1], changes[i + 2]);
        }
    }

    private static Result<AtlasRegions> Read(byte[] payload)
    {
        AtlasHeader header = AtlasHeader.Read(payload).Value;
        AssetId[] textures = [.. Enumerable.Range(0, header.PageCount).Select(i => AssetId.ReadBytes(payload.AsSpan(32 + (24 * i)))).Order()];
        return AtlasRegionReader.ReadAll(payload, header, AtlasPage.ReadAll(payload, header, textures).Value);
    }

    private static void AssertFails(string message, Result<AtlasRegions> read)
    {
        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((ErrorKind.InvalidData, "atlas payload: " + message), (read.Error.Kind, read.Error.Message));
    }
}
