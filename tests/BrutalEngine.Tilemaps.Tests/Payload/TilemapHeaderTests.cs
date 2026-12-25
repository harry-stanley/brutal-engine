using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Tilemaps.Payload;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Tilemaps.Tests.Payload;

/// <summary>The fixed part of a cooked map (docs/design/tilemaps.md, section 7), and the reference writer.</summary>
public sealed class TilemapHeaderTests
{
    private const string Id = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";
    private const ulong Seed = 0x5EED_1017;
    private const ErrorKind Invalid = ErrorKind.InvalidData;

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

    private static readonly string[] _payloads = ["example", "empty map", "world", "level", "many properties"];

    // The note's tables in order: the count's name, its highest value and the size of a record.
    private static readonly (string Field, uint Max, int Size)[] _tables =
    [
        ("Tilesets", 256, 80), ("TileInfos", 1_048_576, 40), ("WangSets", 4_096, 32), ("WangTiles", 1_048_576, 12),
        ("Frames", 1_048_576, 8), ("Layers", 4_096, 80), ("Chunks", 262_144, 4_112), ("Levels", 4_096, 64),
        ("Objects", 2_097_152, 64), ("Points", 16_777_216, 8), ("Properties", 4_194_304, 32), ("StringBytes", 67_108_864, 1),
    ];

    // The checks in their order, from 1 on: the error's kind and what its message starts with.
    private static readonly (ErrorKind Kind, string Field)[] _checks =
    [
        default,
        (Invalid, "length"),
        (Invalid, "Version"), (ErrorKind.Unsupported, "Version"),
        (Invalid, "Flags"),
        (ErrorKind.Unsupported, "Orientation"), (Invalid, "Orientation"),
        (Invalid, "StaggerAxis"), (Invalid, "StaggerIndex"), (Invalid, "ChunkShift"), (Invalid, "TileWidth"), (Invalid, "TileHeight"),
        (Invalid, "HexSideLength"), (Invalid, "Reserved at 14"),
        (Invalid, "ParallaxOriginX"), (Invalid, "ParallaxOriginY"), (Invalid, "Reserved at 28"), (Invalid, "Reserved at 104"),
        .. _tables.Select(table => (Invalid, table.Field)),
        (Invalid, "Chunks"), (Invalid, "TilesetSource"), (Invalid, "Tilesets"), (Invalid, "Levels"),
        (Invalid, "length"),
        (Invalid, "MapPropertyFirst"), (Invalid, "MapPropertyFirst"),
    ];

    /// <summary>A header's twelve counts and offsets, and the payload's length, all by hand.</summary>
    public static TheoryData<string, int[], int[], int> Tables => new()
    {
        { "example", [1, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 11], [112, 192, 192, 192, 192, 192, 272, 4_384, 4_384, 4_384, 4_384, 4_384], 4_395 },
        { "empty map", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [112, 112, 112, 112, 112, 112, 112, 112, 112, 112, 112, 112], 112 },
        { "world", [1, 2, 1, 2, 3, 2, 0, 3, 1, 3, 12, 50], [112, 192, 272, 304, 328, 352, 512, 512, 704, 768, 792, 1_176], 1_226 },
        { "level", [0, 0, 0, 0, 0, 3, 4, 0, 2, 2, 3, 41], [112, 112, 112, 112, 112, 112, 352, 16_800, 16_800, 16_928, 16_944, 17_040], 17_081 },
        {
            "many properties", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 140_000, 0],
            [112, 112, 112, 112, 112, 112, 112, 112, 112, 112, 112, 4_480_112], 4_480_112
        },
    };

    /// <summary>Each count one over its range, and as large as its field.</summary>
    public static TheoryData<string, uint[], ErrorKind, string> BrokenCounts
    {
        get
        {
            TheoryData<string, uint[], ErrorKind, string> rows = [];
            for (uint i = 0; i < 12; i++)
            {
                (string name, uint max, _) = _tables[i];
                rows.Add("example", [48 + (4 * i), 4, max + 1], Invalid, $"{name} {max + 1}, expected 0 to {max}");
                rows.Add("example", [48 + (4 * i), 4, uint.MaxValue], Invalid, $"{name} 4294967295, expected 0 to {max}");
            }

            return rows;
        }
    }

    /// <summary>A payload, its length, a value for each count or null to keep them, and the message.</summary>
    public static TheoryData<string, int, uint[]?, string> WrongLengths
    {
        get
        {
            TheoryData<string, int, uint[]?, string> rows = new()
            {
                { "example", 112, null, "length 112, expected 4395 for the header's counts" },
                { "example", 4_394, null, "length 4394, expected 4395 for the header's counts" },
                { "example", 4_396, null, "length 4396, expected 4395 for the header's counts" },
                { "empty map", 113, null, "length 113, expected 112 for the header's counts" },
                { "empty map", 112, [.. _tables.Select(_ => uint.MaxValue)], "Tilesets 4294967295, expected 0 to 256" },

                // The most that a map without levels and a world without chunks can have.
                { "empty map", 112, [.. _tables.Select(table => table.Field == "Levels" ? 0 : table.Max)], "length 112, expected 1611092080 for the header's counts" },
                { "world", 112, [.. _tables.Select(table => table.Field == "Chunks" ? 0 : table.Max)], "length 112, expected 533418096 for the header's counts" },
            };
            for (int length = 0; length < 112; length++)
            {
                rows.Add("example", length, null, $"length {length}, shorter than the 112-byte header");
            }

            return rows;
        }
    }

    [Fact]
    public void Builder_MakesTheNotesExample()
    {
        Assert.Equal(4_395, NoteBytes().Length);
        Assert.Equal(NoteBytes(), new TilemapPayloadBuilder().Build());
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

    [Fact]
    public void Tables_AreInTheNotesOrder()
    {
        string[] expected = ["Tilesets", "TileInfos", "WangSets", "WangTiles", "Frames", "Layers", "Chunks", "Levels", "Objects", "Points", "Properties", "Strings"];

        Assert.Equal(expected, Enum.GetNames<TilemapTable>());
        Assert.Equal(Enumerable.Range(0, 12), Enum.GetValues<TilemapTable>().Select(table => (int)table));
        Assert.Equal(_tables.Select(table => table.Size), Enum.GetValues<TilemapTable>().Select(TilemapHeader.RecordSize));
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void Read_ValidPayload(string name, int[] counts, int[] offsets, int length)
    {
        byte[] payload = Payload(name);
        Assert.Equal(length, payload.Length);

        TilemapHeader header = TilemapHeader.Read(payload).Value;

        (bool, int, int, uint, float, float, string, int, int) expected = name switch
        {
            "example" => (false, 16, 16, 0, 0f, 0f, "", 0, 0),
            "empty map" => (false, 1, 1, 0xFFFF_FFFF, -0f, -0f, "", 0, 0),
            "world" => (true, 1, 4_096, 0x1122_3344, 1.5f, -2.25f, "", 0, 9),
            "level" => (false, 4_096, 1, 0, float.MaxValue, float.MinValue, Id, 0, 0),
            _ => (false, 1, 1, 0xFFFF_FFFF, -0f, -0f, "", 65_537, 74_463),
        };
        Vector2 origin = header.ParallaxOrigin;
        string source = header.TilesetSource.IsNone ? "" : header.TilesetSource.ToString();
        Assert.Equal(
            expected,
            (header.IsWorld, header.TileWidth, header.TileHeight, header.BackgroundColor, origin.X, origin.Y, source, header.MapPropertyFirst, header.MapPropertyCount));
        Assert.Equal(float.IsNegative(expected.Item5), float.IsNegative(origin.X));
        Assert.Equal(float.IsNegative(expected.Item6), float.IsNegative(origin.Y));
        Assert.Equal(counts, Enumerable.Range(0, 12).Select(table => header.Count((TilemapTable)table)));
        Assert.Equal(offsets, Enumerable.Range(0, 12).Select(table => header.Offset((TilemapTable)table)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(12)]
    public void CountAndOffset_OfNoTable_Throw(int table)
    {
        TilemapHeader header = TilemapHeader.Read(Payload("example")).Value;

        Assert.Throws<IndexOutOfRangeException>(() => header.Count((TilemapTable)table));
        Assert.Throws<IndexOutOfRangeException>(() => header.Offset((TilemapTable)table));
    }

    // Each row changes one field: its offset, its size and its new value. The world's flag is the reason, not the field,
    // where the example becomes a world.
    [Theory]
    [MemberData(nameof(BrokenCounts))]
    [InlineData("example", new uint[] { 0, 2, 0 }, Invalid, "Version 0, expected 1")]
    [InlineData("example", new uint[] { 0, 2, 2 }, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData("example", new uint[] { 0, 2, 257 }, ErrorKind.Unsupported, "Version 257, newer than this engine reads (1)")]
    [InlineData("example", new uint[] { 2, 2, 2 }, Invalid, "Flags 0x0002, expected 0 or 1 (an LDtk world)")]
    [InlineData("world", new uint[] { 2, 2, 0x8001 }, Invalid, "Flags 0x8001, expected 0 or 1 (an LDtk world)")]
    [InlineData("example", new uint[] { 4, 1, 1 }, ErrorKind.Unsupported, "Orientation 1, expected 0: only orthogonal maps can be read")]
    [InlineData("example", new uint[] { 4, 1, 3 }, ErrorKind.Unsupported, "Orientation 3, expected 0: only orthogonal maps can be read")]
    [InlineData("example", new uint[] { 4, 1, 4 }, Invalid, "Orientation 4, expected 0 (orthogonal)")]
    [InlineData("example", new uint[] { 4, 1, 255 }, Invalid, "Orientation 255, expected 0 (orthogonal)")]
    [InlineData("example", new uint[] { 5, 1, 1 }, Invalid, "StaggerAxis 1, expected 0")]
    [InlineData("example", new uint[] { 5, 1, 0x80 }, Invalid, "StaggerAxis 128, expected 0")]
    [InlineData("example", new uint[] { 6, 1, 1 }, Invalid, "StaggerIndex 1, expected 0")]
    [InlineData("example", new uint[] { 6, 1, 0x80 }, Invalid, "StaggerIndex 128, expected 0")]
    [InlineData("example", new uint[] { 7, 1, 4 }, Invalid, "ChunkShift 4, expected 5 (chunks of 32 x 32 cells)")]
    [InlineData("example", new uint[] { 7, 1, 6 }, Invalid, "ChunkShift 6, expected 5 (chunks of 32 x 32 cells)")]
    [InlineData("example", new uint[] { 8, 2, 0 }, Invalid, "TileWidth 0, expected 1 to 4096")]
    [InlineData("example", new uint[] { 8, 2, 4_097 }, Invalid, "TileWidth 4097, expected 1 to 4096")]
    [InlineData("example", new uint[] { 10, 2, 0 }, Invalid, "TileHeight 0, expected 1 to 4096")]
    [InlineData("example", new uint[] { 10, 2, 4_097 }, Invalid, "TileHeight 4097, expected 1 to 4096")]
    [InlineData("example", new uint[] { 12, 2, 1 }, Invalid, "HexSideLength 1, expected 0")]
    [InlineData("example", new uint[] { 12, 2, 0x8000 }, Invalid, "HexSideLength 32768, expected 0")]
    [InlineData("example", new uint[] { 14, 2, 1 }, Invalid, "Reserved at 14 is 0x0001, expected 0")]
    [InlineData("example", new uint[] { 14, 2, 0x8000 }, Invalid, "Reserved at 14 is 0x8000, expected 0")]
    [InlineData("example", new uint[] { 20, 4, 0x7FC0_0000 }, Invalid, "ParallaxOriginX NaN, expected a finite number")]
    [InlineData("example", new uint[] { 20, 4, 0x7F80_0000 }, Invalid, "ParallaxOriginX Infinity, expected a finite number")]
    [InlineData("example", new uint[] { 20, 4, 0xFF80_0000 }, Invalid, "ParallaxOriginX -Infinity, expected a finite number")]
    [InlineData("example", new uint[] { 24, 4, 0x7FC0_0000 }, Invalid, "ParallaxOriginY NaN, expected a finite number")]
    [InlineData("example", new uint[] { 24, 4, 0x7F80_0000 }, Invalid, "ParallaxOriginY Infinity, expected a finite number")]
    [InlineData("example", new uint[] { 24, 4, 0xFF80_0000 }, Invalid, "ParallaxOriginY -Infinity, expected a finite number")]
    [InlineData("example", new uint[] { 28, 4, 1 }, Invalid, "Reserved at 28 is 0x00000001, expected 0")]
    [InlineData("example", new uint[] { 28, 4, 0x8000_0000 }, Invalid, "Reserved at 28 is 0x80000000, expected 0")]
    [InlineData("example", new uint[] { 104, 4, 1 }, Invalid, "Reserved at 104 is 0x0000000000000001, expected 0")]
    [InlineData("example", new uint[] { 108, 4, 0x8000_0000 }, Invalid, "Reserved at 104 is 0x8000000000000000, expected 0")]
    [InlineData("example", new uint[] { 2, 2, 1 }, Invalid, "Chunks 1, expected 0 for a world")]
    [InlineData("world", new uint[] { 32, 1, 1 }, Invalid, "TilesetSource 01000000-0000-0000-0000-000000000000, expected none for a world")]
    [InlineData("world", new uint[] { 47, 1, 1 }, Invalid, "TilesetSource 00000000-0000-0000-0000-000000000001, expected none for a world")]
    [InlineData("example", new uint[] { 47, 1, 1 }, Invalid, "Tilesets 1, expected 0 for a level, which uses its world's")]
    [InlineData("level", new uint[] { 48, 4, 1 }, Invalid, "Tilesets 1, expected 0 for a level, which uses its world's")]
    [InlineData("level", new uint[] { 76, 4, 1 }, Invalid, "Levels 1, expected 0 for a map that isn't a world")]
    [InlineData("example", new uint[] { 76, 4, 1 }, Invalid, "Levels 1, expected 0 for a map that isn't a world")]
    [InlineData("world", new uint[] { 96, 4, 4 }, Invalid, "MapPropertyFirst 4 and MapPropertyCount 9, expected a range of the 12 Properties")]
    [InlineData("world", new uint[] { 100, 4, 13 }, Invalid, "MapPropertyFirst 0 and MapPropertyCount 13, expected a range of the 12 Properties")]
    // In 32 bits these ends are 0 and 8, and that of the third is negative.
    [InlineData("world", new uint[] { 96, 4, 0xFFFF_FFFF, 100, 4, 1 }, Invalid, "MapPropertyFirst 4294967295 and MapPropertyCount 1, expected a range of the 12 Properties")]
    [InlineData("world", new uint[] { 96, 4, 0xFFFF_FFFF }, Invalid, "MapPropertyFirst 4294967295 and MapPropertyCount 9, expected a range of the 12 Properties")]
    [InlineData("world", new uint[] { 96, 4, 0x7FFF_FFFF }, Invalid, "MapPropertyFirst 2147483647 and MapPropertyCount 9, expected a range of the 12 Properties")]
    [InlineData("world", new uint[] { 100, 4, 0xFFFF_FFFF }, Invalid, "MapPropertyFirst 0 and MapPropertyCount 4294967295, expected a range of the 12 Properties")]
    [InlineData("level", new uint[] { 96, 4, 4 }, Invalid, "MapPropertyFirst 4 and MapPropertyCount 0, expected a range of the 3 Properties")]
    [InlineData("level", new uint[] { 96, 4, 1 }, Invalid, "MapPropertyFirst 1, expected 0 when MapPropertyCount is 0")]
    [InlineData("level", new uint[] { 96, 4, 3 }, Invalid, "MapPropertyFirst 3, expected 0 when MapPropertyCount is 0")]
    public void Read_BrokenField_Fails(string name, uint[] changes, ErrorKind kind, string message) =>
        AssertFails(kind, message, Broken(name, changes));

    // Each check with the one after it, both broken; -1 keeps the length.
    [Theory]
    [InlineData("example", 111, new uint[] { 0, 2, 0 }, Invalid, "length 111, shorter than the 112-byte header")]
    [InlineData("example", -1, new uint[] { 0, 2, 0, 2, 2, 2 }, Invalid, "Version 0, expected 1")]
    [InlineData("example", -1, new uint[] { 0, 2, 2, 2, 2, 2 }, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData("example", -1, new uint[] { 2, 2, 2, 4, 1, 1 }, Invalid, "Flags 0x0002, expected 0 or 1 (an LDtk world)")]
    [InlineData("example", -1, new uint[] { 2, 2, 2, 4, 1, 4 }, Invalid, "Flags 0x0002, expected 0 or 1 (an LDtk world)")]
    [InlineData("example", -1, new uint[] { 4, 1, 1, 5, 1, 1 }, ErrorKind.Unsupported, "Orientation 1, expected 0: only orthogonal maps can be read")]
    [InlineData("example", -1, new uint[] { 4, 1, 4, 5, 1, 1 }, Invalid, "Orientation 4, expected 0 (orthogonal)")]
    [InlineData("example", -1, new uint[] { 5, 1, 1, 6, 1, 1 }, Invalid, "StaggerAxis 1, expected 0")]
    [InlineData("example", -1, new uint[] { 6, 1, 1, 7, 1, 4 }, Invalid, "StaggerIndex 1, expected 0")]
    [InlineData("example", -1, new uint[] { 7, 1, 4, 8, 2, 0 }, Invalid, "ChunkShift 4, expected 5 (chunks of 32 x 32 cells)")]
    [InlineData("example", -1, new uint[] { 8, 2, 0, 10, 2, 0 }, Invalid, "TileWidth 0, expected 1 to 4096")]
    [InlineData("example", -1, new uint[] { 10, 2, 0, 12, 2, 1 }, Invalid, "TileHeight 0, expected 1 to 4096")]
    [InlineData("example", -1, new uint[] { 12, 2, 1, 14, 2, 1 }, Invalid, "HexSideLength 1, expected 0")]
    [InlineData("example", -1, new uint[] { 14, 2, 1, 20, 4, 0x7FC0_0000 }, Invalid, "Reserved at 14 is 0x0001, expected 0")]
    [InlineData("example", -1, new uint[] { 20, 4, 0x7FC0_0000, 24, 4, 0x7FC0_0000 }, Invalid, "ParallaxOriginX NaN, expected a finite number")]
    [InlineData("example", -1, new uint[] { 24, 4, 0x7FC0_0000, 28, 4, 1 }, Invalid, "ParallaxOriginY NaN, expected a finite number")]
    [InlineData("example", -1, new uint[] { 28, 4, 1, 104, 4, 1 }, Invalid, "Reserved at 28 is 0x00000001, expected 0")]
    [InlineData("example", -1, new uint[] { 104, 4, 1, 48, 4, 257 }, Invalid, "Reserved at 104 is 0x0000000000000001, expected 0")]
    [InlineData("example", -1, new uint[] { 2, 2, 1, 92, 4, 67_108_865 }, Invalid, "StringBytes 67108865, expected 0 to 67108864")]
    [InlineData("example", -1, new uint[] { 2, 2, 1, 47, 1, 1 }, Invalid, "Chunks 1, expected 0 for a world")]
    [InlineData("world", -1, new uint[] { 47, 1, 1 }, Invalid, "TilesetSource 00000000-0000-0000-0000-000000000001, expected none for a world")]
    [InlineData("example", -1, new uint[] { 47, 1, 1, 76, 4, 1 }, Invalid, "Tilesets 1, expected 0 for a level, which uses its world's")]
    [InlineData("example", 4_394, new uint[] { 76, 4, 1 }, Invalid, "Levels 1, expected 0 for a map that isn't a world")]
    [InlineData("example", 4_394, new uint[] { 100, 4, 1 }, Invalid, "length 4394, expected 4395 for the header's counts")]
    [InlineData("example", -1, new uint[] { 96, 4, 1 }, Invalid, "MapPropertyFirst 1 and MapPropertyCount 0, expected a range of the 0 Properties")]
    public void Read_ReportsTheFirstFailure(string name, int length, uint[] changes, ErrorKind kind, string message) =>
        AssertFails(kind, message, Broken(name, changes, length));

    [Fact]
    public void Read_ReportsTheFirstCount()
    {
        for (uint i = 0; i < 11; i++)
        {
            uint offset = 48 + (4 * i);
            byte[] payload = Broken("example", [offset, 4, uint.MaxValue, offset + 4, 4, uint.MaxValue]);

            AssertFails(Invalid, $"{_tables[i].Field} 4294967295, expected 0 to {_tables[i].Max}", payload);
        }
    }

    [Theory]
    [MemberData(nameof(WrongLengths))]
    public void Read_WrongLength_Fails(string name, int length, uint[]? counts, string message) =>
        AssertFails(Invalid, message, Broken(name, [.. (counts ?? []).SelectMany((count, i) => (uint[])[48 + (4 * (uint)i), 4, count])], length));

    [Fact]
    public void Read_InAnotherCulture_GivesTheSameMessage()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeInfinitySymbol = "minus infinity";
        CultureInfo.CurrentCulture = culture;
        try
        {
            AssertFails(Invalid, "ParallaxOriginX -Infinity, expected a finite number", Broken("example", [20, 4, 0xFF80_0000]));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void AnyBytes_NeverThrow()
    {
        byte[][] valid = [.. _payloads[..4].Select(Payload)];
        int[] reached = new int[_checks.Length];
        for (uint stream = 0; stream < 40_000; stream++)
        {
            PCG pcg = new(stream, Seed);
            byte[] payload = stream % 10 == 0 ? Random(pcg) : Damaged(valid[Next(pcg, valid.Length)], pcg);
            int check = FirstFailure(payload);
            reached[check]++;

            Result<TilemapHeader> read = TilemapHeader.Read(payload);

            bool same = check == 0
                ? read.TryGetValue(out TilemapHeader header) && TablesFit(header, payload)
                : read.TryGetError(out EngineError error) && error.Kind == _checks[check].Kind
                    && error.Message.StartsWith($"map payload: {_checks[check].Field} ", StringComparison.Ordinal);
            if (!same)
            {
                throw new XunitException($"PCG stream {stream} (seed 0x{Seed:X}): expected check {check}, got {read} for {Convert.ToHexStringLower(payload)}");
            }
        }

        // Valid payloads and every check, each a number of times.
        string reach = string.Join(", ", reached);
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(reached[0] >= 1_000 && reached.Min() >= 20, reach);

        static bool TablesFit(in TilemapHeader header, byte[] payload)
        {
            long end = 112;
            for (int i = 0; i < 12; i++)
            {
                if (header.Offset((TilemapTable)i) != end || header.Count((TilemapTable)i) != U32(payload, 48 + (4 * i)))
                {
                    return false;
                }

                end += _tables[i].Size * U32(payload, 48 + (4 * i));
            }

            return end == payload.Length;
        }
    }

    [Fact]
    public void Read_DoesNotAllocate()
    {
        byte[][] payloads = [.. _payloads.Select(Payload)];

        // Warm up, so first-use runtime work stays out of the window.
        long sum = ReadAll(payloads);
        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1_000; i++)
        {
            sum += ReadAll(payloads);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // The offsets of the strings and their lengths: every payload's own length.
        Assert.Equal(1_001L * payloads.Sum(payload => payload.Length), sum);

        static long ReadAll(byte[][] payloads)
        {
            long sum = 0;
            foreach (byte[] payload in payloads)
            {
                TilemapHeader header = TilemapHeader.Read(payload).Value;
                sum += header.Offset(TilemapTable.Strings) + (header.Count(TilemapTable.Strings) * TilemapHeader.RecordSize(TilemapTable.Strings));
            }

            return sum;
        }
    }

    /// <summary>The note's worked example, whole.</summary>
    internal static byte[] NoteBytes() =>
        [.. Convert.FromHexString(NoteExample.Replace(" ", "", StringComparison.Ordinal)), .. new byte[0x1120 - 0x130], .. "groundfloor"u8];

    /// <summary>One of the payloads in <see cref="Tables"/>.</summary>
    internal static byte[] Payload(string name) => name switch
    {
        "example" => new TilemapPayloadBuilder().Build(),
        "empty map" => Empty().Build(),
        "world" => World().Build(),
        "level" => Level().Build(),
        "many properties" => ManyProperties(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such payload."),
    };

    private static TilemapPayloadBuilder Empty() => new()
    {
        TileWidth = 1,
        TileHeight = 1,
        BackgroundColor = 0xFFFF_FFFF,
        ParallaxOrigin = new(-0f, -0f),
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

    // A first property and a count past 16 bits; the records themselves aren't read. The map's range ends where the table
    // does.
    private static byte[] ManyProperties()
    {
        byte[] payload = Empty().Build();
        TilemapPayloadBuilder.Replace(payload, 88, 4, 140_000);
        TilemapPayloadBuilder.Replace(payload, 96, 4, 65_537);
        TilemapPayloadBuilder.Replace(payload, 100, 4, 74_463);
        Array.Resize(ref payload, 112 + (32 * 140_000));
        return payload;
    }

    // The changes are an offset, a size and a value each. A length cuts the payload or adds zeros; -1 keeps it.
    private static byte[] Broken(string name, uint[] changes, int length = -1)
    {
        byte[] payload = Payload(name);
        for (int i = 0; i < changes.Length; i += 3)
        {
            TilemapPayloadBuilder.Replace(payload, (int)changes[i], (int)changes[i + 1], changes[i + 2]);
        }

        if (length >= 0)
        {
            Array.Resize(ref payload, length);
        }

        return payload;
    }

    private static void AssertFails(ErrorKind kind, string message, byte[] payload)
    {
        Result<TilemapHeader> read = TilemapHeader.Read(payload);

        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((kind, "map payload: " + message), (read.Error.Kind, read.Error.Message));
    }

    private static byte[] Random(PCG pcg)
    {
        byte[] payload = new byte[Next(pcg, 300)];
        for (int i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)Next(pcg, 256);
        }

        return payload;
    }

    // One to three changes of the header, each a byte or a whole count, most of them small, so that the later checks are
    // reached; one time in eight the length too.
    private static byte[] Damaged(byte[] valid, PCG pcg)
    {
        uint[] special = [0, 1, 2, uint.MaxValue, 0x7F80_0000];
        byte[] payload = [.. valid];
        for (int i = Next(pcg, 3); i >= 0; i--)
        {
            if (Next(pcg, 2) == 0)
            {
                payload[Next(pcg, 112)] = (byte)Next(pcg, Next(pcg, 2) == 0 ? 4 : 256);
            }
            else
            {
                TilemapPayloadBuilder.Replace(payload, 16 + (4 * Next(pcg, 24)), 4, special[Next(pcg, special.Length)]);
            }
        }

        if (Next(pcg, 8) == 0)
        {
            Array.Resize(ref payload, Next(pcg, payload.Length + 4));
        }

        return payload;
    }

    internal static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);

    private static long U32(byte[] p, int offset) => p[offset] + (256L * p[offset + 1]) + (65_536L * p[offset + 2]) + (16_777_216L * p[offset + 3]);

    // A second reader, from the note's table and order: the place in _checks of the first one that fails, or 0.
    private static int FirstFailure(byte[] p)
    {
        if (p.Length < 112)
        {
            return 1;
        }

        long[] counts = [.. Enumerable.Range(0, 12).Select(i => U32(p, 48 + (4 * i)))];
        bool world = p[2] == 1;
        bool level = p[32..48].Any(b => b != 0);
        int version = p[0] + (256 * p[1]);
        int width = p[8] + (256 * p[9]);
        int height = p[10] + (256 * p[11]);
        long first = U32(p, 96);
        long count = U32(p, 100);
        bool[] failed =
        [
            version == 0,
            version > 1,
            p[2] > 1 || p[3] != 0,
            p[4] is 1 or 2 or 3,
            p[4] > 3,
            p[5] != 0,
            p[6] != 0,
            p[7] != 5,
            width is 0 or > 4_096,
            height is 0 or > 4_096,
            p[12] != 0 || p[13] != 0,
            p[14] != 0 || p[15] != 0,
            (U32(p, 20) & 0x7F80_0000) == 0x7F80_0000,
            (U32(p, 24) & 0x7F80_0000) == 0x7F80_0000,
            U32(p, 28) != 0,
            p[104..112].Any(b => b != 0),
            .. counts.Select((value, i) => value > _tables[i].Max),
            world && counts[6] != 0,
            world && level,
            level && counts[0] != 0,
            !world && counts[7] != 0,
            p.Length != 112 + counts.Select((value, i) => value * _tables[i].Size).Sum(),
            first + count > counts[10],
            count == 0 && first != 0,
        ];
        return Array.IndexOf(failed, true) is >= 0 and int index ? index + 2 : 0;
    }
}
