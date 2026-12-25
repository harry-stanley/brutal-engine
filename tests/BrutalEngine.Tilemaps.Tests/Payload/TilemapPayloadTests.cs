using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Tilemaps.Payload;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests.Payload;

/// <summary>The records of a cooked map (docs/design/tilemaps.md, section 7) and their names in messages.</summary>
public sealed class TilemapPayloadTests
{
    // The first and the last record of each table, by hand from the note's sizes and order.
    [Theory]
    [InlineData("world", (int)TilemapTable.Tilesets, 0, 112, 80)]
    [InlineData("world", (int)TilemapTable.TileInfos, 0, 192, 40)]
    [InlineData("world", (int)TilemapTable.TileInfos, 1, 232, 40)]
    [InlineData("world", (int)TilemapTable.WangSets, 0, 272, 32)]
    [InlineData("world", (int)TilemapTable.WangTiles, 0, 304, 12)]
    [InlineData("world", (int)TilemapTable.WangTiles, 1, 316, 12)]
    [InlineData("world", (int)TilemapTable.Frames, 0, 328, 8)]
    [InlineData("world", (int)TilemapTable.Frames, 2, 344, 8)]
    [InlineData("world", (int)TilemapTable.Layers, 0, 352, 80)]
    [InlineData("world", (int)TilemapTable.Layers, 1, 432, 80)]
    [InlineData("level", (int)TilemapTable.Chunks, 0, 352, 4_112)]
    [InlineData("level", (int)TilemapTable.Chunks, 3, 12_688, 4_112)]
    [InlineData("world", (int)TilemapTable.Levels, 0, 512, 64)]
    [InlineData("world", (int)TilemapTable.Levels, 2, 640, 64)]
    [InlineData("level", (int)TilemapTable.Objects, 0, 16_800, 64)]
    [InlineData("level", (int)TilemapTable.Objects, 1, 16_864, 64)]
    [InlineData("world", (int)TilemapTable.Points, 0, 768, 8)]
    [InlineData("world", (int)TilemapTable.Points, 2, 784, 8)]
    [InlineData("world", (int)TilemapTable.Properties, 0, 792, 32)]
    [InlineData("world", (int)TilemapTable.Properties, 11, 1_144, 32)]
    [InlineData("many properties", (int)TilemapTable.Properties, 257, 8_336, 32)]
    [InlineData("many properties", (int)TilemapTable.Properties, 139_999, 4_480_080, 32)]
    [InlineData("world", (int)TilemapTable.Strings, 0, 1_176, 1)]
    [InlineData("world", (int)TilemapTable.Strings, 49, 1_225, 1)]
    public void Records_LieWhereTheNoteSays(string name, int table, int index, int offset, int size)
    {
        byte[] bytes = TilemapHeaderTests.Payload(name);
        TilemapPayload payload = new(bytes, TilemapHeader.Read(bytes).Value);

        ReadOnlySpan<byte> record = payload.Record((TilemapTable)table, index);

        Assert.True(bytes.AsSpan().Overlaps(record, out int start));
        Assert.Equal((offset, size), (start, record.Length));
    }

    [Theory]
    [InlineData("example", 4_384, 11)]
    [InlineData("world", 1_176, 50)]
    [InlineData("many properties", 4_480_112, 0)]
    public void Strings_AreTheRestOfThePayload(string name, int offset, int length)
    {
        byte[] bytes = TilemapHeaderTests.Payload(name);
        TilemapPayload payload = new(bytes, TilemapHeader.Read(bytes).Value);

        Assert.Equal(length, payload.Strings.Length);
        Assert.True(payload.Strings == bytes.AsSpan(offset, length));
    }

    // The note's bytes, and each reference and range that its records have.
    [Fact]
    public void WorkedExample_Passes()
    {
        byte[] bytes = TilemapHeaderTests.NoteBytes();
        TilemapPayload payload = new(bytes, TilemapHeader.Read(bytes).Value);
        TilemapStrings strings = new();
        ReadOnlySpan<byte> tileset = payload.Record(TilemapTable.Tilesets, 0);
        ReadOnlySpan<byte> layer = payload.Record(TilemapTable.Layers, 0);

        Assert.Equal((16, 1), (payload.Header.TileWidth, payload.Header.Count(TilemapTable.Chunks)));
        Assert.Equal("ground", strings.Read(payload, tileset[16..], 1, new(TilemapTable.Tilesets, 0, "name")).Value);
        Assert.Equal("floor", strings.Read(payload, layer, 1, new(TilemapTable.Layers, 0, "name")).Value);
        Assert.Equal("", strings.Read(payload, layer[8..], 0, new(TilemapTable.Layers, 0, "class")).Value);

        Assert.Equal([default], Ranges(payload, TilemapTable.TileInfos, tileset.Slice(48, 8)));
        Assert.Equal([default], Ranges(payload, TilemapTable.WangSets, tileset.Slice(56, 8)));
        Assert.Equal([new(0, 1)], Ranges(payload, TilemapTable.Chunks, layer.Slice(64, 8)));
        Assert.Equal(
            [default, default, default],
            Ranges(payload, TilemapTable.Properties, [.. bytes.AsSpan(96, 8), .. tileset.Slice(64, 8), .. layer.Slice(72, 8)]));
    }

    [Theory]
    [InlineData((int)TilemapTable.Layers, 3, "name", "layers[3].name")]
    [InlineData((int)TilemapTable.TileInfos, 1_048_575, "frames", "tileInfos[1048575].frames")]
    [InlineData((int)TilemapTable.Properties, 0, "", "properties[0]")]
    [InlineData(-1, 0, "properties", "map.properties")]
    public void RecordName_NamesTheFieldInMessages(int table, int index, string field, string expected)
    {
        RecordName name = table < 0 ? RecordName.Map(field) : new((TilemapTable)table, index, field);

        EngineError error = name.Invalid($"count {70_000}, expected {0}");

        Assert.Equal(expected, name.ToString());
        Assert.Equal((ErrorKind.InvalidData, $"map payload: {expected}: count 70000, expected 0"), (error.Kind, error.Message));
    }

    // The ranges of a table's owners, one after the other, which cover it.
    private static List<TableRange> Ranges(in TilemapPayload payload, TilemapTable table, ReadOnlySpan<byte> owners)
    {
        List<TableRange> found = [];
        TableRanges ranges = new(table, payload.Header.Count(table));
        for (int i = 0; i < owners.Length; i += 8)
        {
            found.Add(ranges.Next(owners[i..], 1, new(TilemapTable.Layers, i, "range")).Value);
        }

        Assert.True(ranges.Finish().IsSuccess);
        return found;
    }
}
