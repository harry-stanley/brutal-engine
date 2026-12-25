using System;
using BrutalEngine.Audio.Streaming;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>A reader that needs none of its frames twice.</summary>
internal static class StreamRingReader
{
    /// <summary>Copies the next frames out of a ring and makes room for others.</summary>
    /// <returns>The frames copied.</returns>
    public static int Read(this StreamRing ring, Span<float> destination)
    {
        int frames = ring.Copy(destination);
        ring.Take(frames);
        return frames;
    }
}
