using System;
using BrutalEngine.Platform;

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

    /// <summary>Where the start block's size is in the header.</summary>
    internal const int StartSizeOffset = 12;

    /// <summary>Where the map's hash is in the header.</summary>
    internal const int MapHashOffset = 16;

    /// <summary>Where the number of frames is in the header.</summary>
    internal const int FrameCountOffset = 48;

    /// <summary>The size of a SHA-256 hash: the map's, and the one over the whole recording at its end.</summary>
    internal const int HashSize = 32;

    /// <summary>The most players. More than one is reserved: no version writes or reads that yet.</summary>
    internal const int MaxPlayers = 8;

    /// <summary>The size of a held key in the start block.</summary>
    internal const int HeldKeySize = 8;

    /// <summary>The mouse buttons with a member, the only ones that can be held.</summary>
    internal const MouseButtons AllButtons =
        MouseButtons.Left | MouseButtons.Middle | MouseButtons.Right | MouseButtons.X1 | MouseButtons.X2;

    /// <summary>The size of a frame's header. The frame's events follow it, then its text.</summary>
    internal const int FrameHeaderSize = 24;

    /// <summary>Where the number of fixed steps is in a frame's header.</summary>
    internal const int FixedStepsOffset = 4;

    /// <summary>Where the frame's flags are in its header. Bit 0: batches were skipped before the frame.</summary>
    internal const int FrameFlagsOffset = 6;

    /// <summary>Where the number of bytes of text is in a frame's header.</summary>
    internal const int TextSizeOffset = 8;

    /// <summary>Where the frame's time is in its header.</summary>
    internal const int FrameDeltaOffset = 16;

    /// <summary>The size of an event.</summary>
    internal const int EventSize = 40;

    /// <summary>The most events in a frame.</summary>
    internal const int MaxFrameEvents = 65_536;

    /// <summary>The most bytes of text in a frame: 1 MiB.</summary>
    internal const int MaxFrameTextBytes = 1024 * 1024;

    /// <summary>The kind of a custom control's value, which is Input's own. Reserved: no version writes or reads it yet.</summary>
    internal const ushort CustomControlKind = 65_535;

    /// <summary>The first bytes of the header.</summary>
    internal static ReadOnlySpan<byte> Magic => "BEINPREC"u8;

    /// <summary>The size that the start block and each frame are padded to.</summary>
    /// <param name="size">The size without the padding.</param>
    /// <returns>The next multiple of 8, or the size itself when it is one.</returns>
    internal static long Pad(long size) => (size + 7) & ~7L;

    /// <summary>Whether events of a kind are recorded: those that <see cref="InputDevices"/> applies.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns><see langword="false"/> for a kind that leaves no trace in a recording.</returns>
    internal static bool IsRecorded(PlatformEventKind kind) =>
        kind is (>= PlatformEventKind.WindowRestored and <= PlatformEventKind.WindowMouseLeft)
            or (>= PlatformEventKind.KeyDown and <= PlatformEventKind.MouseWheel);
}
