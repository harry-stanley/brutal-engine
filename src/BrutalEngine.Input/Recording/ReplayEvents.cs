using System;
using BrutalEngine.Platform;

namespace BrutalEngine.Input.Recording;

/// <summary>
/// Makes batches of the platform out of the frames of an <see cref="InputRecording"/>, for a service that takes them as the
/// recorded one did (docs/design/input.md, section 7).
/// </summary>
/// <remarks>
/// A recording says only whether an event was one of the input window's. In a service with an input window, those get that
/// window and the others another one. In a service without, every window counts, so the others are left out, except for the
/// releases of keys and mouse buttons, which count from any window.
/// </remarks>
internal sealed class ReplayEvents
{
    // The least that a buffer can have.
    private const int MinEvents = 64;
    private const int MinTextBytes = 2048;

    private readonly PlatformEventBuffer _buffer;
    private readonly WindowId _inputWindow;
    private readonly WindowId _otherWindow;
    private readonly bool _hasOtherWindows;

    /// <summary>Allocates a buffer that has room for the largest frame.</summary>
    /// <param name="frames">All frames of the recording.</param>
    /// <param name="window">The service's input window, or default when every window is one.</param>
    internal ReplayEvents(RecordingFrames frames, WindowId window)
    {
        // The kinds of the window need one, so without an input window its events get the first id there can be.
        _hasOtherWindows = window != default;
        _inputWindow = _hasOtherWindows ? window : new(1);
        _otherWindow = new(_inputWindow.Value == 1 ? 2u : 1u);
        (int events, int textBytes) = (MinEvents, MinTextBytes);
        while (frames.MoveNext())
        {
            events = Math.Max(events, frames.Events.Length / RecordingFormat.EventSize);
            textBytes = Math.Max(textBytes, frames.Text.Length);
        }

        _buffer = new(events, textBytes);
    }

    /// <summary>Makes the batch of a frame.</summary>
    /// <param name="frame">The frame, one of the recording that this was made for.</param>
    /// <returns>The batch, which is valid until the next call.</returns>
    internal PlatformEventBatch BatchOf(scoped in RecordingFrames frame)
    {
        _buffer.Clear();
        for (int at = 0; at < frame.Events.Length; at += RecordingFormat.EventSize)
        {
            Add(new(frame.Events.Slice(at, RecordingFormat.EventSize)), frame.Text);
        }

        return _buffer.AsBatch();
    }

    // RecordingWriter.WriteEvent, the other way round.
    private void Add(ByteReader record, ReadOnlySpan<byte> texts)
    {
        var kind = (PlatformEventKind)record.ReadUInt16();
        _ = record.ReadUInt16(); // unused
        bool isFromInputWindow = record.ReadUInt32() == 0;
        if (!isFromInputWindow && !_hasOtherWindows && kind is not (PlatformEventKind.KeyUp or PlatformEventKind.MouseButtonUp))
        {
            return;
        }

        PlatformEventHeader header = new(kind, isFromInputWindow ? _inputWindow : _otherWindow, record.ReadInt64());
        switch (kind)
        {
            case PlatformEventKind.KeyDown or PlatformEventKind.KeyUp:
                var scancode = (Scancode)record.ReadUInt16();
                var modifiers = (KeyModifiers)record.ReadUInt16();
                _buffer.Add(PlatformEvent.CreateKey(header, new(scancode, new(record.ReadUInt32()), modifiers, record.ReadByte() != 0)));
                break;
            case PlatformEventKind.TextInput:
                _buffer.AddText(header.Window, header.Timestamp, texts.Slice((int)record.ReadUInt32(), (int)record.ReadUInt32()));
                break;
            case PlatformEventKind.MouseMotion:
                _buffer.Add(PlatformEvent.CreateMouseMotion(
                    header, new(record.ReadSingle(), record.ReadSingle(), record.ReadSingle(), record.ReadSingle(), (MouseButtons)record.ReadByte())));
                break;
            case PlatformEventKind.MouseButtonDown or PlatformEventKind.MouseButtonUp:
                var button = (MouseButton)record.ReadByte();
                byte clicks = record.ReadByte();
                _ = record.ReadUInt16(); // unused
                _buffer.Add(PlatformEvent.CreateMouseButton(header, new(button, clicks, record.ReadSingle(), record.ReadSingle())));
                break;
            case PlatformEventKind.MouseWheel:
                _buffer.Add(PlatformEvent.CreateMouseWheel(
                    header, new(record.ReadSingle(), record.ReadSingle(), record.ReadSingle(), record.ReadSingle())));
                break;
            default: // the window's kinds have only a header
                _buffer.Add(PlatformEvent.Create(header));
                break;
        }
    }
}
