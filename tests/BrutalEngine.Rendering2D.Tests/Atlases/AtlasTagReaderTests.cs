using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Rendering2D.Atlases;
using BrutalEngine.Rendering2D.Atlases.Internal;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

/// <summary>The tags of a cooked atlas (docs/design/rendering2d.md, section 5).</summary>
public sealed class AtlasTagReaderTests
{
    private const int Regions = 300;
    private const int TagCount = 300;

    // One of 300 tags over 300 regions is changed, the first and then the last. The changes are an offset in the tag's
    // entry, a size and a value each; without a message the tag is read with them. The tag runs from region 7 to 260.
    [Theory]
    [InlineData(new uint[] { }, null)]
    [InlineData(new uint[] { 4, 2, 0 }, "nameLength 0, expected 1 to 255")]
    [InlineData(new uint[] { 0, 4, 0, 4, 2, 255 }, null)]
    [InlineData(new uint[] { 0, 4, 0, 4, 2, 256 }, "nameLength 256, expected 1 to 255")]
    [InlineData(new uint[] { 0, 4, 0, 4, 2, 65_535 }, "nameLength 65535, expected 1 to 255")]
    [InlineData(new uint[] { 0, 4, 1_393, 4, 2, 1 }, null)]
    [InlineData(new uint[] { 0, 4, 1_393, 4, 2, 2 }, "nameLength 2 from nameOffset 1393 ends at 1395, expected at most 1394, the StringBytes")]
    [InlineData(new uint[] { 0, 4, 0xFFFF_FFFF, 4, 2, 1 }, "nameLength 1 from nameOffset 4294967295 ends at 4294967296, expected at most 1394, the StringBytes")]
    [InlineData(new uint[] { 6, 1, 0 }, null)]
    [InlineData(new uint[] { 6, 1, 1 }, null)]
    [InlineData(new uint[] { 6, 1, 2 }, null)]
    [InlineData(new uint[] { 6, 1, 3 }, null)]
    [InlineData(new uint[] { 6, 1, 4 }, "direction 4, expected 0 to 3")]
    [InlineData(new uint[] { 6, 1, 255 }, "direction 255, expected 0 to 3")]
    [InlineData(new uint[] { 7, 1, 1 }, "reserved at 7 is 0x0001, expected 0")]
    [InlineData(new uint[] { 7, 1, 0x80 }, "reserved at 7 is 0x0080, expected 0")]
    [InlineData(new uint[] { 8, 2, 0 }, null)]
    [InlineData(new uint[] { 8, 2, 260 }, null)]
    [InlineData(new uint[] { 8, 2, 261 }, "from 261, expected at most 260, the tag's to")]
    [InlineData(new uint[] { 10, 2, 7 }, null)]
    [InlineData(new uint[] { 10, 2, 6 }, "from 7, expected at most 6, the tag's to")]
    [InlineData(new uint[] { 10, 2, 299 }, null)]
    [InlineData(new uint[] { 10, 2, 300 }, "to 300, expected below 300, the RegionCount")]
    [InlineData(new uint[] { 10, 2, 65_535 }, "to 65535, expected below 300, the RegionCount")]
    [InlineData(new uint[] { 8, 2, 299, 10, 2, 299 }, null)]
    [InlineData(new uint[] { 12, 2, 0 }, null)]
    [InlineData(new uint[] { 12, 2, 65_535 }, null)]
    [InlineData(new uint[] { 14, 2, 1 }, "reserved at 14 is 0x0001, expected 0")]
    [InlineData(new uint[] { 14, 2, 0x100 }, "reserved at 14 is 0x0100, expected 0")]

    // Two broken fields: neighbours in the order of the checks.
    [InlineData(new uint[] { 0, 4, 9_999, 4, 2, 0 }, "nameLength 0, expected 1 to 255")]
    [InlineData(new uint[] { 0, 4, 9_999, 6, 1, 4 }, "nameLength 5 from nameOffset 9999 ends at 10004, expected at most 1394, the StringBytes")]
    [InlineData(new uint[] { 6, 1, 4, 8, 2, 261 }, "direction 4, expected 0 to 3")]
    [InlineData(new uint[] { 8, 2, 301, 10, 2, 300 }, "from 301, expected at most 300, the tag's to")]
    [InlineData(new uint[] { 10, 2, 300, 7, 1, 1 }, "to 300, expected below 300, the RegionCount")]
    [InlineData(new uint[] { 7, 1, 1, 14, 2, 1 }, "reserved at 7 is 0x0001, expected 0")]
    public void Tags(uint[] changes, string? message)
    {
        foreach (int index in new[] { 0, TagCount - 1 })
        {
            byte[] payload = Payload();
            Break(payload, index, changes);

            Result<AtlasTags> read = Read(payload);

            Assert.Equal(message is null, read.IsSuccess);
            if (message is not null)
            {
                AssertFails($"tags[{index}].{message}", read);
                continue;
            }

            // Every tag, as a second reader has it.
            Assert.Equal(Enumerable.Range(0, TagCount).Select(i => TagAt(payload, i)), read.Value.Tags);
            Assert.Equal(Enumerable.Range(0, TagCount).Select(i => NameAt(payload, i)), read.Value.Names);
        }
    }

    // The rows above have as many tags as regions.
    [Theory]
    [InlineData(3, 1, 2, null)]
    [InlineData(1, 3, 1, "tags[0].to 1, expected below 1, the RegionCount")]
    public void To_IsBelowTheNumberOfRegions(int regions, int tags, int to, string? message)
    {
        Result<AtlasTags> read = Read(new AtlasPayloadBuilder
        {
            Regions = [.. Enumerable.Repeat(new PackedRegion("r"), regions)],
            Tags = [.. Enumerable.Repeat(new PackedTag("t", 0, (ushort)to), tags)],
        }.Build());

        if (message is null)
        {
            Assert.Equal(to, Assert.Single(read.Value.Tags).ToRegion);
        }
        else
        {
            AssertFails(message, read);
        }
    }

    [Fact]
    public void TwoBrokenTags_NameTheFirst()
    {
        byte[] payload = Payload();
        Break(payload, 298, [14, 2, 1]);
        Break(payload, 299, [4, 2, 0]);

        AssertFails("tags[298].reserved at 14 is 0x0001, expected 0", Read(payload));
    }

    // Names of their own or shared, overlapping, with U+0000 or cut inside a character; and an atlas without tags.
    [Fact]
    public void Names()
    {
        PackedRegion[] regions = [new("walk")];
        Assert.Equal(["walk", "walk", "a\0é"], Read(new AtlasPayloadBuilder { Regions = regions, Tags = [new("walk", 0, 0), new("walk", 0, 0), new("a\0é", 0, 0)] }.Build()).Value.Names);

        byte[] payload = new AtlasPayloadBuilder { Regions = regions, Tags = [new("aé", 0, 0)] }.Build();
        AtlasPayloadBuilder.Replace(payload, 120 + 4, 2, 2);
        AssertFails("tags[0].name, 2 bytes from 4 in the string table, expected valid UTF-8", Read(payload));
        AtlasPayloadBuilder.Replace(payload, 120, 4, 1);
        Assert.Equal(["al"], Read(payload).Value.Names);

        AtlasTags none = Read(new AtlasPayloadBuilder().Build()).Value;
        Assert.Empty(none.Tags);
        Assert.Empty(none.Names);
    }

    // The fields as the note's table has them.
    internal static SpriteTag TagAt(byte[] payload, int index)
    {
        byte[] entry = [.. payload.Skip(TagsOffset(payload) + (16 * index)).Take(16)];
        return new SpriteTag(
            entry[8] + (256 * entry[9]), entry[10] + (256 * entry[11]), (SpriteTagDirection)entry[6], entry[12] + (256 * entry[13]));
    }

    private static string NameAt(byte[] payload, int index)
    {
        int entry = TagsOffset(payload) + (16 * index);
        int strings = TagsOffset(payload) + (16 * AtlasRegionReaderTests.I32(payload, 12));
        return Encoding.UTF8.GetString(payload, strings + AtlasRegionReaderTests.I32(payload, entry), payload[entry + 4]);
    }

    private static int TagsOffset(byte[] payload) => 32 + (24 * AtlasRegionReaderTests.I32(payload, 4)) + (64 * AtlasRegionReaderTests.I32(payload, 8));

    // No two tags alike. The strings: 300 times one byte for the regions, whose names aren't read here, 1,094 for the tags.
    private static byte[] Payload() => new AtlasPayloadBuilder
    {
        Regions = [.. Enumerable.Repeat(new PackedRegion("r"), Regions)],
        Tags =
        [
            .. Enumerable.Range(0, TagCount).Select(i => i is 0 or TagCount - 1
                ? new PackedTag(i == 0 ? "first" : "final", 7, 260, 1, 515)
                : new PackedTag($"t{i}", (ushort)(i / 2), (ushort)i, (byte)(i % 4), (ushort)(i * 200))),
        ],
    }.Build();

    private static void Break(byte[] payload, int tag, uint[] changes)
    {
        for (int i = 0; i < changes.Length; i += 3)
        {
            AtlasPayloadBuilder.Replace(payload, TagsOffset(payload) + (16 * tag) + (int)changes[i], (int)changes[i + 1], changes[i + 2]);
        }
    }

    private static Result<AtlasTags> Read(byte[] payload) => AtlasTagReader.ReadAll(payload, AtlasHeader.Read(payload).Value);

    private static void AssertFails(string message, Result<AtlasTags> read)
    {
        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((ErrorKind.InvalidData, "atlas payload: " + message), (read.Error.Kind, read.Error.Message));
    }
}
