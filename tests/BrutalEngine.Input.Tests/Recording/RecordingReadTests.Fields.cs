using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// One value of the recording at a time.
public sealed partial class RecordingReadTests
{
    [Theory]
    [InlineData("0:41", "magic at offset 0: expected BEINPREC")]
    [InlineData("7:44", "magic at offset 0: expected BEINPREC")]
    [InlineData("8:0000", "version at offset 8: 0, expected 1")]
    [InlineData("10:01", "header flags at offset 10: 1, expected 0")]
    [InlineData("11:80", "header flags at offset 11: 128, expected 0")]
    [InlineData("56:01", "reserved byte at offset 56: 1, expected 0")]
    [InlineData("63:01", "reserved byte at offset 63: 1, expected 0")]
    // The start block's length, which is of its content and the padding, and has 488 bytes left.
    [InlineData("12:00", "context count at offset 64: 0 bytes left, expected 1")]
    [InlineData("12:60", "custom control count at offset 160: 0 bytes left, expected 1")]
    [InlineData("12:69", "start block length at offset 12: 105, expected 104")]
    [InlineData("12:E801", "start block length at offset 12: 488, expected 104")]
    [InlineData("12:E901", "start block length at offset 12: 489, expected at most 488")]
    [InlineData("12:68000100", "start block length at offset 12: 65640, expected at most 488")]
    // Contexts.
    [InlineData("64:11", "context count at offset 64: 17, expected at most 16")]
    [InlineData("65:00", "context name at offset 66: expected [a-z0-9][a-z0-9._-]{0,63}")]
    [InlineData("67:64", "context name at offset 68: expected [a-z0-9][a-z0-9._-]{0,63}")]
    [InlineData("67:65", "context name length at offset 67: 101, expected at most 100")]
    [InlineData("68:61", "context name at offset 68: there twice, expected each context once")]
    // Bindings, whose own messages count lines and columns.
    [InlineData("69:5F", "bindings at offset 73: user bindings JSON: malformed JSON, or nested deeper than 32 levels (line 5, column 2)")]
    [InlineData("69:60", "bindings length at offset 69: 96, expected at most 95")]
    [InlineData("69:33000100", "bindings length at offset 69: 65587, expected at most 95")]
    [InlineData("101:41", "bindings at offset 73: user bindings JSON: map: 'A' doesn't match [a-z0-9][a-z0-9._-]{0,63}")]
    // Options.
    [InlineData("124:00", "player count at offset 124: 0, expected 1 to 8")]
    [InlineData("124:09", "player count at offset 124: 9, expected 1 to 8")]
    [InlineData("125:01", "keyboard player at offset 125: 1, expected a number below the player count")]
    [InlineData("126:02", "gamepad assignment at offset 126: 2, expected at most 1")]
    [InlineData("127:08", "start flags at offset 127: 8, expected bits 0 to 2 only")]
    [InlineData("127:84", "start flags at offset 127: 132, expected bits 0 to 2 only")]
    [InlineData("128:0000", "text capacity at offset 128: 0, expected 1024 to 1048576")]
    [InlineData("132:0000C07F", "mouse x at offset 132: NaN, expected a finite number")]
    [InlineData("132:0000807F", "mouse x at offset 132: Infinity, expected a finite number")]
    [InlineData("136:0000C07F", "mouse y at offset 136: NaN, expected a finite number")]
    [InlineData("136:000080FF", "mouse y at offset 136: -Infinity, expected a finite number")]
    // Held keys, for which 26 bytes are left.
    [InlineData("140:03", "custom control count at offset 168: 0 bytes left, expected 1")]
    [InlineData("140:04", "held key count at offset 140: 4, expected at most 3")]
    [InlineData("140:0201", "held key count at offset 140: 258, expected at most 3")]
    [InlineData("142:0000", "held scancode at offset 142: 0, expected 1 to 511")]
    [InlineData("150:0002", "held scancode at offset 150: 512, expected 1 to 511")]
    [InlineData("150:1A00", "held scancode at offset 150: 26, expected each key once")]
    [InlineData("144:01", "unused byte at offset 144: 1, expected 0")]
    [InlineData("153:01", "unused byte at offset 153: 1, expected 0")]
    [InlineData("158:20", "held buttons at offset 158: 32, expected bits of buttons with a member only")]
    [InlineData("158:81", "held buttons at offset 158: 129, expected bits of buttons with a member only")]
    [InlineData("161:01", "padding at offset 161: 1, expected 0")]
    [InlineData("167:FF", "padding at offset 167: 255, expected 0")]
    // The number of frames.
    [InlineData("48:01", "frame count at offset 48: 1, expected 2")]
    [InlineData("48:03", "frame count at offset 48: 3, expected 2")]
    [InlineData("52:01", "frame count at offset 48: 4294967298, expected 2")]
    [InlineData("55:80", "frame count at offset 48: 9223372036854775810, expected 2")]
    // A frame's header. 360 bytes are left for its events, and 80 for its text.
    [InlineData("168:0A", "event count at offset 168: 10, expected at most 9")]
    [InlineData("168:07000100", "event count at offset 168: 65543, expected at most 9")]
    [InlineData("174:10", "frame flags at offset 174: 16, expected bits 0 to 3 only")]
    [InlineData("175:80", "frame flags at offset 174: 32769, expected bits 0 to 3 only")]
    [InlineData("174:12", "frame flags at offset 174: 18, expected bits 0 to 3 only")]
    [InlineData("176:51", "text length at offset 176: 81, expected at most 80")]
    [InlineData("176:04000100", "text length at offset 176: 65540, expected at most 80")]
    [InlineData("182:01", "unused byte at offset 182: 1, expected 0")]
    [InlineData("183:01", "unused byte at offset 183: 1, expected 0")]
    [InlineData("184:FFFFFFFFFFFFFFFF", "frame delta at offset 184: -1, expected 0 or more ticks")]
    [InlineData("191:80", "frame delta at offset 184: -9223372036854775803, expected 0 or more ticks")]
    [InlineData("476:01", "padding at offset 476: 1, expected 0")]
    [InlineData("479:01", "padding at offset 479: 1, expected 0")]
    // What every event has, and the bytes that its kind doesn't use.
    [InlineData("194:01", "unused byte at offset 194: 1, expected 0")]
    [InlineData("195:01", "unused byte at offset 195: 1, expected 0")]
    [InlineData("196:02", "window at offset 196: 2, expected at most 1")]
    [InlineData("199:01", "window at offset 196: 16777216, expected at most 1")]
    [InlineData("216:02", "key repeat at offset 216: 2, expected at most 1")]
    [InlineData("192:14 216:02", "key repeat at offset 216: 2, expected at most 1")]
    [InlineData("217:01", "unused byte at offset 217: 1, expected 0")]
    [InlineData("231:01", "unused byte at offset 231: 1, expected 0")]
    [InlineData("256:01", "unused byte at offset 256: 1, expected 0")]
    [InlineData("271:01", "unused byte at offset 271: 1, expected 0")]
    [InlineData("305:01", "unused byte at offset 305: 1, expected 0")]
    [InlineData("330:01", "unused byte at offset 330: 1, expected 0")]
    [InlineData("331:01", "unused byte at offset 331: 1, expected 0")]
    [InlineData("312:18 330:01", "unused byte at offset 330: 1, expected 0")]
    [InlineData("340:01", "unused byte at offset 340: 1, expected 0")]
    [InlineData("384:01", "unused byte at offset 384: 1, expected 0")]
    [InlineData("448:01", "unused byte at offset 448: 1, expected 0")]
    [InlineData("471:01", "unused byte at offset 471: 1, expected 0")]
    // Texts: né and w. Overlapping, a gap, too long, one that ends inside é, not UTF-8, and text that no event uses.
    [InlineData("248:01", "text offset at offset 248: 1, expected 0")]
    [InlineData("408:02", "text offset at offset 408: 2, expected 3")]
    [InlineData("408:04", "text offset at offset 408: 4, expected 3")]
    [InlineData("410:01", "text offset at offset 408: 65539, expected 3")]
    [InlineData("252:05", "event text length at offset 252: 5, expected at most 4")]
    [InlineData("252:03000100", "event text length at offset 252: 65539, expected at most 4")]
    [InlineData("412:02", "event text length at offset 412: 2, expected at most 1")]
    [InlineData("252:02 408:02 412:02", "text at offset 472: not valid UTF-8 by itself")]
    [InlineData("474:41", "text at offset 472: not valid UTF-8 by itself")]
    [InlineData("475:FF", "text at offset 475: not valid UTF-8 by itself")]
    [InlineData("412:00", "text length at offset 176: 4, expected 3")]
    [InlineData("176:05", "text length at offset 176: 5, expected 4")]
    [InlineData("480:00", "text length at offset 488: 3, expected 0")]
    public void BrokenField_NamesItsOffset(string changes, string message) =>
        Assert.Equal(new EngineError(ErrorKind.InvalidData, "input recording: " + message), InputRecording.Read(Changed(changes)).Error);

    // The first and the last value of each range, and any value where the platform passes on what it gets.
    [Theory]
    [InlineData("127:00")]
    [InlineData("128:00040000")]
    [InlineData("128:00001000")]
    [InlineData("132:FFFF7F7FFFFF7FFF")]
    [InlineData("132:0000008001000000")]
    [InlineData("142:0100 150:FF01")]
    [InlineData("146:FFFFFFFF")]
    [InlineData("158:1F")]
    [InlineData("158:00")]
    [InlineData("172:FFFF 174:00")]
    [InlineData("184:0000000000000000")]
    [InlineData("184:FFFFFFFFFFFFFF7F")]
    [InlineData("192:14 196:01")]
    [InlineData("200:FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF00")]
    [InlineData("288:0000C07F0000807F000080FFFFFFFFFFFF")]
    [InlineData("312:18 328:FFFF")]
    [InlineData("332:FFFFFFFFFFFFFFFF")]
    [InlineData("368:FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF")]
    public void AllowedValues_AreRead(string changes)
    {
        byte[] bytes = Changed(changes);

        Assert.Equal(bytes, InputRecording.Read(bytes).Value.ToBytes());
    }

    [Theory]
    [InlineData("8:0200", "version at offset 8: 2")]
    [InlineData("8:FFFF", "version at offset 8: 65535")]
    [InlineData("8:0001", "version at offset 8: 256")]
    [InlineData("124:02", "player count at offset 124: 2")]
    [InlineData("124:08", "player count at offset 124: 8")]
    [InlineData("126:01", "gamepad assignment at offset 126: 1")]
    [InlineData("127:04", "start flags at offset 127: 4")]
    [InlineData("159:01", "gamepad count at offset 159: 1")]
    [InlineData("159:FF", "gamepad count at offset 159: 255")]
    [InlineData("160:01", "custom control count at offset 160: 1")]
    [InlineData("174:02", "frame flags at offset 174: 2")]
    [InlineData("174:04", "frame flags at offset 174: 4")]
    [InlineData("174:09", "frame flags at offset 174: 9")]
    [InlineData("180:0100", "reserved key at offset 180: 1")]
    [InlineData("180:0001", "reserved key at offset 180: 256")]
    [InlineData("88:32", "bindings at offset 73: user bindings JSON: version 2, written by a newer version of the game")]
    public void NewerFeatures_AreUnsupported(string changes, string message)
    {
        EngineError error = InputRecording.Read(Changed(changes)).Error;

        string reason = message.Contains("bindings", StringComparison.Ordinal) ? "" : ", recorded by a newer engine";
        Assert.Equal(new EngineError(ErrorKind.Unsupported, "input recording: " + message + reason), error);
    }

    // The window's lost focus is given every kind. Its payload is all zero, so a text's offset is wrong there.
    [Fact]
    public void Kinds_AreThoseOfTheWriter()
    {
        int[] kinds = [.. Enumerable.Range(0, 600), 32_768 + 19, 65_534, 65_535];
        foreach (int kind in kinds)
        {
            Result<InputRecording> result = InputRecording.Read(Changed(FormattableString.Invariant($"432:{(byte)kind:X2}{kind >> 8:X2}")));

            string expected = kind switch
            {
                (>= 30 and <= 35) or 65_535 => FormattableString.Invariant(
                    $"Unsupported: input recording: event kind at offset 432: {kind}, recorded by a newer engine"),
                21 => "InvalidData: input recording: text offset at offset 448: 0, expected 4",
                (>= 11 and <= 15) or (>= 19 and <= 25) => "",
                _ => FormattableString.Invariant(
                    $"InvalidData: input recording: event kind at offset 432: {kind}, expected a kind that is recorded"),
            };
            Assert.Equal((kind, expected), (kind, result.IsSuccess ? "" : result.Error.ToString()));
        }
    }

    // The platform's buttons, so that one that it gets later can be held in a recording too.
    [Fact]
    public void HeldButtons_AreAllThatHaveAMember() =>
        Assert.Equal(RecordingFormat.AllButtons, Enum.GetValues<MouseButtons>().Aggregate((all, button) => all | button));

    // The grammar and the range of the real map and the real options.
    [Fact]
    public void Names_AreThoseOfAMap()
    {
        for (int value = 0; value <= byte.MaxValue; value++)
        {
            bool isRead = InputRecording.Read(Changed(FormattableString.Invariant($"66:{value:X2}"))).IsSuccess;

            // The second context is b.
            Assert.Equal((value, value != 'b' && InputMapRules.IsName(((char)value).ToString())), (value, isRead));
        }

        string[] longest = [new('a', 64), new string('a', 63) + "b"];
        string[] tooLong = [new('a', 65)];
        string[] apart = ["a", "b", "a"];
        Assert.True(InputRecording.Read(WithContexts(longest)).IsSuccess);
        Assert.Contains("context name at offset 66: expected [a-z", InputRecording.Read(WithContexts(tooLong)).Error.Message, StringComparison.Ordinal);
        Assert.Contains("context name at offset 70: there twice", InputRecording.Read(WithContexts(apart)).Error.Message, StringComparison.Ordinal);

        static byte[] WithContexts(string[] names) =>
            new RecordingWriter(1024, new() { MapHash = new byte[32], Contexts = names, BindingsJson = new UserBindings("m", []).ToJson(), TextCapacityBytes = 8192 })
                .ToRecording().ToBytes();
    }

    // Each key once, also with others between, and the last of them again.
    [Theory]
    [InlineData(new[] { 26, 400, 26 }, "held scancode at offset 158: 26, expected each key once")]
    [InlineData(new[] { 26, 400, 4, 400 }, "held scancode at offset 166: 400, expected each key once")]
    [InlineData(new[] { 26, 400, 4 }, null)]
    public void HeldKeys_AreThereOnce(int[] scancodes, string? message)
    {
        byte[] keys = [.. scancodes.SelectMany(scancode => (byte[])[(byte)scancode, (byte)(scancode >> 8), 0, 0, 0, 0, 0, 0])];
        byte[] content = [.. _recording[..140], (byte)scancodes.Length, 0, .. keys, 0, 0, 0];
        content = [.. content, .. new byte[(8 - (content.Length % 8)) % 8]];
        content[12] = (byte)(content.Length - 64);
        content[48] = 0; // no frames

        Result<InputRecording> result = InputRecording.Read(Hashed(content));

        Assert.Equal(message is null, result.IsSuccess);
        Assert.Equal(message is null ? null : "InvalidData: input recording: " + message, result.IsSuccess ? null : result.Error.ToString());
    }

    [Theory]
    [InlineData(1023)]
    [InlineData(1024)]
    [InlineData(1_048_576)]
    [InlineData(1_048_577)]
    public void TextCapacity_IsThatOfTheOptions(int capacity)
    {
        InputMap map = InputMap.Create(new() { Name = "m", Contexts = [new() { Name = "c" }] }).Value;
        bool isAllowed = Record.Exception(() => new InputService(new() { Map = map, TextCapacityBytes = capacity })) is null;
        string bytes = Convert.ToHexString(BitConverter.GetBytes(capacity));

        Assert.Equal(isAllowed, InputRecording.Read(Changed("128:" + bytes)).IsSuccess);
    }

    // One frame behind the start block, with the events and the bytes of text that it says.
    [Theory]
    [InlineData(65_536, 0, "")]
    [InlineData(65_537, 0, "event count at offset 168: 65537, expected at most 65536")]
    [InlineData(1, 1_048_576, "")]
    [InlineData(1, 1_048_577, "text length at offset 176: 1048577, expected at most 1048576")]
    public void FrameLimits(int events, int textBytes, string message)
    {
        byte[] header = [.. _recording[..FirstFrame], .. BitConverter.GetBytes(events), 0, 0, 0, 0, .. BitConverter.GetBytes(textBytes), .. new byte[12]];
        header[48] = 1;
        byte[] text = Event(PlatformEventKind.TextInput, [0, 0, 0, 0, .. BitConverter.GetBytes(textBytes)]);
        byte[] others = [.. Enumerable.Repeat(Event(PlatformEventKind.WindowRestored), events - 1).SelectMany(bytes => bytes)];

        Result<InputRecording> result = InputRecording.Read(Hashed([.. header, .. text, .. others, .. new byte[(textBytes + 7) / 8 * 8]]));

        Assert.Equal(message, result.IsSuccess ? "" : result.Error.Message["input recording: ".Length..]);
    }

    // The first bytes of the recording, and zeroes after them when there are more, with a right hash behind them.
    [Theory]
    [InlineData(64, "start block length at offset 12: 104, expected at most 0")]
    [InlineData(68, "start block length at offset 12: 104, expected at most 4")]
    [InlineData(167, "start block length at offset 12: 104, expected at most 103")]
    [InlineData(168, "frame count at offset 48: 2, expected 0")]
    [InlineData(191, "frame header at offset 168: 23 bytes left, expected 24")]
    [InlineData(192, "event count at offset 168: 7, expected at most 0")]
    [InlineData(471, "event count at offset 168: 7, expected at most 6")]
    [InlineData(472, "text length at offset 176: 4, expected at most 0")]
    [InlineData(476, "padding at offset 476: 0 bytes left, expected 4")]
    [InlineData(479, "padding at offset 476: 3 bytes left, expected 4")]
    [InlineData(480, "frame count at offset 48: 2, expected 1")]
    [InlineData(544, "text length at offset 488: 3, expected at most 0")]
    [InlineData(551, "padding at offset 547: 4 bytes left, expected 5")]
    [InlineData(553, "frame header at offset 552: 1 bytes left, expected 24")]
    [InlineData(576, "frame count at offset 48: 2, expected 3")]
    public void WrongLength_Fails(int length, string message)
    {
        byte[] content = [.. _recording[..HashOffset], .. new byte[24]];

        EngineError error = InputRecording.Read(Hashed(content[..length])).Error;

        Assert.Equal(new EngineError(ErrorKind.InvalidData, "input recording: " + message), error);
    }

    // Eight bytes more than its content and padding, all 0 and counted in its length.
    [Fact]
    public void StartBlock_HasNoSpareBytes()
    {
        byte[] content = [.. _recording[..168], .. new byte[8]];
        content[12] = 112;

        EngineError error = InputRecording.Read(Hashed(content)).Error;

        Assert.Equal(new EngineError(ErrorKind.InvalidData, "input recording: start block length at offset 12: 112, expected 104"), error);
    }

    [Fact]
    public void EveryShorterFile_IsRefused()
    {
        for (int length = 0; length < _recording.Length; length++)
        {
            EngineError cut = InputRecording.Read(_recording.AsSpan(0, length)).Error;

            string expected = length < HeaderAndHash
                ? FormattableString.Invariant($"header and hash at offset 0: {length} bytes left, expected 96")
                : FormattableString.Invariant($"hash at offset {length - 32}: not that of the bytes before it, so the file is damaged");
            Assert.Equal(new EngineError(ErrorKind.InvalidData, "input recording: " + expected), cut);
        }
    }
}
