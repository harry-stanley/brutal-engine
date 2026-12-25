using System;
using BrutalEngine.Audio.Streaming;
using BrutalEngine.Core;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>Which headers of a cooked stream payload are read, and what is said of the others.</summary>
public sealed class StreamPayloadHeaderTests
{
    private const ulong MaxEncoded = 134_217_728;

    private static readonly StreamPayloadWriter _valid = new() { FrameCount = 1_000, LoopStart = 10 };

    // Both sides of every limit. A row without a kind is read; one with a kind is refused, and the message starts with the
    // field and its value.
    public static TheoryData<string, ulong, ErrorKind?, string> Fields => new()
    {
        { "Version", 0, ErrorKind.InvalidData, "Version 0, expected 1" },
        { "Version", 1, null, "" },
        { "Version", 2, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)" },
        // The low byte alone would read as 0 and as 1.
        { "Version", 256, ErrorKind.Unsupported, "Version 256, newer than" },
        { "Version", 257, ErrorKind.Unsupported, "Version 257, newer than" },
        { "Codec", 0, ErrorKind.Unsupported, "Codec 0, expected 1 (Vorbis)" },
        { "Codec", 1, null, "" },
        { "Codec", 2, ErrorKind.Unsupported, "Codec 2, expected 1 (Vorbis)" },
        // As flags these have the backend's codec in them.
        { "Codec", 3, ErrorKind.Unsupported, "Codec 3, expected 1 (Vorbis)" },
        { "Codec", 255, ErrorKind.Unsupported, "Codec 255, expected 1 (Vorbis)" },
        { "Channels", 0, ErrorKind.Unsupported, "Channels 0, expected 1 or 2" },
        { "Channels", 1, null, "" },
        { "Channels", 2, null, "" },
        { "Channels", 3, ErrorKind.Unsupported, "Channels 3, expected 1 or 2" },
        { "SampleRate", 7_999, ErrorKind.Unsupported, "SampleRate 7999, expected 8000 to 192000" },
        { "SampleRate", 8_000, null, "" },
        { "SampleRate", 192_000, null, "" },
        { "SampleRate", 192_001, ErrorKind.Unsupported, "SampleRate 192001, expected 8000 to 192000" },
        { "SampleRate", uint.MaxValue, ErrorKind.Unsupported, "SampleRate 4294967295, expected" },
        { "FrameCount", 0, ErrorKind.InvalidData, "FrameCount 0, expected 1 to 9223372036854775807" },
        { "FrameCount", 11, null, "" },
        { "FrameCount", 0x1122_3344_5566_7788, null, "" },
        { "FrameCount", long.MaxValue, null, "" },
        { "FrameCount", 1ul << 63, ErrorKind.InvalidData, "FrameCount 9223372036854775808, expected 1 to 9223372036854775807" },
        { "FrameCount", ulong.MaxValue, ErrorKind.InvalidData, "FrameCount 18446744073709551615, expected" },
        { "LoopStart", 0, null, "" },
        { "LoopStart", 999, null, "" },
        { "LoopStart", 1_000, ErrorKind.InvalidData, "LoopStart 1000, expected less than FrameCount 1000" },
        // The low 32 bits alone would read as 1.
        { "LoopStart", (1ul << 32) + 1, ErrorKind.InvalidData, "LoopStart 4294967297, expected less than FrameCount 1000" },
        { "LoopStart", ulong.MaxValue, ErrorKind.InvalidData, "LoopStart 18446744073709551615, expected less than FrameCount 1000" },
        { "EncodedLength", 0, ErrorKind.InvalidData, "EncodedLength 0, expected 1 to 134217728" },
        { "EncodedLength", 1, null, "" },
        { "EncodedLength", 0x0123_4567, null, "" },
        { "EncodedLength", MaxEncoded, null, "" },
        { "EncodedLength", MaxEncoded + 1, ErrorKind.InvalidData, "EncodedLength 134217729, expected 1 to 134217728" },
        // The low 32 bits alone would read as 1.
        { "EncodedLength", (1ul << 32) + 1, ErrorKind.InvalidData, "EncodedLength 4294967297, expected" },
        { "EncodedLength", ulong.MaxValue, ErrorKind.InvalidData, "EncodedLength 18446744073709551615, expected" },
    };

    [Theory]
    [MemberData(nameof(Fields))]
    public void BrokenField_NamesIt(string field, ulong value, ErrorKind? kind, string message)
    {
        StreamPayloadWriter payload = With(_valid, field, value);

        Result<StreamPayloadHeader> read = Read(payload, AudioCodecs.Vorbis);

        if (kind is ErrorKind expected)
        {
            Assert.True(read.TryGetError(out EngineError error));
            Assert.Equal(expected, error.Kind);
            Assert.StartsWith("stream payload: " + message, error.Message, StringComparison.Ordinal);
            return;
        }

        Assert.Equal(
            new StreamPayloadHeader(
                AudioCodec.Vorbis,
                new AudioFormat((int)payload.SampleRate, payload.Channels),
                (long)payload.FrameCount,
                (long)payload.LoopStart,
                (int)(payload.EncodedLength ?? 8)),
            read.Value);
    }

    // Each field is broken together with the one behind it, so the first of the two is named.
    [Theory]
    [InlineData("Version", "Codec")]
    [InlineData("Codec", "Channels")]
    [InlineData("Channels", "SampleRate")]
    [InlineData("SampleRate", "FrameCount")]
    [InlineData("FrameCount", "LoopStart")]
    [InlineData("LoopStart", "EncodedLength")]
    public void TwoBrokenFields_NameTheFirst(string first, string second)
    {
        StreamPayloadWriter payload = With(With(_valid, second, Broken(second)), first, Broken(first));

        Assert.True(Read(payload, AudioCodecs.Vorbis).TryGetError(out EngineError error));
        Assert.StartsWith($"stream payload: {first} ", error.Message, StringComparison.Ordinal);

        static ulong Broken(string field) => field == "LoopStart" ? 5_000ul : 0;
    }

    [Fact]
    public void LastLoopStartOfTheLongestSound_IsKept()
    {
        StreamPayloadHeader header = Read(
            _valid with { FrameCount = long.MaxValue, LoopStart = long.MaxValue - 1 }, AudioCodecs.Vorbis).Value;

        Assert.Equal((long.MaxValue, long.MaxValue - 1), (header.FrameCount, header.LoopStartFrame));
    }

    // The second set is a backend's that decodes only a codec this engine doesn't know.
    [Theory]
    [InlineData(AudioCodecs.None)]
    [InlineData((AudioCodecs)2)]
    public void CodecTheBackendLacks_IsUnsupported(AudioCodecs codecs)
    {
        Assert.True(Read(_valid with { Channels = 9 }, codecs).TryGetError(out EngineError error));

        Assert.Equal(
            new EngineError(ErrorKind.Unsupported, "stream payload: Codec 1 (Vorbis), which the audio backend can't decode"), error);
    }

    [Fact]
    public void BrokenVersion_CountsBeforeTheBackendsCodecs()
    {
        Assert.True(Read(_valid with { Version = 0 }, AudioCodecs.None).TryGetError(out EngineError error));

        Assert.Equal(new EngineError(ErrorKind.InvalidData, "stream payload: Version 0, expected 1"), error);
    }

    [Fact]
    public void AnyBytes_NeverThrow()
    {
        // Random bytes hardly get past the version, so half the headers are valid ones with a few bytes changed.
        Gen.OneOf(Gen.Byte.Array[32], Changed(_valid.Write()[..32])).Sample(bytes =>
        {
            Result<StreamPayloadHeader> read = StreamPayloadHeader.Read(bytes, AudioCodecs.Vorbis);
            if (read.TryGetError(out EngineError error))
            {
                return error.Kind is ErrorKind.InvalidData or ErrorKind.Unsupported
                    && error.Message.StartsWith("stream payload: ", StringComparison.Ordinal);
            }

            StreamPayloadHeader header = read.Value;
            return header.Format is { SampleRate: >= 8_000 and <= 192_000, Channels: 1 or 2 }
                && header.FrameCount > header.LoopStartFrame
                && header.LoopStartFrame >= 0
                && header.EncodedLength is >= 1 and <= 134_217_728;
        });
    }

    /// <summary>Makes copies of a payload with up to 4 bytes changed.</summary>
    internal static Gen<byte[]> Changed(byte[] valid) => Gen.Select(Gen.Int[0, valid.Length - 1], Gen.Byte).Array[0, 4].Select(changes =>
    {
        byte[] bytes = [.. valid];
        foreach ((int at, byte value) in changes)
        {
            bytes[at] = value;
        }

        return bytes;
    });

    private static Result<StreamPayloadHeader> Read(StreamPayloadWriter payload, AudioCodecs codecs) =>
        StreamPayloadHeader.Read(payload.Write().AsSpan(0, 32), codecs);

    private static StreamPayloadWriter With(StreamPayloadWriter payload, string field, ulong value) => field switch
    {
        "Version" => payload with { Version = checked((ushort)value) },
        "Codec" => payload with { Codec = checked((byte)value) },
        "Channels" => payload with { Channels = checked((byte)value) },
        "SampleRate" => payload with { SampleRate = checked((uint)value) },
        "FrameCount" => payload with { FrameCount = value },
        "LoopStart" => payload with { LoopStart = value },
        "EncodedLength" => payload with { EncodedLength = value },
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "No such field."),
    };
}
