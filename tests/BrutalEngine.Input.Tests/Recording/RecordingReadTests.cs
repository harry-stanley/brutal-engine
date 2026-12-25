using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// InputRecording.Read. Most rows change bytes of one recording, whose offsets are beside its parts below, and give it the
// right hash again. A change is written as offset:hex, and a message is compared as a whole.
public sealed partial class RecordingReadTests
{
    private const int HeaderAndHash = 96;

    private static readonly byte[] _recording = Hashed(
    [
        .. "BEINPREC"u8,
        1, 0, 0, 0, // 8: version, 10: flags
        104, 0, 0, 0, // 12: the start block's length
        .. Enumerable.Range(0xA0, 32).Select(value => (byte)value), // 16: the map's hash
        0, 0, 0, 0, 0, 0, 0, 0, // 48: frames
        0, 0, 0, 0, 0, 0, 0, 0, // 56: reserved

        2, // 64: contexts
        1, (byte)'a', 1, (byte)'b', // 65 and 67: lengths, 66 and 68: names
        51, 0, 0, 0, // 69: the bindings' length
        .. "{\n  \"version\": 1,\n  \"map\": \"m\",\n  \"overrides\": []\n}"u8, // 73, its version at 88 and its map at 101
        1, 0, 0, 3, // 124: players, 125: the keyboard's, 126: assignment, 127: flags
        0x00, 0x20, 0, 0, // 128: text capacity
        0x00, 0x00, 0xC0, 0x3F, 0x00, 0x00, 0x10, 0xC0, // 132 and 136: mouse
        2, 0, // 140: held keys
        26, 0, 0, 0, 0x77, 0, 0, 0, // 142
        0x90, 0x01, 0, 0, 0x51, 0, 0, 0x40, // 150
        0x11, 0, 0, // 158: buttons, 159: gamepads, 160: custom controls
        0, 0, 0, 0, 0, 0, 0, // 161: padding
    ]); // 168: the hash

    // The hash is judged after the rest of the header and before anything else, so a damaged file is called that.
    [Theory]
    [InlineData("0:41 8:0200", true, "InvalidData: input recording: magic at offset 0: expected BEINPREC")]
    [InlineData("8:0200 10:01", true, "Unsupported: input recording: version at offset 8: 2, recorded by a newer engine")]
    [InlineData("8:0200", false, "Unsupported: input recording: version at offset 8: 2, recorded by a newer engine")]
    [InlineData("10:01 56:01", true, "InvalidData: input recording: header flags at offset 10: 1, expected 0")]
    [InlineData("56:01", false, "InvalidData: input recording: reserved byte at offset 56: 1, expected 0")]
    [InlineData("66:41 68:41", true, "InvalidData: input recording: context name at offset 66: expected [a-z0-9][a-z0-9._-]{0,63}")]
    [InlineData("124:02 126:02", true, "Unsupported: input recording: player count at offset 124: 2, recorded by a newer engine")]
    public void SeveralFailures_TheFirstIsReturned(string changes, bool isHashed, string error) =>
        Assert.Equal(error, InputRecording.Read(Changed(changes, isHashed)).Error.ToString());

    [Fact]
    public void ChangedByte_IsRefused()
    {
        byte[] bytes = [.. _recording];
        for (int i = 0; i < bytes.Length; i++)
        {
            for (int change = 1; change <= byte.MaxValue; change++)
            {
                bytes[i] ^= (byte)change;
                bool isRead = InputRecording.Read(bytes).IsSuccess;
                bytes[i] ^= (byte)change;
                Assert.False(isRead, FormattableString.Invariant($"byte {i} changed by {change}"));
            }
        }

        Assert.True(InputRecording.Read(bytes).IsSuccess);
    }

    // The recording with some of its bytes changed, each change as offset:hex, and with the hash of the new bytes.
    private static byte[] Changed(string changes, bool isHashed = true)
    {
        byte[] bytes = [.. _recording];
        foreach (string change in changes.Split(' '))
        {
            string[] parts = change.Split(':');
            Convert.FromHexString(parts[1]).CopyTo(bytes, int.Parse(parts[0], CultureInfo.InvariantCulture));
        }

        return isHashed ? Hashed(bytes[..^32]) : bytes;
    }

    private static byte[] Hashed(byte[] content) => [.. content, .. SHA256.HashData(content)];
}
