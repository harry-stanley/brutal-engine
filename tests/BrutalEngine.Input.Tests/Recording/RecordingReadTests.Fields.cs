using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;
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
    // The start block's length, which is of its content and the padding.
    [InlineData("12:00", "context count at offset 64: 0 bytes left, expected 1")]
    [InlineData("12:60", "custom control count at offset 160: 0 bytes left, expected 1")]
    [InlineData("12:69", "start block length at offset 12: 105, expected at most 104")]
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
    [InlineData("88:32", "bindings at offset 73: user bindings JSON: version 2, written by a newer version of the game")]
    public void NewerFeatures_AreUnsupported(string changes, string message)
    {
        EngineError error = InputRecording.Read(Changed(changes)).Error;

        string reason = message.Contains("bindings", StringComparison.Ordinal) ? "" : ", recorded by a newer engine";
        Assert.Equal(new EngineError(ErrorKind.Unsupported, "input recording: " + message + reason), error);
    }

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
            new RecordingWriter(1024, new() { MapHash = new byte[32], Contexts = names, Bindings = new("m", []), TextCapacityBytes = 8192 })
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

    // Eight bytes more than its content and padding, all 0 and counted in its length.
    [Fact]
    public void StartBlock_HasNoSpareBytes()
    {
        byte[] content = [.. _recording[..168], .. new byte[8]];
        content[12] = 112;

        EngineError error = InputRecording.Read(Hashed(content)).Error;

        Assert.Equal(new EngineError(ErrorKind.InvalidData, "input recording: start block length at offset 12: 112, expected 104"), error);
    }

    // Until frames are read.
    [Fact]
    public void Frames_AreUnsupported()
    {
        byte[] content = [.. _recording[..168], .. new byte[24]];
        EngineError uncounted = InputRecording.Read(Hashed(content)).Error;
        content[48] = 1;
        EngineError counted = InputRecording.Read(Hashed(content)).Error;

        Assert.Equal(new EngineError(ErrorKind.InvalidData, "input recording: frame count at offset 48: 0, expected the number of frames"), uncounted);
        Assert.Equal(new EngineError(ErrorKind.Unsupported, "input recording: frame count at offset 48: 1, recorded by a newer engine"), counted);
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
