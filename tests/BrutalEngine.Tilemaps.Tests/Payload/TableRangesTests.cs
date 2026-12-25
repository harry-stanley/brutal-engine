using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Tilemaps.Payload;
using CsCheck;
using Xunit;
using Xunit.Sdk;
using static BrutalEngine.Tilemaps.Tests.Payload.TilemapHeaderTests;
using static BrutalEngine.Tilemaps.Tests.Payload.TilemapPayloadBuilder;

namespace BrutalEngine.Tilemaps.Tests.Payload;

/// <summary>The ranges of a cooked map's records, and the order of their owners (docs/design/tilemaps.md, section 7).</summary>
public sealed class TableRangesTests
{
    private const string Id = "0f8fad5b-d9cb-469f-a165-70867728950e";
    private const ulong Seed = 0x5EED_1019;

    /// <summary>
    /// The number of frames, a first and a count for each owner, the last one's message from both checks or from the one for
    /// the next range alone, and the message at the end.
    /// </summary>
    public static TheoryData<int, uint[], string?, string?, string?> Frames => new()
    {
        // One owner, several, and empty ones before, between and after them.
        { 10, [0, 10], null, null, null },
        { 10, [0, 3, 3, 4, 7, 3], null, null, null },
        { 10, [0, 0, 0, 3, 0, 0, 0, 0, 3, 7, 0, 0], null, null, null },
        { 0, [], null, null, null },
        { 0, [0, 0], null, null, null },

        // The most that one owner may have, and past 8 and 16 bits.
        { 1_024, [0, 1_024], null, null, null },
        { 66_000, [.. Tiles(64), 65_536, 464], null, null, null },

        // A gap, an overlap by one record and by all, a wrong order, and the same again after 256 and 65,536 records.
        { 10, [0, 3, 4, 6], null, "first 4, expected 3, the first record that has no owner", null },
        { 10, [0, 3, 2, 8], null, "first 2, expected 3, the first record that has no owner", null },
        { 10, [0, 3, 0, 3], null, "first 0, expected 3, the first record that has no owner", null },
        { 10, [5, 5], null, "first 5, expected 0, the first record that has no owner", null },
        { 300, [0, 256, 0, 44], null, "first 0, expected 256, the first record that has no owner", null },
        { 66_000, [.. Tiles(64), 0, 464], null, "first 0, expected 65536, the first record that has no owner", null },

        // Too many, alone and together with an end outside the table.
        { 2_000, [0, 1_025], "count 1025, expected 0 to 1024", null, null },
        { 10, [0, uint.MaxValue], "count 4294967295, expected 0 to 1024", null, null },
        { 10, [uint.MaxValue, uint.MaxValue], "count 4294967295, expected 0 to 1024", null, null },
        { 70_000, [0, 65_537], "count 65537, expected 0 to 1024", null, null },

        // Outside the table. In 32 bits the last three ends are 0, 1 and a negative number.
        { 10, [0, 11], "first 0 and count 11 end at 11, expected at most 10, the number of Frames", null, null },
        { 10, [0, 3, 3, 8], "first 3 and count 8 end at 11, expected at most 10, the number of Frames", null, null },
        { 10, [10, 1], "first 10 and count 1 end at 11, expected at most 10, the number of Frames", null, null },
        { 10, [11, 0], "first 11 and count 0 end at 11, expected at most 10, the number of Frames", null, null },
        { 10, [uint.MaxValue, 1], "first 4294967295 and count 1 end at 4294967296, expected at most 10, the number of Frames", null, null },
        { 10, [uint.MaxValue, 2], "first 4294967295 and count 2 end at 4294967297, expected at most 10, the number of Frames", null, null },
        { 10, [int.MaxValue, 1], "first 2147483647 and count 1 end at 2147483648, expected at most 10, the number of Frames", null, null },

        // An empty one that doesn't start at 0, even where the next record is.
        { 10, [0, 3, 3, 0], "first 3, expected 0 for a count of 0", null, null },
        { 10, [10, 0], "first 10, expected 0 for a count of 0", null, null },
        { 70_000, [65_536, 0], "first 65536, expected 0 for a count of 0", null, null },

        // Records that nobody has: the last one, all, and those after 65,536.
        { 10, [0, 9], null, null, "frames[9]: no owner, expected one for each of the 10 records" },
        { 10, [0, 0], null, null, "frames[0]: no owner, expected one for each of the 10 records" },
        { 10, [], null, null, "frames[0]: no owner, expected one for each of the 10 records" },
        { 66_000, [.. Tiles(64)], null, null, "frames[65536]: no owner, expected one for each of the 66000 records" },
    };

    [Theory]
    [MemberData(nameof(Frames))]
    public void Ranges(int frames, uint[] owners, string? both, string? next, string? finish)
    {
        TableRanges ranges = new(TilemapTable.Frames, frames);
        for (int i = 0; i < owners.Length; i += 2)
        {
            bool last = i == owners.Length - 2;
            RecordName owner = new(TilemapTable.TileInfos, i / 2, "frames");

            // Nothing after the range is read.
            byte[] range = [.. Pair(owners[i], owners[i + 1]), 0xFF];

            AssertRange(last ? both : null, owner, range, TableRanges.CheckInside(TilemapTable.Frames, frames, range, 1_024, owner));
            AssertRange(last ? both ?? next : null, owner, range, ranges.Next(range, 1_024, owner));
        }

        if ((both ?? next) is null)
        {
            Result finished = ranges.Finish();
            Assert.Equal(finish is null ? "Success" : $"Failure({new EngineError(ErrorKind.InvalidData, "map payload: " + finish)})", finished.ToString());
        }

        static void AssertRange(string? problem, RecordName owner, byte[] range, Result<TableRange> read)
        {
            Result<TableRange> expected = problem is null
                ? new TableRange((int)U32(range, 0), (int)U32(range, 4))
                : new EngineError(ErrorKind.InvalidData, $"map payload: tileInfos[{owner.Index}].frames: {problem}");
            Assert.Equal(expected.ToString(), read.ToString());
        }
    }

    [Fact]
    public void Next_AfterARefusal_GoesOn()
    {
        RecordName owner = new(TilemapTable.TileInfos, 1, "frames");
        TableRanges ranges = new(TilemapTable.Frames, 10);
        Assert.Equal(new TableRange(0, 3), ranges.Next(Pair(0, 3), 8, owner).Value);

        Assert.True(ranges.Next(Pair(3, 9), 8, owner).IsFailure);
        Assert.True(ranges.Next(Pair(3, 8), 8, owner).IsFailure);
        Assert.True(ranges.Next(Pair(3, 0), 8, owner).IsFailure);
        Assert.True(ranges.Next(Pair(4, 6), 8, owner).IsFailure);

        Assert.Equal(new TableRange(3, 7), ranges.Next(Pair(3, 7), 8, owner).Value);
        Assert.True(ranges.Finish().IsSuccess);
    }

    // The map's own range follows the same rules, and the messages name the table that the ranges are for.
    [Fact]
    public void Messages_NameTheTable()
    {
        TableRanges ranges = new(TilemapTable.Properties, 2);
        var map = RecordName.Map("properties");

        Assert.Contains("map.properties: first 0 and count 3 end at 3, expected at most 2, the number of Properties", ranges.Next(Pair(0, 3), 8, map).ToString(), StringComparison.Ordinal);
        Assert.Contains("map.properties: first 1, expected 0, the first record", ranges.Next(Pair(1, 1), 8, map).ToString(), StringComparison.Ordinal);
        Assert.Contains("properties[0]: no owner", ranges.Finish().ToString(), StringComparison.Ordinal);
    }

    // Every kind of owner. The first tileset has a tile with properties and the second one has its own, so an order that
    // follows each tileset into its tiles would be another one.
    [Fact]
    public void PropertyRanges_FollowTheTables()
    {
        TilemapPayloadBuilder world = new()
        {
            Flags = 1,
            Properties = [new("map 0", 0, true), new("map 1", 0, true)],
            Tilesets =
            [
                new(Id, "a", 4, 4)
                {
                    Properties = [new("set 0", 0, true)],
                    Tiles =
                    [
                        new(1) { Properties = [new("tile 1", 0, true), new("tile 1b", 0, true)], Shapes = [new(1, 0) { Properties = [new("shape", 0, true)] }] },
                        new(2),
                        new(3) { Properties = [new("tile 3", 0, true)] },
                    ],
                    WangSets = [new("w", 0, 1) { Properties = [new("wang", 0, true)] }],
                },
                new(Id, "b", 4, 4) { Properties = [new("set 1", 0, true)] },
            ],
            Layers = [new("back") { Properties = [new("layer", 0, true)] }],
            Levels = [new(Id, "one", "i1") { Properties = [new("level", 0, true)] }],
        };

        Assert.Equal(
            [
                "map.properties: map 0, map 1", "tilesets[0].properties: set 0", "tilesets[1].properties: set 1",
                "tileInfos[0].properties: tile 1, tile 1b", "tileInfos[1].properties: ", "tileInfos[2].properties: tile 3",
                "wangSets[0].properties: wang", "layers[0].properties: layer", "levels[0].properties: level", "objects[0].properties: shape",
            ],
            Walk(world.Build(), TilemapTable.Properties));
    }

    // A tile's collision shapes are objects too, and come before every layer's.
    [Fact]
    public void ObjectRanges_FollowTheTables()
    {
        TilemapPayloadBuilder map = new()
        {
            Tilesets =
            [
                new(Id, "a", 4, 4) { Tiles = [new(1) { Shapes = [new(10, 0) { Properties = [new("first", 0, true)] }, new(11, 0)] }] },
                new(Id, "b", 4, 4) { Tiles = [new(0), new(3) { Shapes = [new(12, 0)] }] },
            ],
            Layers =
            [
                new("things") { Kind = 2, Properties = [new("layer", 0, true)], Objects = [new(20, 0), new(21, 0) { Properties = [new("last", 0, true)] }] },
                new("floor") { Chunks = [new(0, 0, [])] },
                new("more") { Kind = 2, Objects = [new(22, 0)] },
            ],
        };
        byte[] bytes = map.Build();

        Assert.Equal(
            ["tileInfos[0].objects: 10, 11", "tileInfos[1].objects: ", "tileInfos[2].objects: 12", "layers[0].objects: 20, 21", "layers[2].objects: 22"],
            Walk(bytes, TilemapTable.Objects));
        Assert.Equal(
            ["layers[0].properties: layer", "objects[0].properties: first", "objects[4].properties: last"],
            Walk(bytes, TilemapTable.Properties).Where(line => !line.EndsWith(' ')));
    }

    // Tables of a few records with owners of which most, but not all, continue where the last one ended. A second check
    // keeps the owner of each record.
    [Fact]
    public void AnyRanges_NeverShare()
    {
        Dictionary<string, int> reached = [];
        for (uint stream = 0; stream < 20_000; stream++)
        {
            PCG pcg = new(stream, Seed);
            bool[] owned = new bool[Next(pcg, 8)];
            TableRanges ranges = new(TilemapTable.Frames, owned.Length);
            for (int i = 0; i < 6; i++)
            {
                uint free = (uint)owned.Count(has => has);
                uint first = Next(pcg, 4) > 0 ? free : Next(pcg, 6) == 0 ? uint.MaxValue - (uint)Next(pcg, 3) : (uint)Next(pcg, owned.Length + 2);
                uint count = Next(pcg, 20) == 0 ? uint.MaxValue : (uint)Next(pcg, 6);
                first = count == 0 && Next(pcg, 2) == 0 ? 0 : first;
                RecordName owner = new(TilemapTable.TileInfos, i, "frames");

                Result<TableRange> inside = TableRanges.CheckInside(TilemapTable.Frames, owned.Length, Pair(first, count), 4, owner);
                Result<TableRange> next = ranges.Next(Pair(first, count), 4, owner);

                string expected = count > 4 ? "expected 0 to 4"
                    : first + (long)count > owned.Length ? " end at "
                    : count == 0 ? first == 0 ? "empty" : "for a count of 0"
                    : first == free ? "range" : "no owner";
                reached[expected] = reached.GetValueOrDefault(expected) + 1;
                bool accepted = expected is "range" or "empty";
                if (!Same(next, accepted) || !Same(inside, accepted || expected == "no owner"))
                {
                    throw new XunitException($"PCG stream {stream} (seed 0x{Seed:X}), range {i} ({first}, {count}) of {owned.Length}: expected {expected}, got {inside} and {next}");
                }

                for (uint record = first; accepted && record < first + count; record++)
                {
                    Assert.False(owned[record]);
                    owned[record] = true;
                }

                bool Same(Result<TableRange> read, bool accepts) => accepts
                    ? read.TryGetValue(out TableRange range) && range == new TableRange((int)first, (int)count)
                    : read.TryGetError(out EngineError error) && error.Message.Contains(expected, StringComparison.Ordinal);
            }

            string finish = owned.All(has => has) ? "covered" : "left over";
            reached[finish] = reached.GetValueOrDefault(finish) + 1;
            Assert.Equal(finish == "covered", ranges.Finish().IsSuccess);
        }

        string reach = string.Join(", ", reached);
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(reached.Count == 8 && reached.Values.Min() >= 1_000, reach);
    }

    [Fact]
    public void Ranges_ThatPass_DoNotAllocate()
    {
        byte[][] owners = [Pair(0, 3), Pair(0, 0), Pair(3, 7)];

        // Warm up, so first-use runtime work stays out of the window.
        long sum = Check(owners);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            sum += Check(owners);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(20_020, sum);

        static long Check(byte[][] owners)
        {
            long sum = 0;
            TableRanges ranges = new(TilemapTable.Frames, 10);
            for (int i = 0; i < owners.Length; i++)
            {
                RecordName owner = new(TilemapTable.TileInfos, i, "frames");
                sum += TableRanges.CheckInside(TilemapTable.Frames, 10, owners[i], 8, owner).Value.Count + ranges.Next(owners[i], 8, owner).Value.Count;
            }

            return ranges.Finish().IsSuccess ? sum : 0;
        }
    }

    // The objects or the properties of each owner, in the note's order: the owner's name, and the ids or names of its
    // records. The offsets of the ranges in the owners' records are the note's.
    private static List<string> Walk(byte[] bytes, TilemapTable table)
    {
        TilemapPayload payload = new(bytes, TilemapHeader.Read(bytes).Value);
        TilemapStrings strings = new();
        TableRanges ranges = new(table, payload.Header.Count(table));
        bool objects = table == TilemapTable.Objects;
        List<string> lines = objects ? [] : [Line(payload, ref ranges, bytes.AsSpan(96), RecordName.Map("properties"))];
        (TilemapTable Table, int Offset)[] owners = objects
            ? [(TilemapTable.TileInfos, 28), (TilemapTable.Layers, 64)]
            : [
                (TilemapTable.Tilesets, 64), (TilemapTable.TileInfos, 12), (TilemapTable.WangSets, 20), (TilemapTable.Layers, 72),
                (TilemapTable.Levels, 56), (TilemapTable.Objects, 56),
            ];
        foreach ((TilemapTable owner, int offset) in owners)
        {
            for (int i = 0; i < payload.Header.Count(owner); i++)
            {
                ReadOnlySpan<byte> record = payload.Record(owner, i);

                // The other layers' ranges name chunks.
                if (!objects || owner != TilemapTable.Layers || record[16] == 2)
                {
                    lines.Add(Line(payload, ref ranges, record[offset..], new(owner, i, objects ? "objects" : "properties")));
                }
            }
        }

        Assert.Equal("Success", ranges.Finish().ToString());
        return lines;

        string Line(in TilemapPayload payload, ref TableRanges ranges, ReadOnlySpan<byte> range, RecordName owner)
        {
            TableRange found = ranges.Next(range, 256, owner).Value;
            StringBuilder line = new($"{owner}: ");
            for (int i = 0; i < found.Count; i++)
            {
                ReadOnlySpan<byte> record = payload.Record(table, found.First + i);
                string text = objects ? $"{U32(record, 0)}" : strings.Read(payload, record, 1, new(table, found.First + i, "name")).Value;
                _ = line.Append(i == 0 ? "" : ", ").Append(text);
            }

            return line.ToString();
        }
    }

    // Tiles with 1,024 frames each, one after the other.
    private static uint[] Tiles(uint count) => [.. Enumerable.Range(0, (int)count).SelectMany(i => (uint[])[1_024 * (uint)i, 1_024])];

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
