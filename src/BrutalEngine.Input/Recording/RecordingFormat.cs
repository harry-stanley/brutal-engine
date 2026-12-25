using System;

namespace BrutalEngine.Input.Recording;

/// <summary>
/// The sizes and limits of the bytes of an <see cref="InputRecording"/>, version 1 (docs/design/input.md, section 7). All
/// numbers in them are little-endian, and every byte without a meaning is 0.
/// </summary>
internal static class RecordingFormat
{
    /// <summary>The version of the format.</summary>
    internal const ushort Version = 1;

    /// <summary>The header's size. The start block follows it.</summary>
    internal const int HeaderSize = 64;

    /// <summary>Where the map's hash is in the header.</summary>
    internal const int MapHashOffset = 16;

    /// <summary>Where the number of frames is in the header.</summary>
    internal const int FrameCountOffset = 48;

    /// <summary>The size of a SHA-256 hash: the map's, and the one over the whole recording at its end.</summary>
    internal const int HashSize = 32;

    /// <summary>The first bytes of the header.</summary>
    internal static ReadOnlySpan<byte> Magic => "BEINPREC"u8;

    /// <summary>The size that the start block and each frame are padded to.</summary>
    /// <param name="size">The size without the padding.</param>
    /// <returns>The next multiple of 8, or the size itself when it is one.</returns>
    internal static long Pad(long size) => (size + 7) & ~7L;
}
