using System;
using System.Buffers.Binary;
using BrutalEngine.Core;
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

    /// <summary>The state at the start. Allocates.</summary>
    internal RecordingStart Start => RecordingStart.Read(_bytes);

    /// <summary>The frames, from the first one on. Doesn't allocate.</summary>
    internal RecordingFrames Frames => new(_bytes);

    /// <summary>The frames from a later one on. Doesn't allocate.</summary>
    /// <param name="bytesLeft">The <see cref="RecordingFrames.BytesLeft"/> of the walk that goes on.</param>
    /// <returns>The frames.</returns>
    internal RecordingFrames FramesFrom(int bytesLeft) => new(_bytes, bytesLeft);

    /// <summary>The number of frames. Doesn't allocate.</summary>
    public long FrameCount => BinaryPrimitives.ReadInt64LittleEndian(_bytes.AsSpan(RecordingFormat.FrameCountOffset));

    /// <summary>
    /// The <see cref="InputMap.ContentHash"/> of the map that the service used, 32 bytes: only a map with the same content
    /// gives the recorded input the same meaning. Doesn't allocate.
    /// </summary>
    public ReadOnlySpan<byte> MapHash => _bytes.AsSpan(RecordingFormat.MapHashOffset, RecordingFormat.HashSize);

    /// <summary>
    /// Reads a recording from the bytes of a file. The file can come from anyone: a damaged or a hostile one is refused.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything that a recording says by itself is checked here. Whether it fits a service is up to
    /// <see cref="InputReplayer.Create"/>, which refuses one of another map (<see cref="MapHash"/>), one of a service with
    /// another <see cref="InputOptions.TextCapacityBytes"/>, and one with a binding to a control that this version doesn't know.
    /// </para>
    /// <para>
    /// The time grows with the length. Allocates a copy of the bytes once they are checked. Before that, only the player's
    /// bindings in the file, at most 1 MiB of text, and the message of a failure need memory.
    /// </para>
    /// </remarks>
    /// <param name="bytes">The whole file. Copied: it can change afterwards.</param>
    /// <returns>
    /// The recording, or the first failure, whose message names the value and its offset in the file. The checks go through the
    /// file from its start, but the hash at its end comes right after the header, so a damaged file is called that.
    /// <see cref="ErrorKind.Unsupported"/> when a newer version of the engine or of the game has recorded it: a higher
    /// version of the format or of the bindings, or something in it that this version can't replay (gamepads, custom
    /// controls, more than one player, input that the debug overlay kept from the game).
    /// <see cref="ErrorKind.InvalidData"/> for everything else.
    /// </returns>
    public static Result<InputRecording> Read(ReadOnlySpan<byte> bytes) =>
        RecordingChecker.FirstError(bytes) is { } error ? error : new InputRecording([.. bytes]);

    /// <summary>Copies the recording's bytes, for a file: the same bytes on every call. Allocates.</summary>
    /// <returns>The bytes, in a new array.</returns>
    public byte[] ToBytes() => [.. _bytes];
}
