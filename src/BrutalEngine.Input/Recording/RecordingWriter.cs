using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BrutalEngine.Platform;

namespace BrutalEngine.Input.Recording;

/// <summary>
/// Writes an <see cref="InputRecording"/> into a buffer that is allocated once (docs/design/input.md, section 7).
/// </summary>
/// <remarks>
/// A frame is written whole or not at all, so what has been written is a valid recording at any time. Not thread-safe. Only
/// the constructor and <see cref="ToRecording"/> allocate.
/// </remarks>
internal sealed class RecordingWriter
{
    // Everything from _used on is 0: a frame that doesn't fit writes nothing, and one that is taken back is cleared. So padding
    // needs no writing.
    private readonly byte[] _buffer;
    private int _used;

    // Where the last frame starts, or 0 before the first one and after one was taken back: the header is there.
    private int _lastFrame;
    private long _frameCount;

    /// <summary>Allocates the buffer and writes the start block.</summary>
    /// <param name="capacityBytes">The most bytes that the recording can have, its header and its hash included.</param>
    /// <param name="start">The state at the start. Not kept.</param>
    /// <exception cref="ArgumentException">The capacity is too small for a recording without a frame.</exception>
    internal RecordingWriter(int capacityBytes, in RecordingStart start)
    {
        ReadOnlySpan<byte> bindings = start.Bindings.ToJson();
        long needed = SizeOf(in start, bindings.Length);
        long size = needed - RecordingFormat.HeaderSize - RecordingFormat.HashSize;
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

    /// <summary>The number of frames.</summary>
    internal long FrameCount => _frameCount;

    /// <summary>The size of a recording without a frame: the smallest capacity that a writer can have.</summary>
    /// <param name="start">The state at the start.</param>
    /// <param name="bindingsBytes">The length of its bindings as JSON.</param>
    /// <returns>The size in bytes.</returns>
    internal static long SizeOf(in RecordingStart start, int bindingsBytes)
    {
        // Fixed sizes: the context count, the bindings' length, four bytes of options, the text capacity, the pointer, the
        // key count, the buttons and the two counts of what doesn't exist yet.
        long size = 1 + 4 + 4 + 4 + 8 + 2 + 3 + bindingsBytes + (8L * start.HeldKeys.Length);
        foreach (string context in start.Contexts)
        {
            size += 1 + context.Length;
        }

        return RecordingFormat.HeaderSize + RecordingFormat.Pad(size) + RecordingFormat.HashSize;
    }

    /// <summary>
    /// Adds a frame with those events of a batch that are recorded, in the batch's order. It has no fixed steps until
    /// <see cref="TrySetFixedSteps"/> gives it some.
    /// </summary>
    /// <param name="batch">The batch. Read here and not kept.</param>
    /// <param name="frameDelta">The frame's time.</param>
    /// <param name="window">The service's input window, or default when every window is one.</param>
    /// <param name="batchesSkipped">Whether batches were skipped before this one.</param>
    /// <returns>
    /// <see langword="false"/> when the frame doesn't fit, or has more than 65,536 such events or 1 MiB of text. Nothing has
    /// changed then, and a smaller frame may still fit.
    /// </returns>
    /// <exception cref="ArgumentException">An event's text isn't in the batch. Nothing has changed.</exception>
    internal bool TryAddFrame(PlatformEventBatch batch, TimeSpan frameDelta, WindowId window, bool batchesSkipped)
    {
        // Measured first, with every text that the second pass reads.
        long eventCount = 0;
        long textBytes = 0;
        foreach (ref readonly PlatformEvent platformEvent in batch.Events)
        {
            if (RecordingFormat.IsRecorded(platformEvent.Kind))
            {
                eventCount++;
                textBytes += TextOf(in batch, in platformEvent).Length;
            }
        }

        long size = RecordingFormat.Pad(RecordingFormat.FrameHeaderSize + (eventCount * RecordingFormat.EventSize) + textBytes);
        if (eventCount > RecordingFormat.MaxFrameEvents
            || textBytes > RecordingFormat.MaxFrameTextBytes
            || size > _buffer.Length - RecordingFormat.HashSize - _used)
        {
            return false;
        }

        ByteCursor frame = new(_buffer.AsSpan(_used, (int)size));
        frame.WriteUInt32((uint)eventCount);
        frame.WriteUInt16(0); // fixed steps
        frame.WriteUInt16(batchesSkipped ? (ushort)1 : (ushort)0);
        frame.WriteUInt32((uint)textBytes);
        frame.WriteUInt32(0); // the capture's reserved key, and 0
        frame.WriteInt64(frameDelta.Ticks);
        ByteCursor events = new(frame.Skip((int)eventCount * RecordingFormat.EventSize));
        uint textOffset = 0;
        foreach (ref readonly PlatformEvent platformEvent in batch.Events)
        {
            if (RecordingFormat.IsRecorded(platformEvent.Kind))
            {
                ReadOnlySpan<byte> text = TextOf(in batch, in platformEvent);
                WriteEvent(new(events.Skip(RecordingFormat.EventSize)), in platformEvent, window, textOffset, (uint)text.Length);
                frame.WriteBytes(text);
                textOffset += (uint)text.Length;
            }
        }

        _lastFrame = _used;
        _used += (int)size;
        _frameCount++;
        return true;
    }

    /// <summary>Gives the last frame its number of fixed steps, in place of the one it had.</summary>
    /// <param name="steps">The number.</param>
    /// <returns>
    /// <see langword="false"/> when there is no last frame, and for a number below 0 or above 65,535. Nothing has changed then.
    /// </returns>
    internal bool TrySetFixedSteps(int steps)
    {
        if (_lastFrame == 0 || steps is < 0 or > ushort.MaxValue)
        {
            return false;
        }

        new ByteCursor(_buffer.AsSpan(_lastFrame + RecordingFormat.FixedStepsOffset)).WriteUInt16((ushort)steps);
        return true;
    }

    /// <summary>
    /// Takes the last frame back, as if it had never been added. Only that one: until the next frame is added this does nothing,
    /// and <see cref="TrySetFixedSteps"/> returns <see langword="false"/>.
    /// </summary>
    internal void RemoveLastFrame()
    {
        if (_lastFrame == 0)
        {
            return;
        }

        _buffer.AsSpan(_lastFrame, _used - _lastFrame).Clear();
        _used = _lastFrame;
        _lastFrame = 0;
        _frameCount--;
    }

    /// <summary>Makes a recording of the frames so far. The writer can go on, and the recording doesn't change with it.</summary>
    /// <returns>The recording.</returns>
    internal InputRecording ToRecording()
    {
        new ByteCursor(_buffer.AsSpan(RecordingFormat.FrameCountOffset)).WriteInt64(_frameCount);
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

    private static void WriteEvent(ByteCursor record, in PlatformEvent platformEvent, WindowId window, uint textOffset, uint textLength)
    {
        record.WriteUInt16((ushort)platformEvent.Kind);
        record.WriteUInt16(0);
        record.WriteUInt32(IsFromInputWindow(platformEvent.Window, window) ? 0u : 1u);
        record.WriteInt64(platformEvent.Timestamp);
        switch (platformEvent.Kind)
        {
            case PlatformEventKind.KeyDown or PlatformEventKind.KeyUp:
                KeyEventData key = platformEvent.Key;
                record.WriteUInt16((ushort)key.Scancode);
                record.WriteUInt16((ushort)key.Modifiers);
                record.WriteUInt32(key.Keycode.Value);
                record.WriteFlag(key.IsRepeat);
                break;
            case PlatformEventKind.TextInput:
                record.WriteUInt32(textOffset);
                record.WriteUInt32(textLength);
                break;
            case PlatformEventKind.MouseMotion:
                MouseMotionData motion = platformEvent.MouseMotion;
                record.WriteSingle(motion.X);
                record.WriteSingle(motion.Y);
                record.WriteSingle(motion.DeltaX);
                record.WriteSingle(motion.DeltaY);
                record.WriteByte((byte)motion.Buttons);
                break;
            case PlatformEventKind.MouseButtonDown or PlatformEventKind.MouseButtonUp:
                MouseButtonData button = platformEvent.MouseButton;
                record.WriteByte((byte)button.Button);
                record.WriteByte(button.Clicks);
                record.WriteUInt16(0);
                record.WriteSingle(button.X);
                record.WriteSingle(button.Y);
                break;
            case PlatformEventKind.MouseWheel:
                MouseWheelData wheel = platformEvent.MouseWheel;
                record.WriteSingle(wheel.X);
                record.WriteSingle(wheel.Y);
                record.WriteSingle(wheel.MouseX);
                record.WriteSingle(wheel.MouseY);
                break;
            default: // the window's kinds have only a header
                break;
        }
    }

    // InputDevices' filter, which a replay relies on: an event it accepts has to be accepted again in a service with another
    // window. RecordingWriterTests compares the two.
    private static bool IsFromInputWindow(WindowId source, WindowId window) =>
        window == default || source == default || source == window;

    private static ReadOnlySpan<byte> TextOf(in PlatformEventBatch batch, in PlatformEvent platformEvent) =>
        platformEvent.Kind == PlatformEventKind.TextInput ? batch.GetText(in platformEvent) : default;
}
