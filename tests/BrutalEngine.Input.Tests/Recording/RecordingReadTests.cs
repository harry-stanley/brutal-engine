using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// InputRecording.Read. Most rows change bytes of one recording, whose offsets are beside its parts below, and give it the
// right hash again. A change is written as offset:hex, and a message is compared as a whole.
public sealed partial class RecordingReadTests
{
    private const int HeaderAndHash = 96;
    private const int FirstFrame = 168;
    private const int HashOffset = 552;

    private static readonly byte[] _recording = Hashed(
    [
        .. "BEINPREC"u8,
        1, 0, 0, 0, // 8: version, 10: flags
        104, 0, 0, 0, // 12: the start block's length
        .. Enumerable.Range(0xA0, 32).Select(value => (byte)value), // 16: the map's hash
        2, 0, 0, 0, 0, 0, 0, 0, // 48: frames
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

        7, 0, 0, 0, 2, 0, 1, 0, // 168: events, 172: fixed steps, 174: flags
        4, 0, 0, 0, 0, 0, 0, 0, // 176: text, 180: the reserved key, 182: unused
        5, 0, 0, 0, 0, 0, 0, 0, // 184: delta
        .. Event(PlatformEventKind.KeyDown, 26, 0, 0x41, 0x20, 0x77, 0, 0, 0, 1), // 192, its payload at 208
        .. Event(PlatformEventKind.TextInput, 0, 0, 0, 0, 3), // 232, its offset at 248 and its length at 252
        .. Event(PlatformEventKind.MouseMotion, 0, 0, 0x80, 0x3F, 0, 0, 0, 0x40, 0, 0, 0, 0, 0, 0, 0, 0, 1), // 272
        .. Event(PlatformEventKind.MouseButtonDown, 1, 2, 0, 0, 0, 0, 0x80, 0x3F), // 312
        .. Event(PlatformEventKind.MouseWheel, 0, 0, 0, 0, 0, 0, 0x80, 0x3F), // 352
        .. Event(PlatformEventKind.TextInput, 3, 0, 0, 0, 1), // 392, its offset at 408 and its length at 412
        .. Event(PlatformEventKind.WindowFocusLost), // 432
        .. "néw"u8, 0, 0, 0, 0, // 472: n, 473: é, 475: w, 476: padding

        1, 0, 0, 0, 0, 0, 0, 0, // 480
        3, 0, 0, 0, 0, 0, 0, 0, // 488: text
        0, 0, 0, 0, 0, 0, 0, 0,
        .. Event(PlatformEventKind.TextInput, 0, 0, 0, 0, 3), // 504, its length at 524
        .. "xyz"u8, 0, 0, 0, 0, 0, // 544, 547: padding
    ]); // 552: the hash

    // The frames as steps/ticks/skipped/events/text.
    [Theory]
    [InlineData("empty")]
    [InlineData("start state")]
    [InlineData("16 contexts")]
    [InlineData("all keys held")]
    [InlineData("many bindings")]
    [InlineData("window kinds", "258/4886718345/True/5/")]
    [InlineData("input kinds", "0/0/False/8/néw")]
    [InlineData("kinds left out", "0/1/False/2/", "0/2/True/0/")]
    [InlineData("three frames", "772/3/True/1/", "65535/0/False/3/a😀", "0/9223372036854775807/False/0/")]
    [InlineData("most events", "0/0/False/65536/", "1/0/False/0/")]
    public void WrittenRecordings_ComeBack(string name, params string[] frames)
    {
        InputRecording written = RecordingWriterTests.Written(name);
        byte[] bytes = written.ToBytes();
        byte[] file = [.. bytes];

        InputRecording recording = InputRecording.Read(file).Value;

        // Its own bytes, whatever becomes of the file's.
        file.AsSpan().Clear();
        Assert.Equal(bytes, recording.ToBytes());
        Assert.Equal(frames.Length, recording.FrameCount);
        Assert.Equal(written.MapHash, recording.MapHash);
        int next = 64 + BitConverter.ToInt32(bytes, 12);
        RecordingFrames walked = recording.Frames;
        foreach (string expected in frames)
        {
            string[] parts = expected.Split('/');
            int events = int.Parse(parts[3], CultureInfo.InvariantCulture) * 40;
            Assert.True(walked.MoveNext());
            string frame = FormattableString.Invariant(
                $"{walked.FixedSteps}/{walked.FrameDelta.Ticks}/{walked.BatchesSkipped}/{walked.Events.Length / 40}/{Encoding.UTF8.GetString(walked.Text)}");
            Assert.Equal(expected, frame);
            Assert.Equal(bytes.AsSpan(next + 24, events), walked.Events);
            next += (24 + events + Encoding.UTF8.GetByteCount(parts[4]) + 7) / 8 * 8;
        }

        Assert.Equal(bytes.Length - 32, next);
        Assert.False(walked.MoveNext());
        Assert.False(walked.MoveNext());
        Assert.False(default(RecordingFrames).MoveNext());
    }

    // The hash is judged after the rest of the header and before anything else, so a damaged file is called that.
    [Theory]
    [InlineData("0:41 8:0200", true, "InvalidData: input recording: magic at offset 0: expected BEINPREC")]
    [InlineData("8:0200 10:01", true, "Unsupported: input recording: version at offset 8: 2, recorded by a newer engine")]
    [InlineData("8:0200", false, "Unsupported: input recording: version at offset 8: 2, recorded by a newer engine")]
    [InlineData("10:01 56:01", true, "InvalidData: input recording: header flags at offset 10: 1, expected 0")]
    [InlineData("56:01", false, "InvalidData: input recording: reserved byte at offset 56: 1, expected 0")]
    [InlineData("12:FF", false, "InvalidData: input recording: hash at offset 552: not that of the bytes before it, so the file is damaged")]
    [InlineData("66:41 68:41", true, "InvalidData: input recording: context name at offset 66: expected [a-z0-9][a-z0-9._-]{0,63}")]
    [InlineData("124:02 126:02", true, "Unsupported: input recording: player count at offset 124: 2, recorded by a newer engine")]
    [InlineData("12:70 161:01", true, "InvalidData: input recording: start block length at offset 12: 112, expected 104")]
    [InlineData("167:01 174:10", true, "InvalidData: input recording: padding at offset 167: 1, expected 0")]
    [InlineData("216:02 256:01", true, "InvalidData: input recording: key repeat at offset 216: 2, expected at most 1")]
    [InlineData("476:01 486:10", true, "InvalidData: input recording: padding at offset 476: 1, expected 0")]
    [InlineData("48:03 547:01", true, "InvalidData: input recording: padding at offset 547: 1, expected 0")]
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

    // In the input window, with the timestamp 0.
    private static byte[] Event(PlatformEventKind kind, params byte[] payload) =>
        [(byte)kind, .. new byte[15], .. payload, .. new byte[24 - payload.Length]];
}
