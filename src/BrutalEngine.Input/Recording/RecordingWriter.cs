using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BrutalEngine.Input.Recording;

/// <summary>
/// Writes an <see cref="InputRecording"/> into a buffer that is allocated once (docs/design/input.md, section 7).
/// </summary>
/// <remarks>
/// Frames come later: so far it writes a recording without one. Not thread-safe. The constructor and
/// <see cref="ToRecording"/> allocate.
/// </remarks>
internal sealed class RecordingWriter
{
    // Everything from _used on is 0, so padding needs no writing.
    private readonly byte[] _buffer;
    private readonly int _used;

    /// <summary>Allocates the buffer and writes the start block.</summary>
    /// <param name="capacityBytes">The most bytes that the recording can have, its header and its hash included.</param>
    /// <param name="start">The state at the start. Not kept.</param>
    /// <exception cref="ArgumentException">The capacity is too small for a recording without a frame.</exception>
    internal RecordingWriter(int capacityBytes, in RecordingStart start)
    {
        // Fixed sizes: the context count, the bindings' length, four bytes of options, the text capacity, the pointer, the
        // key count, the buttons and the two counts of what doesn't exist yet.
        ReadOnlySpan<byte> bindings = start.Bindings.ToJson();
        long size = 1 + 4 + 4 + 4 + 8 + 2 + 3 + bindings.Length + (8L * start.HeldKeys.Length);
        foreach (string context in start.Contexts)
        {
            size += 1 + context.Length;
        }

        size = RecordingFormat.Pad(size);
        long needed = RecordingFormat.HeaderSize + size + RecordingFormat.HashSize;
        if (needed > capacityBytes)
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The capacity is {capacityBytes} bytes, and the recording takes {needed} without a frame."),
                nameof(capacityBytes));
        }

        _buffer = new byte[capacityBytes];
        _used = RecordingFormat.HeaderSize + (int)size;
        ByteCursor header = new(_buffer.AsSpan(0, RecordingFormat.HeaderSize));
        header.WriteBytes(RecordingFormat.Magic);
        header.WriteUInt16(RecordingFormat.Version);
        header.WriteUInt16(0); // flags
        header.WriteUInt32((uint)size);
        header.WriteBytes(start.MapHash);
        WriteStart(new(_buffer.AsSpan(RecordingFormat.HeaderSize, (int)size)), in start, bindings);
    }

    /// <summary>Makes a recording of what has been written, with its hash.</summary>
    /// <returns>The recording.</returns>
    internal InputRecording ToRecording()
    {
        byte[] bytes = new byte[_used + RecordingFormat.HashSize];
        _buffer.AsSpan(0, _used).CopyTo(bytes);
        _ = SHA256.HashData(bytes.AsSpan(0, _used), bytes.AsSpan(_used));
        return new InputRecording(bytes);
    }

    private static void WriteStart(ByteCursor block, in RecordingStart start, ReadOnlySpan<byte> bindings)
    {
        block.WriteByte((byte)start.Contexts.Length);
        foreach (string context in start.Contexts)
        {
            // A byte for each character: names are ASCII, at most 64 long.
            block.WriteByte((byte)context.Length);
            _ = Encoding.ASCII.GetBytes(context, block.Skip(context.Length));
        }

        block.WriteUInt32((uint)bindings.Length);
        block.WriteBytes(bindings);
        block.WriteByte(1); // players
        block.WriteByte(0); // the keyboard-and-mouse player
        block.WriteByte(0); // GamepadAssignment
        block.WriteByte((byte)((start.IsFocused ? 1 : 0) | (start.IsInWindow ? 2 : 0)));
        block.WriteUInt32((uint)start.TextCapacityBytes);
        block.WriteSingle(start.MousePosition.X);
        block.WriteSingle(start.MousePosition.Y);
        block.WriteUInt16((ushort)start.HeldKeys.Length);
        foreach (HeldKey key in start.HeldKeys)
        {
            block.WriteUInt16((ushort)key.Scancode);
            block.WriteUInt16(0);
            block.WriteUInt32(key.Keycode.Value);
        }

        block.WriteByte((byte)start.HeldButtons);
        block.WriteUInt16(0); // no gamepads and no custom controls
    }
}
