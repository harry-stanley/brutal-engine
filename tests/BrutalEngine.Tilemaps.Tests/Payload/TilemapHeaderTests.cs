using System;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests.Payload;

/// <summary>The fixed part of a cooked map (docs/design/tilemaps.md, section 7), and the reference writer.</summary>
public sealed class TilemapHeaderTests
{
    private const string Id = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";

    // The worked example's bytes up to 0x012f, copied from the note. After them all are zero up to 0x111f, and then come
    // the texts.
    private const string NoteExample =
        "01 00 00 00 00 00 00 05 10 00 10 00 00 00 00 00" +
        "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "00 00 00 00 01 00 00 00 01 00 00 00 00 00 00 00" +
        "00 00 00 00 00 00 00 00 00 00 00 00 0b 00 00 00" +
        "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "0f 8f ad 5b d9 cb 46 9f a1 65 70 86 77 28 95 0e" +
        "00 00 00 00 06 00 00 00 02 00 00 00 02 00 00 00" +
        "10 00 10 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "06 00 00 00 05 00 00 00 00 00 00 00 00 00 00 00" +
        "00 03 00 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "00 00 80 3f 00 00 80 3f 00 00 80 3f ff ff ff ff" +
        "00 00 00 00 00 00 00 00 02 00 00 00 02 00 00 00" +
        "00 00 00 00 01 00 00 00 00 00 00 00 00 00 00 00" +
        "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "00 00 00 00 01 00 01 02 00 00 00 00 00 00 00 00";

    [Fact]
    public void Builder_MakesTheNotesExample()
    {
        byte[] note = [.. Convert.FromHexString(NoteExample.Replace(" ", "", StringComparison.Ordinal)), .. new byte[0x1120 - 0x130], .. "groundfloor"u8];

        Assert.Equal(4_395, note.Length);
        Assert.Equal(note, new TilemapPayloadBuilder().Build());
    }

    // Records that the example doesn't have, from the note's tables by hand.
    [Theory]
    [InlineData("world", 0, "0100 0100 00 0000 05 0100 0010 0000 0000 44332211 0000c03f 000010c0 00000000")]
    [InlineData("world", 96, "00000000 09000000 0000000000000000")]
    [InlineData("world", 112, "a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d 14000000 05000000 00010000 10000000 1800 2000 0100 0200 fdffffff 04000000 00000000 02000000 00000000 01000000 09000000 01000000 0000000000000000")]
    [InlineData("world", 192, "07000000 0b000000 04000000 0a000000 01000000 00000000 02000000 00000000 01000000 00000000")]
    [InlineData("world", 232, "09000000 00000000 00000000 00000000 00000000 02000000 01000000 00000000 00000000 00000000")]
    [InlineData("world", 272, "0f000000 05000000 02 03 0000 00000000 02000000 00000000 00000000 00000000")]
    [InlineData("world", 304, "05000000 0100020003000100 06000000 0000000000000003")]
    [InlineData("world", 336, "08000000 fa000000")]
    [InlineData("world", 352, "19000000 04000000 00000000 00000000 00 19 3f 00 fbff 0000 0000c03f 000000c0 0000003f 0000803f 0000803e 44332211 00000000000000000000000000000000 00000000 00000000 00000000 00000000")]
    [InlineData("world", 512, "a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d 21000000 03000000 24000000 02000000 00ffffff 00020000 40010000 c8000000 ffffffff ff0088ff 0b000000 01000000")]
    [InlineData("world", 704, "05000000 00000000 00000000 00000000 00000000 03 01 0000 0000803f 00000040 00000000 00000000 0000003f 00000000 00000000 03000000 00000000 00000000")]
    [InlineData("world", 776, "00008040 000000c1")]
    [InlineData("world", 792, "00000000 01000000 00 00000000000000 01 000000000000000000000000000000")]
    [InlineData("world", 824, "01000000 01000000 01 00000000000000 feffffff 000000000000000000000000")]
    [InlineData("world", 856, "02000000 01000000 02 00000000000000 000000000000e03f 0000000000000000")]
    [InlineData("world", 888, "03000000 01000000 03 00000000000000 04000000 02000000 0000000000000000")]
    [InlineData("world", 920, "06000000 01000000 04 00000000000000 44332211 000000000000000000000000")]
    [InlineData("world", 952, "07000000 01000000 05 00000000000000 a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d")]
    [InlineData("world", 984, "08000000 01000000 06 00000000000000 ffffffff 000000000000000000000000")]
    [InlineData("world", 1_016, "09000000 01000000 07 00000000000000 ffffffff 02000000 0000000000000000")]
    [InlineData("world", 1_048, "0a000000 01000000 08 00000000000000 01000102 000000000000000000000000")]
    [InlineData("world", 1_176, "616263 64 c3a9 65666768 69 6c617661 6772617373")]
    [InlineData("level", 32, "a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d")]
    [InlineData("level", 272, "23000000 06000000 00000000 00000000 02 01 00 00 0000 0000")]
    [InlineData("level", 336, "00000000 02000000 00000000 00000000")]
    [InlineData("level", 4_464, "00000000 ffffffff 0000000000000000 02000102")]
    [InlineData("level", 16_800, "07000000 1b000000 04000000 1f000000 04000000 05 01 0000 00008041 00000000 0000c041 0000803f 00000000 01000102 00000000 00000000 01000000 02000000")]
    public void Builder_WritesTheNotesRecords(string name, int offset, string bytes)
    {
        string expected = bytes.Replace(" ", "", StringComparison.Ordinal);

        Assert.Equal(expected, Convert.ToHexStringLower(Payload(name).AsSpan(offset, expected.Length / 2)));
    }

    private static byte[] Payload(string name) => name switch
    {
        "example" => new TilemapPayloadBuilder().Build(),
        "empty map" => Empty().Build(),
        "world" => World().Build(),
        "level" => Level().Build(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such payload."),
    };

    private static TilemapPayloadBuilder Empty() => new()
    {
        TileWidth = 1,
        TileHeight = 1,
        BackgroundColor = 0xFFFF_FFFF,
        ParallaxOrigin = new(-0f, 0f),
        Tilesets = [],
        Layers = [],
    };

    // Every table but the chunks, which a world can't have.
    private static TilemapPayloadBuilder World() => new()
    {
        Flags = 1,
        TileWidth = 1,
        TileHeight = 4_096,
        BackgroundColor = 0x1122_3344,
        ParallaxOrigin = new(1.5f, -2.25f),
        Properties =
        [
            new("a", 0, true), new("b", 1, -2), new("c", 2, 0.5), new("d", 3, "é"), new("e", 4, 0x1122_3344u), new("f", 5, Id),
            new("g", 6, 0xFFFF_FFFFu), new("h", 7, (-1, 2)), new("i", 8, 0x0201_0001u),
        ],
        Tilesets =
        [
            new(Id, "walls", 256, 16)
            {
                TileWidth = 24, TileHeight = 32, Margin = 1, Spacing = 2, OffsetX = -3, OffsetY = 4,
                Properties = [new("a", 1, 7)],
                Tiles =
                [
                    new(7)
                    {
                        Class = "lava",
                        Properties = [new("b", 0, false)],
                        Frames = [(7, 100), (8, 250)],
                        Shapes = [new(5, 3) { Position = new(1f, 2f), Rotation = 0.5f, Points = [default, new(4f, -8f), new(8f, 0f)] }],
                    },
                    new(9) { Frames = [(9, 50)] },
                ],
                WangSets = [new("grass", 2, 3) { Tiles = [(5, [1, 0, 2, 0, 3, 0, 1, 0]), (6, [0, 0, 0, 0, 0, 0, 0, 3])] }],
            },
        ],
        Layers =
        [
            new("back")
            {
                Flags = 0x19, RenderLayer = 63, Order = -5, Offset = new(1.5f, -2f), Parallax = new(0.5f, 1f), Opacity = 0.25f, Tint = 0x1122_3344,
            },
            new("ents") { Kind = 2 },
        ],
        Levels =
        [
            new(Id, "one", "i1")
            {
                WorldX = -256, WorldY = 512, Width = 320, Height = 200, Depth = -1, BackgroundColor = 0xFF88_00FF, Properties = [new("c", 1, 3)],
            },
            new("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5e", "two", "i2"),
            new("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5f", "three", "i3"),
        ],
    };

    // The tables that a world doesn't have, and none that a level can't have.
    private static TilemapPayloadBuilder Level() => new()
    {
        TileWidth = 4_096,
        TileHeight = 1,
        ParallaxOrigin = new(float.MaxValue, float.MinValue),
        TilesetSource = Id,
        Tilesets = [],
        Layers =
        [
            new("ground")
            {
                Properties = [new("solid", 0, true)],
                Chunks = [new(-1, -1, [(31, 31, 0x0201_0001)]), new(0, -1, [(0, 0, 0x0201_0002)]), new(0, 0, [(3, 2, 0x0001_0001)])],
            },
            new("values") { Kind = 1, Flags = 3, Bounds = (0, 0, 8, 8), Chunks = [new(0, 0, [(7, 7, 65_535)])] },
            new("things")
            {
                Kind = 2,
                Objects =
                [
                    new(7, 5)
                    {
                        Name = "door", Class = "Door", Position = new(16f, 0f), Size = new(24f, 1f), Cell = 0x0201_0001,
                        Properties = [new("key", 3, "red"), new("open", 0, false)],
                    },
                    new(8, 4) { Points = [default, new(8f, -8f)] },
                ],
            },
        ],
    };
}
