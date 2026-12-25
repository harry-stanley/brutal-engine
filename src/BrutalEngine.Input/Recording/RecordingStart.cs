using System;
using System.Numerics;
using System.Text;
using BrutalEngine.Platform;

namespace BrutalEngine.Input.Recording;

/// <summary>
/// The state of an input service when a recording starts: what goes into the header and the start block
/// (docs/design/input.md, section 7). Checks nothing: <see cref="InputService.StartRecording"/> refuses the only state that
/// couldn't be read back, too many changed bindings.
/// </summary>
internal readonly ref struct RecordingStart
{
    /// <summary>The <see cref="InputMap.ContentHash"/> of the service's map, 32 bytes.</summary>
    internal required ReadOnlySpan<byte> MapHash { get; init; }

    /// <summary>The names of the contexts on the stack, the bottom one first: at most 16.</summary>
    internal ReadOnlySpan<string> Contexts { get; init; }

    /// <summary>What the player changed in the map's bindings, as <see cref="UserBindings.ToJson"/> writes it.</summary>
    internal required ReadOnlySpan<byte> BindingsJson { get; init; }

    /// <summary>Whether the input window has the focus.</summary>
    internal bool IsFocused { get; init; }

    /// <summary>Whether the pointer is in the input window.</summary>
    internal bool IsInWindow { get; init; }

    /// <summary><see cref="InputOptions.TextCapacityBytes"/>.</summary>
    internal int TextCapacityBytes { get; init; }

    /// <summary>The pointer's position.</summary>
    internal Vector2 MousePosition { get; init; }

    /// <summary>The held keys, each once.</summary>
    internal ReadOnlySpan<HeldKey> HeldKeys { get; init; }

    /// <summary>The held mouse buttons.</summary>
    internal MouseButtons HeldButtons { get; init; }

    /// <summary>Reads the state back. Allocates the names and the keys.</summary>
    /// <param name="recording">The bytes of a whole, valid recording. The hash and the bindings are parts of them.</param>
    /// <returns>The state.</returns>
    internal static RecordingStart Read(ReadOnlySpan<byte> recording)
    {
        // As RecordingWriter.WriteStart has it.
        ByteReader block = new(recording[RecordingFormat.HeaderSize..]);
        string[] contexts = new string[block.ReadByte()];
        foreach (ref string context in contexts.AsSpan())
        {
            context = Encoding.ASCII.GetString(block.ReadBytes(block.ReadByte()));
        }

        ReadOnlySpan<byte> bindings = block.ReadBytes((int)block.ReadUInt32());
        _ = block.ReadBytes(3); // the players and the gamepads' assignment, which can have only one value yet
        byte flags = block.ReadByte();
        int textCapacity = (int)block.ReadUInt32();
        Vector2 position = new(block.ReadSingle(), block.ReadSingle());
        var keys = new HeldKey[block.ReadUInt16()];
        foreach (ref HeldKey key in keys.AsSpan())
        {
            var scancode = (Scancode)block.ReadUInt16();
            _ = block.ReadUInt16(); // unused
            key = new(scancode, new(block.ReadUInt32()));
        }

        return new()
        {
            MapHash = recording.Slice(RecordingFormat.MapHashOffset, RecordingFormat.HashSize),
            Contexts = contexts,
            BindingsJson = bindings,
            IsFocused = (flags & 1) != 0,
            IsInWindow = (flags & 2) != 0,
            TextCapacityBytes = textCapacity,
            MousePosition = position,
            HeldKeys = keys,
            HeldButtons = (MouseButtons)block.ReadByte(),
        };
    }
}
