using System;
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

/// <summary>The texts of a cooked map (docs/design/tilemaps.md, section 7).</summary>
public sealed class TilemapStringsTests
{
    private const ulong Seed = 0x5EED_1019;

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

    /// <summary>The size of the string table, references of an offset and a length, and the last one's message or none.</summary>
    public static TheoryData<int, uint[], string?> Sums => new()
    {
        // Exactly the table, in order, in reverse, and by texts that lie over each other.
        { 6, [0, 3, 3, 3], null },
        { 6, [3, 3, 0, 3], null },
        { 6, [0, 3, 0, 2, 0, 1], null },
        { 6, [0, 3, 1, 3], null },

        // One byte more: the same offset, the same length, the same end.
        { 6, [0, 6, 0, 1], "length 1 makes all different texts 7 bytes long, expected at most 6, the size of the string table" },
        { 6, [0, 2, 1, 2, 2, 3], "length 3 makes all different texts 7 bytes long, expected at most 6, the size of the string table" },
        { 6, [0, 5, 4, 2], "length 2 makes all different texts 7 bytes long, expected at most 6, the size of the string table" },
        { 6, [0, 6, 0, 5], "length 5 makes all different texts 11 bytes long, expected at most 6, the size of the string table" },

        // One that was read before adds nothing, nor does an empty one.
        { 6, [0, 3, 0, 3, 0, 3, 3, 3, 3, 3, 0, 3], null },
        { 6, [0, 6, 0, 0, 3, 0, 6, 0], null },
        { 6, [0, 0, 6, 0, 0, 6], null },

        // Past 8 and past 16 bits.
        { 300, [0, 255, 1, 45], null },
        { 300, [0, 257, 0, 1], null },
        { 300, [0, 255, 1, 46], "length 46 makes all different texts 301 bytes long, expected at most 300, the size of the string table" },
        { 140_000, [0, 65_536, 65_536, 65_536, 131_072, 8_928], null },
        { 140_000, [0, 65_536, 65_536, 65_536, 1, 8_929], "length 8929 makes all different texts 140001 bytes long, expected at most 140000, the size of the string table" },

        // Its range is wrong as well, which comes first.
        { 6, [0, 6, 1, 6], "length 6 from offset 1 ends at 7, expected at most 6, the size of the string table" },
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

    [Theory]
    [MemberData(nameof(Sums))]
    public void OverlappingTexts_Fail(int size, uint[] references, string? message)
    {
        TilemapPayload payload = WithTexts(Letters(size));
        TilemapStrings strings = new();
        Result<string> last = "";
        for (int i = 0; i < references.Length; i += 2)
        {
            Assert.True(last.IsSuccess, last.ToString());
            last = strings.Read(payload, Pair(references[i], references[i + 1]), 0, _owner);
        }

        if (message is null)
        {
            Assert.Equal((int)references[^1], last.Value.Length);
        }
        else
        {
            AssertFails(message, last);
        }
    }

    // C3 begins a character that never comes. A refused text doesn't count, and it isn't known afterwards.
    [Fact]
    public void Read_AfterARefusedText_GoesOn()
    {
        const string Broken = "length 1 from offset 0 has bytes that aren't valid UTF-8";
        TilemapPayload payload = WithTexts([0xC3, .. "abc"u8]);
        TilemapStrings strings = new();

        AssertFails(Broken, strings.Read(payload, Pair(0, 1), 1, _owner));
        AssertFails(Broken, strings.Read(payload, Pair(0, 1), 1, _owner));
        Assert.Equal("abc", strings.Read(payload, Pair(1, 3), 1, _owner).Value);

        // One byte is left: enough for the broken text, whose own mistake is named, and not for two bytes, whose sum is.
        AssertFails(Broken, strings.Read(payload, Pair(0, 1), 1, _owner));
        AssertFails("length 2 makes all different texts 5 bytes long, expected at most 4, the size of the string table", strings.Read(payload, Pair(0, 2), 1, _owner));
        Assert.Equal("a", strings.Read(payload, Pair(1, 1), 1, _owner).Value);
        AssertFails("length 1 makes all different texts 5 bytes long, expected at most 4, the size of the string table", strings.Read(payload, Pair(2, 1), 1, _owner));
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

    // A second reader, from the note: it keeps the accepted references in a set and decodes with an exception for bad bytes.
    [Fact]
    public void AnyReferences_AgreeWithTheNote()
    {
        byte[][] pieces = [[0x61], [0], [0xC3, 0xA9], [0xE7, 0x95, 0x8C], [0xF0, 0x9F, 0x98, 0x80], [0xC3], [0xFF], [0xED, 0xA0, 0x80]];
        UTF8Encoding strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        Dictionary<string, int> reached = [];
        for (uint stream = 0; stream < 20_000; stream++)
        {
            PCG pcg = new(stream, Seed);
            byte[] texts = [.. Enumerable.Range(0, Next(pcg, 7)).SelectMany(_ => pieces[Next(pcg, Next(pcg, 2) == 0 ? 2 : pieces.Length)])];
            TilemapPayload payload = WithTexts(texts);
            TilemapStrings strings = new();
            HashSet<(uint, uint)> known = [];
            long sum = 0;
            for (int i = 0; i < 12; i++)
            {
                uint offset = Next(pcg, 20) == 0 ? uint.MaxValue : (uint)Next(pcg, texts.Length + 2);
                uint length = Next(pcg, 20) == 0 ? uint.MaxValue - (uint)Next(pcg, 2) : (uint)Next(pcg, 5);
                int minBytes = Next(pcg, 2);

                Result<string> read = strings.Read(payload, Pair(offset, length), minBytes, _owner);

                string expected = Expected(offset, length, minBytes);
                reached[expected] = reached.GetValueOrDefault(expected) + 1;
                bool same = expected == "text"
                    ? read.TryGetValue(out string? text) && text == strict.GetString(texts, (int)offset, (int)length)
                    : read.TryGetError(out EngineError error) && error.Kind == ErrorKind.InvalidData && error.Message.Contains(expected, StringComparison.Ordinal);
                if (!same)
                {
                    throw new XunitException($"PCG stream {stream} (seed 0x{Seed:X}), reference {i} ({offset}, {length}): expected {expected}, got {read} for {Convert.ToHexString(texts)}");
                }

                if (expected == "text" && length > 0 && known.Add((offset, length)))
                {
                    sum += length;
                }
            }

            string Expected(uint offset, uint length, int minBytes)
            {
                if (length < minBytes || length > 65_536)
                {
                    return "expected " + minBytes;
                }

                if (offset + (long)length > texts.Length)
                {
                    return " ends at ";
                }

                if (length > 0 && !known.Contains((offset, length)) && sum + length > texts.Length)
                {
                    return " makes all ";
                }

                try
                {
                    _ = strict.GetString(texts, (int)offset, (int)length);
                    return "text";
                }
                catch (DecoderFallbackException)
                {
                    return "UTF-8";
                }
            }
        }

        string reach = string.Join(", ", reached);
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(reached.Count == 6 && reached.Values.Min() >= 1_000, reach);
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
