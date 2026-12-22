using System;

namespace BrutalEngine.Audio.Tests;

/// <summary>
/// Writes a cooked clip payload (<c>ACLP</c>) for the tests, from the table in docs/design/audio.md section 1. It shares
/// nothing with the reader under test, checks nothing and writes every field as given, so a test can break any of them.
/// </summary>
internal sealed record ClipPayloadWriter
{
    /// <summary>Offset 0, 2 bytes.</summary>
    public int Version { get; init; } = 1;

    /// <summary>Offset 2, 1 byte: 1 is <c>Int16</c>, 2 is <c>Float32</c>.</summary>
    public int SampleFormat { get; init; } = 1;

    /// <summary>Offset 3, 1 byte.</summary>
    public int Channels { get; init; } = 1;

    /// <summary>Offset 4, 4 bytes.</summary>
    public uint SampleRate { get; init; } = 48_000;

    /// <summary>Offset 8, 4 bytes.</summary>
    public uint FrameCount { get; init; } = 1;

    /// <summary>Offset 12, 4 bytes.</summary>
    public uint LoopStart { get; init; }

    /// <summary>Offset 16, 4 bytes.</summary>
    public uint Reserved { get; init; }

    /// <summary>Offset 20 to the end: the samples' bytes, already little-endian.</summary>
    public byte[] Samples { get; init; } = [];

    /// <summary>A valid <c>Int16</c> payload of the given interleaved samples, at 48,000 Hz with loop start 0.</summary>
    public static ClipPayloadWriter Int16(int channels, params short[] samples)
    {
        byte[] bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            bytes[i * 2] = (byte)samples[i];
            bytes[(i * 2) + 1] = (byte)(samples[i] >> 8);
        }

        return new() { SampleFormat = 1, Channels = channels, FrameCount = (uint)(samples.Length / channels), Samples = bytes };
    }

    /// <summary>A valid <c>Float32</c> payload of the given interleaved samples, at 48,000 Hz with loop start 0.</summary>
    public static ClipPayloadWriter Float32(int channels, params float[] samples)
    {
        byte[] bytes = new byte[samples.Length * 4];
        for (int i = 0; i < samples.Length; i++)
        {
            WriteUInt32(bytes, i * 4, BitConverter.SingleToUInt32Bits(samples[i]));
        }

        return new() { SampleFormat = 2, Channels = channels, FrameCount = (uint)(samples.Length / channels), Samples = bytes };
    }

    /// <summary>The payload's bytes: the 20-byte header, then the samples.</summary>
    public byte[] Write()
    {
        byte[] payload = new byte[20 + Samples.Length];
        payload[0] = (byte)Version;
        payload[1] = (byte)(Version >> 8);
        payload[2] = (byte)SampleFormat;
        payload[3] = (byte)Channels;
        WriteUInt32(payload, 4, SampleRate);
        WriteUInt32(payload, 8, FrameCount);
        WriteUInt32(payload, 12, LoopStart);
        WriteUInt32(payload, 16, Reserved);
        Samples.CopyTo(payload, 20);
        return payload;
    }

    private static void WriteUInt32(byte[] destination, int offset, uint value)
    {
        destination[offset] = (byte)value;
        destination[offset + 1] = (byte)(value >> 8);
        destination[offset + 2] = (byte)(value >> 16);
        destination[offset + 3] = (byte)(value >> 24);
    }
}
