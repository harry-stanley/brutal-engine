namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>
/// Writes a cooked stream payload (<c>ASTM</c>) for the tests, from the table in docs/design/audio.md section 5. It shares
/// nothing with the reader under test, checks nothing and writes every field as given, so a test can break any of them.
/// </summary>
internal sealed record StreamPayloadWriter
{
    /// <summary>Offset 0, 2 bytes.</summary>
    public ushort Version { get; init; } = 1;

    /// <summary>Offset 2, 1 byte: 1 is Ogg Vorbis.</summary>
    public byte Codec { get; init; } = 1;

    /// <summary>Offset 3, 1 byte.</summary>
    public byte Channels { get; init; } = 2;

    /// <summary>Offset 4, 4 bytes.</summary>
    public uint SampleRate { get; init; } = 48_000;

    /// <summary>Offset 8, 8 bytes.</summary>
    public ulong FrameCount { get; init; } = 1;

    /// <summary>Offset 16, 8 bytes.</summary>
    public ulong LoopStart { get; init; }

    /// <summary>Offset 24, 8 bytes; without a value the length of <see cref="Encoded"/>.</summary>
    public ulong? EncodedLength { get; init; }

    /// <summary>Offset 32 to the end.</summary>
    public byte[] Encoded { get; init; } = [3, 1, 4, 1, 5, 9, 2, 6];

    /// <summary>The payload's bytes.</summary>
    public byte[] Write()
    {
        byte[] payload = new byte[32 + Encoded.Length];
        Put(0, 2, Version);
        Put(2, 1, Codec);
        Put(3, 1, Channels);
        Put(4, 4, SampleRate);
        Put(8, 8, FrameCount);
        Put(16, 8, LoopStart);
        Put(24, 8, EncodedLength ?? (ulong)Encoded.Length);
        Encoded.CopyTo(payload, 32);
        return payload;

        void Put(int offset, int size, ulong value)
        {
            for (int i = 0; i < size; i++)
            {
                payload[offset + i] = (byte)(value >> (8 * i));
            }
        }
    }
}
