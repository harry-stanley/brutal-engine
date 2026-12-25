using System;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Tilemaps.Payload;
using Xunit;
using static BrutalEngine.Tilemaps.Tests.Payload.TilemapPayloadBuilder;

namespace BrutalEngine.Tilemaps.Tests.Payload;

/// <summary>The texts of a cooked map (docs/design/tilemaps.md, section 7).</summary>
public sealed class TilemapStringsTests
{
    private static readonly RecordName _owner = new(TilemapTable.Layers, 3, "name");

    /// <summary>Texts as bytes, a reference and the text it gives.</summary>
    public static TheoryData<byte[], uint, uint, string> ValidNames => new()
    {
        { [.. "groundfloor"u8], 0, 6, "ground" },
        { [.. "groundfloor"u8], 6, 5, "floor" },
        { [.. "groundfloor"u8], 10, 1, "r" },

        // One character of 2, 3 and 4 bytes, U+0000, U+FFFD, which isn't a mistake here, and a byte order mark, which stays.
        { [.. "é"u8], 0, 2, "é" },
        { [.. "x界"u8], 1, 3, "界" },
        { [.. "😀x"u8], 0, 4, "😀" },
        { [0x61, 0, 0x62], 0, 3, "a\0b" },
        { [0xEF, 0xBF, 0xBD], 0, 3, "\uFFFD" },
        { [0xEF, 0xBB, 0xBF, 0x61], 0, 4, "\uFEFFa" },

        // The longest text, one that starts past 16 bits, and a length that is 0 in its low byte.
        { Letters(140_000), 0, 65_536, new string('a', 65_536) },
        { [.. Letters(140_000), .. "end"u8], 140_000, 3, "end" },
        { [.. Letters(300), .. "end"u8], 44, 256, new string('a', 256) },

        // An empty text has no bytes, so it may stand at the table's end.
        { [.. "ground"u8], 0, 0, "" },
        { [.. "ground"u8], 6, 0, "" },
        { [], 0, 0, "" },
    };

    /// <summary>Texts as bytes, a reference, the least length and the message.</summary>
    public static TheoryData<byte[], uint, uint, int, string> BadReferences => new()
    {
        { [.. "ground"u8], 0, 0, 1, "length 0, expected 1 to 65536" },
        { [.. "ground"u8], 0, 2, 3, "length 2, expected 3 to 65536" },
        { Letters(70_000), 0, 65_537, 0, "length 65537, expected 0 to 65536" },
        { [.. "ground"u8], 0, uint.MaxValue, 1, "length 4294967295, expected 1 to 65536" },
        { [.. "ground"u8], 0, 0x8000_0001, 1, "length 2147483649, expected 1 to 65536" },

        { [.. "ground"u8], 0, 7, 1, "length 7 from offset 0 ends at 7, expected at most 6, the size of the string table" },
        { [.. "ground"u8], 6, 1, 1, "length 1 from offset 6 ends at 7, expected at most 6, the size of the string table" },
        { [.. "ground"u8], 7, 0, 0, "length 0 from offset 7 ends at 7, expected at most 6, the size of the string table" },
        { Letters(140_000), 140_000, 1, 1, "length 1 from offset 140000 ends at 140001, expected at most 140000, the size of the string table" },

        // In 32 bits these ends are 0, 1 and a negative number.
        { [.. "ground"u8], uint.MaxValue, 1, 1, "length 1 from offset 4294967295 ends at 4294967296, expected at most 6, the size of the string table" },
        { [.. "ground"u8], uint.MaxValue, 2, 1, "length 2 from offset 4294967295 ends at 4294967297, expected at most 6, the size of the string table" },
        { [.. "ground"u8], int.MaxValue, 1, 1, "length 1 from offset 2147483647 ends at 2147483648, expected at most 6, the size of the string table" },

        // The first and the second half of é.
        { [.. "xé"u8], 0, 2, 1, "length 2 from offset 0 has bytes that aren\'t valid UTF-8" },
        { [.. "xé"u8], 2, 1, 1, "length 1 from offset 2 has bytes that aren\'t valid UTF-8" },

        // A / in two and in three bytes, the bytes of U+D800 and of U+DFFF, one past U+10FFFF, and a byte that never occurs.
        { [0xC0, 0xAF], 0, 2, 1, "length 2 from offset 0 has bytes that aren\'t valid UTF-8" },
        { [0xE0, 0x80, 0xAF], 0, 3, 1, "length 3 from offset 0 has bytes that aren\'t valid UTF-8" },
        { [0xED, 0xA0, 0x80], 0, 3, 1, "length 3 from offset 0 has bytes that aren\'t valid UTF-8" },
        { [0xED, 0xBF, 0xBF], 0, 3, 1, "length 3 from offset 0 has bytes that aren\'t valid UTF-8" },
        { [0xF4, 0x90, 0x80, 0x80], 0, 4, 1, "length 4 from offset 0 has bytes that aren\'t valid UTF-8" },
        { [0x61, 0xFF], 0, 2, 1, "length 2 from offset 0 has bytes that aren\'t valid UTF-8" },

        // Too long, and its range as well.
        { [.. "ground"u8], 7, 65_537, 1, "length 65537, expected 1 to 65536" },
        { [.. "ground"u8], 7, 0, 1, "length 0, expected 1 to 65536" },
    };

    // The reference is read in one piece with what follows it in a record.
    [Theory]
    [MemberData(nameof(ValidNames))]
    public void Read_ValidNames(byte[] texts, uint offset, uint length, string expected)
    {
        TilemapPayload payload = WithTexts(texts);
        TilemapStrings strings = new();

        string text = strings.Read(payload, [.. Pair(offset, length), 0xFF], expected.Length == 0 ? 0 : 1, _owner).Value;

        Assert.Equal(expected, text, StringComparer.Ordinal);
        Assert.Same(text, strings.Read(payload, Pair(offset, length), 0, _owner).Value);
    }

    // Enough texts for the table of texts to grow several times, each named again afterwards, and one name 10,000 times.
    [Fact]
    public void Read_ManyNames_GivesOneObjectForEach()
    {
        TilemapPayload payload = WithTexts([.. Enumerable.Range(0, 1_000).SelectMany(i => Encoding.UTF8.GetBytes($"name{i:000}"))]);
        TilemapStrings strings = new();
        string[] names = new string[1_000];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = strings.Read(payload, Pair(7 * (uint)i, 7), 1, _owner).Value;
        }

        for (int i = 0; i < names.Length; i++)
        {
            Assert.Equal($"name{i:000}", names[i]);
            Assert.Same(names[i], strings.Read(payload, Pair(7 * (uint)i, 7), 1, _owner).Value);
        }

        for (int i = 0; i < 10_000; i++)
        {
            Assert.Same(names[500], strings.Read(payload, Pair(3_500, 7), 1, _owner).Value);
        }
    }

    [Theory]
    [MemberData(nameof(BadReferences))]
    public void Read_BadReference_Fails(byte[] texts, uint offset, uint length, int minBytes, string message)
    {
        TilemapPayload payload = WithTexts(texts);

        AssertFails(message, new TilemapStrings().Read(payload, Pair(offset, length), minBytes, _owner));
    }

    [Fact]
    public void Read_KnownText_ChecksItsLeastLength()
    {
        TilemapPayload payload = WithTexts([.. "ground"u8]);
        TilemapStrings strings = new();
        Assert.Equal("gr", strings.Read(payload, Pair(0, 2), 1, _owner).Value);

        AssertFails("length 2, expected 3 to 65536", strings.Read(payload, Pair(0, 2), 3, _owner));
    }

    [Fact]
    public void Read_KnownText_DoesNotAllocate()
    {
        TilemapPayload payload = WithTexts([.. "ground"u8]);
        TilemapStrings strings = new();
        byte[] name = Pair(0, 6);
        byte[] empty = Pair(6, 0);

        // The first round decodes the text. The second one finds it, which takes first-use runtime work out of the window.
        int length = ReadBoth(strings, payload, name, empty) + ReadBoth(strings, payload, name, empty);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            length += ReadBoth(strings, payload, name, empty);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(6_012, length);

        static int ReadBoth(TilemapStrings strings, in TilemapPayload payload, byte[] name, byte[] empty) =>
            strings.Read(payload, name, 1, _owner).Value.Length + strings.Read(payload, empty, 0, _owner).Value.Length;
    }

    private static byte[] Letters(int count) => [.. Enumerable.Repeat((byte)'a', count)];

    // A map that has nothing but texts.
    private static TilemapPayload WithTexts(byte[] texts)
    {
        byte[] bytes = [.. new TilemapPayloadBuilder { Tilesets = [], Layers = [] }.Build(), .. texts];
        Replace(bytes, 92, 4, (uint)texts.Length);
        return new(bytes, TilemapHeader.Read(bytes).Value);
    }

    private static void AssertFails(string problem, Result<string> read) =>
        Assert.Equal(new Result<string>(new EngineError(ErrorKind.InvalidData, "map payload: layers[3].name: " + problem)).ToString(), read.ToString());
}
