using System;
using System.Buffers.Binary;
using System.Globalization;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Streaming;

/// <summary>
/// The checked header of a cooked stream payload, kind <c>ASTM</c> version 1 (docs/design/audio.md section 5, "The cooked
/// stream payload").
/// </summary>
/// <param name="Codec">The format of the encoded bytes; one that the engine's backend can decode.</param>
/// <param name="Format">The sound's sample rate and channel count, both in the range a stream may have.</param>
/// <param name="FrameCount">How many frames one pass over the whole sound has; at least 1.</param>
/// <param name="LoopStartFrame">The frame a loop goes back to; less than <paramref name="FrameCount"/>.</param>
/// <param name="EncodedLength">How many encoded bytes follow the header: 1 to 128 MiB.</param>
/// <remarks>Immutable; any thread may use it.</remarks>
internal readonly record struct StreamPayloadHeader(
    AudioCodec Codec, AudioFormat Format, long FrameCount, long LoopStartFrame, int EncodedLength)
{
    /// <summary>The header's size in bytes.</summary>
    internal const int Size = 32;

    // The fields' offsets; Version is at 0.
    private const int CodecOffset = 2;
    private const int ChannelsOffset = 3;
    private const int SampleRateOffset = 4;
    private const int FrameCountOffset = 8;
    private const int LoopStartOffset = 16;
    private const int EncodedLengthOffset = 24;

    private const int SupportedVersion = 1;
    private const int MaxEncodedLength = 128 * 1_024 * 1_024;

    /// <summary>Checks a header, field by field in the order they lie in it. Never throws for a whole header.</summary>
    /// <param name="header">
    /// The payload's first <see cref="Size"/> bytes, little-endian, at any address. The caller checks that they are all there:
    /// fewer can throw.
    /// </param>
    /// <param name="codecs">What the backend can decode.</param>
    /// <returns>
    /// The header, or the first failed check's error, naming the field, its value and what is expected:
    /// <see cref="ErrorKind.Unsupported"/> for a version above 1, a codec, a channel count or a sample rate that this engine
    /// can't play, and <see cref="ErrorKind.InvalidData"/> for everything else.
    /// </returns>
    internal static Result<StreamPayloadHeader> Read(ReadOnlySpan<byte> header, AudioCodecs codecs)
    {
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(header);
        if (version == 0)
        {
            return Fail(ErrorKind.InvalidData, $"Version 0, expected {SupportedVersion}");
        }

        if (version > SupportedVersion)
        {
            return Fail(ErrorKind.Unsupported, $"Version {version}, newer than this engine reads ({SupportedVersion})");
        }

        var codec = (AudioCodec)header[CodecOffset];
        if (codec != AudioCodec.Vorbis)
        {
            return Fail(ErrorKind.Unsupported, $"Codec {header[CodecOffset]}, expected 1 (Vorbis)");
        }

        // Each flag has the value of its codec.
        if ((codecs & (AudioCodecs)codec) == 0)
        {
            return Fail(ErrorKind.Unsupported, $"Codec {header[CodecOffset]} ({codec}), which the audio backend can't decode");
        }

        byte channels = header[ChannelsOffset];
        if (channels is not (1 or 2))
        {
            return Fail(ErrorKind.Unsupported, $"Channels {channels}, expected 1 or 2");
        }

        uint sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(header[SampleRateOffset..]);
        if (sampleRate is < AudioClip.MinSampleRate or > AudioClip.MaxSampleRate)
        {
            return Fail(
                ErrorKind.Unsupported, $"SampleRate {sampleRate}, expected {AudioClip.MinSampleRate} to {AudioClip.MaxSampleRate}");
        }

        ulong frameCount = BinaryPrimitives.ReadUInt64LittleEndian(header[FrameCountOffset..]);
        if (frameCount is 0 or > long.MaxValue)
        {
            return Fail(ErrorKind.InvalidData, $"FrameCount {frameCount}, expected 1 to {long.MaxValue}");
        }

        ulong loopStart = BinaryPrimitives.ReadUInt64LittleEndian(header[LoopStartOffset..]);
        if (loopStart >= frameCount)
        {
            return Fail(ErrorKind.InvalidData, $"LoopStart {loopStart}, expected less than FrameCount {frameCount}");
        }

        ulong encodedLength = BinaryPrimitives.ReadUInt64LittleEndian(header[EncodedLengthOffset..]);
        if (encodedLength is 0 or > MaxEncodedLength)
        {
            return Fail(ErrorKind.InvalidData, $"EncodedLength {encodedLength}, expected 1 to {MaxEncodedLength}");
        }

        return new StreamPayloadHeader(
            codec, new AudioFormat((int)sampleRate, channels), (long)frameCount, (long)loopStart, (int)encodedLength);
    }

    /// <summary>Makes the error of a payload that can't be played.</summary>
    /// <param name="kind">Its kind.</param>
    /// <param name="detail">What is wrong, written the same way in every culture.</param>
    internal static EngineError Fail(ErrorKind kind, FormattableString detail) =>
        new(kind, string.Concat("stream payload: ", detail.ToString(CultureInfo.InvariantCulture)));
}
