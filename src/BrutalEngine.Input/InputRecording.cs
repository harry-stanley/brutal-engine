using System;
using System.Buffers.Binary;
using BrutalEngine.Input.Recording;

namespace BrutalEngine.Input;

/// <summary>
/// An input recording: what the input service of a game was given over a stretch of play, as the bytes of a file.
/// </summary>
/// <remarks>
/// <para>
/// It holds the state at the start (the contexts, the player's bindings, what was held, the pointer) and, for each frame,
/// the events that input uses, the frame's time and its number of fixed steps. The input map isn't in it, only the map's
/// hash. The format is in docs/design/input.md, section 7.
/// </para>
/// <para>
/// It holds every key that was pressed and all text that was entered, passwords and chat included: tell players so before
/// they send one in.
/// </para>
/// <para>Immutable and safe to use from any thread. There is nothing to dispose.</para>
/// </remarks>
public sealed class InputRecording
{
    private readonly byte[] _bytes;

    /// <summary>Makes a recording from the bytes of a whole, valid file.</summary>
    /// <param name="bytes">The bytes. Kept: the caller gives them away.</param>
    internal InputRecording(byte[] bytes) => _bytes = bytes;

    /// <summary>The number of frames. Doesn't allocate.</summary>
    public long FrameCount => BinaryPrimitives.ReadInt64LittleEndian(_bytes.AsSpan(RecordingFormat.FrameCountOffset));

    /// <summary>
    /// The <see cref="InputMap.ContentHash"/> of the map that the service used, 32 bytes: only a map with the same content
    /// gives the recorded input the same meaning. Doesn't allocate.
    /// </summary>
    public ReadOnlySpan<byte> MapHash => _bytes.AsSpan(RecordingFormat.MapHashOffset, RecordingFormat.HashSize);

    /// <summary>Copies the recording's bytes, for a file: the same bytes on every call. Allocates.</summary>
    /// <returns>The bytes, in a new array.</returns>
    public byte[] ToBytes() => [.. _bytes];
}
