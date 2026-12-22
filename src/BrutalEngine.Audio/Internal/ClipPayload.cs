using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The checked header of a cooked clip payload, kind <c>ACLP</c> version 1 (docs/design/audio.md section 1, "The cooked
/// clip payload"): <see cref="Read"/> checks a whole payload, and <see cref="CopySamples"/> copies its samples out.
/// </summary>
/// <param name="Format">The sample rate and channel count, both in the range a clip supports.</param>
/// <param name="SampleFormat">How each sample is stored; always a defined format.</param>
/// <param name="SampleCount">The number of samples over all channels: at least 1, and a whole number of frames.</param>
/// <param name="LoopStartFrame">The frame a looping voice jumps back to; less than the frame count.</param>
/// <remarks>
/// The payload is little-endian and may start at any address, because it is a slice of a pack: fields and samples are
/// read byte-wise, never through a cast pointer. Immutable; any thread may use it.
/// </remarks>
internal readonly record struct ClipPayload(AudioFormat Format, AudioSampleFormat SampleFormat, int SampleCount, uint LoopStartFrame)
{
    // The header's size and its fields' offsets; Version is at 0.
    private const int HeaderSize = 20;
    private const int SampleFormatOffset = 2;
    private const int ChannelsOffset = 3;
    private const int SampleRateOffset = 4;
    private const int FrameCountOffset = 8;
    private const int LoopStartOffset = 12;
    private const int ReservedOffset = 16;

    private const int SupportedVersion = 1;
    private const int MaxChannels = 2;
    private const long MaxSampleBytes = 1L << 30;

    /// <summary>Checks a payload: its header in field order, then its length, then its samples.</summary>
    /// <param name="payload">The whole payload.</param>
    /// <returns>
    /// The header, or the first failed check's error, naming the field. The kinds and the order are the ones
    /// <see cref="AudioClip.Load"/> documents.
    /// </returns>
    internal static Result<ClipPayload> Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < HeaderSize)
        {
            return Fail(ErrorKind.InvalidData, $"length {payload.Length}, shorter than the {HeaderSize}-byte header");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        if (version == 0)
        {
            return Fail(ErrorKind.InvalidData, $"Version 0, expected {SupportedVersion}");
        }

        if (version > SupportedVersion)
        {
            return Fail(ErrorKind.Unsupported, $"Version {version}, newer than this engine reads ({SupportedVersion})");
        }

        var sampleFormat = (AudioSampleFormat)payload[SampleFormatOffset];
        if (sampleFormat is not (AudioSampleFormat.Int16 or AudioSampleFormat.Float32))
        {
            return Fail(ErrorKind.InvalidData, $"SampleFormat {payload[SampleFormatOffset]}, expected 1 (Int16) or 2 (Float32)");
        }

        byte channels = payload[ChannelsOffset];
        if (channels is 0 or > MaxChannels)
        {
            return Fail(channels == 0 ? ErrorKind.InvalidData : ErrorKind.Unsupported, $"Channels {channels}, expected 1 or {MaxChannels}");
        }

        uint sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(payload[SampleRateOffset..]);
        if (sampleRate is < AudioClip.MinSampleRate or > AudioClip.MaxSampleRate)
        {
            return Fail(
                ErrorKind.Unsupported,
                $"SampleRate {sampleRate}, expected {AudioClip.MinSampleRate} to {AudioClip.MaxSampleRate}");
        }

        uint frameCount = BinaryPrimitives.ReadUInt32LittleEndian(payload[FrameCountOffset..]);
        if (frameCount == 0)
        {
            return Fail(ErrorKind.InvalidData, $"FrameCount 0, expected at least 1");
        }

        // 64-bit: a frame count near the top of its range makes up to 2^35 bytes, which would wrap in 32 bits.
        int sampleSize = AudioClip.SampleSize(sampleFormat);
        long sampleBytes = (long)frameCount * channels * sampleSize;
        if (sampleBytes > MaxSampleBytes)
        {
            return Fail(ErrorKind.InvalidData, $"FrameCount {frameCount} makes {sampleBytes} bytes of samples, above the limit {MaxSampleBytes}");
        }

        uint loopStart = BinaryPrimitives.ReadUInt32LittleEndian(payload[LoopStartOffset..]);
        if (loopStart >= frameCount)
        {
            return Fail(ErrorKind.InvalidData, $"LoopStart {loopStart}, expected less than FrameCount {frameCount}");
        }

        uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(payload[ReservedOffset..]);
        if (reserved != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Reserved 0x{reserved:x8}, expected 0");
        }

        if (payload.Length != HeaderSize + sampleBytes)
        {
            return Fail(
                ErrorKind.InvalidData,
                $"length {payload.Length}, expected {HeaderSize + sampleBytes} ({frameCount} frames of {channels} x {sampleSize} bytes after the header)");
        }

        if (sampleFormat == AudioSampleFormat.Float32)
        {
            Result finite = CheckFinite(payload[HeaderSize..]);
            if (finite.TryGetError(out EngineError error))
            {
                return error;
            }
        }

        return new ClipPayload(new AudioFormat((int)sampleRate, channels), sampleFormat, (int)(sampleBytes / sampleSize), loopStart);
    }

    /// <summary>Copies the samples out of the payload this header was read from, in the host's byte order.</summary>
    /// <param name="payload">The payload given to <see cref="Read"/>.</param>
    /// <param name="destination">Where the samples go: exactly as many bytes, aligned for the sample type.</param>
    internal void CopySamples(ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        payload[HeaderSize..].CopyTo(destination);
        if (BitConverter.IsLittleEndian)
        {
            return;
        }

        // For a big-endian host, where the payload's little-endian samples must be swapped. Never run on a real one: every
        // host the engine is built and tested on is little-endian.
        if (SampleFormat == AudioSampleFormat.Int16)
        {
            Span<short> samples = MemoryMarshal.Cast<byte, short>(destination);
            BinaryPrimitives.ReverseEndianness(samples, samples);
        }
        else
        {
            Span<int> samples = MemoryMarshal.Cast<byte, int>(destination);
            BinaryPrimitives.ReverseEndianness(samples, samples);
        }
    }

    // The samples are counted over all channels, in payload order.
    private static Result CheckFinite(ReadOnlySpan<byte> samples)
    {
        for (int offset = 0; offset < samples.Length; offset += sizeof(float))
        {
            float sample = BinaryPrimitives.ReadSingleLittleEndian(samples[offset..]);
            if (!float.IsFinite(sample))
            {
                return Fail(ErrorKind.InvalidData, $"sample {offset / sizeof(float)} is {sample}, expected a finite value");
            }
        }

        return Result.Success;
    }

    private static EngineError Fail(ErrorKind kind, FormattableString detail) =>
        new(kind, string.Concat("clip payload: ", detail.ToString(CultureInfo.InvariantCulture)));
}
