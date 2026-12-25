using System;
using System.Text.Unicode;
using BrutalEngine.Platform;

namespace BrutalEngine.Input.Recording;

// The frames, their events and their texts.
internal ref partial struct RecordingChecker
{
    // Of a frame's flags: bit 0 for skipped batches, and bits 1 to 3 for the capture.
    private const int FrameFlags = 0b1111;
    private const int CaptureFlags = 0b1110;

    private void CheckFrames()
    {
        _end = _bytes.Length - RecordingFormat.HashSize;
        ulong frames = 0;
        while (_next < _end && _error is null)
        {
            CheckFrame();
            frames++;
        }

        _next = RecordingFormat.FrameCountOffset;
        RequireEqual(UInt64("frame count"), frames);
    }

    private void CheckFrame()
    {
        int start = _next;
        long events = (long)start + RecordingFormat.FrameHeaderSize;
        _ = Fits(RecordingFormat.FrameHeaderSize, "frame header");
        uint count = UInt32("event count");
        RequireAtMost(count, Math.Min(RecordingFormat.MaxFrameEvents, (_end - events) / RecordingFormat.EventSize));
        _ = UInt16("fixed steps"); // any
        ushort flags = UInt16("frame flags");
        Require((flags & ~FrameFlags) == 0, flags, "bits 0 to 3 only");
        RequireKnown((flags & CaptureFlags) == 0, flags);
        uint textBytes = UInt32("text length");
        long texts = events + ((long)count * RecordingFormat.EventSize);
        RequireAtMost(textBytes, Math.Min(RecordingFormat.MaxFrameTextBytes, _end - texts));
        ushort reservedKey = UInt16("reserved key");
        RequireKnown(reservedKey == 0, reservedKey);
        RequireZero(sizeof(ushort), "unused byte");
        long delta = Int64("frame delta");
        Require(delta >= 0, delta, "0 or more ticks");

        long nextText = texts;
        for (uint i = 0; i < count && _error is null; i++)
        {
            CheckEvent(texts, texts + textBytes, ref nextText);
        }

        _next = start + RecordingFormat.TextSizeOffset;
        RequireEqual(UInt32("text length"), (uint)(nextText - texts));
        _next = (int)(texts + textBytes);
        RequireZero(RecordingFormat.Pad(_next) - _next, "padding");
    }

    // The frame's texts are from texts to textsEnd, and nextText is where the next event's has to be: behind the one before
    // it. So every byte of text is looked at once, whatever the events say.
    private void CheckEvent(long texts, long textsEnd, ref long nextText)
    {
        int end = _next + RecordingFormat.EventSize;
        ushort number = UInt16("event kind");
        var kind = (PlatformEventKind)number;
        RequireKnown(
            number != RecordingFormat.CustomControlKind && kind is < PlatformEventKind.GamepadAdded or > PlatformEventKind.GamepadAxisMotion,
            number);
        Require(RecordingFormat.IsRecorded(kind), number, "a kind that is recorded");
        RequireZero(sizeof(ushort), "unused byte");
        RequireAtMost(UInt32("window"), 1);
        _ = Int64("timestamp"); // any

        // What is only passed over can have any value: the platform passes on what it gets, and Input ignores what it can't
        // use.
        switch (kind)
        {
            case PlatformEventKind.KeyDown or PlatformEventKind.KeyUp:
                _next += 8; // scancode, modifiers, keycode
                RequireAtMost(Byte("key repeat"), 1);
                break;
            case PlatformEventKind.TextInput:
                RequireEqual(UInt32("text offset"), (uint)(nextText - texts));
                uint length = UInt32("event text length");
                RequireAtMost(length, textsEnd - nextText);
                int rest = _next;
                _next = (int)nextText;
                Require(Utf8.IsValid(Take(length, "text")), "not valid UTF-8 by itself");
                nextText = _next;
                _next = rest;
                break;
            case PlatformEventKind.MouseMotion:
                _next += 17; // position, delta, buttons
                break;
            case PlatformEventKind.MouseButtonDown or PlatformEventKind.MouseButtonUp:
                _next += 2; // button, clicks
                RequireZero(sizeof(ushort), "unused byte");
                _next += 8; // position
                break;
            case PlatformEventKind.MouseWheel:
                _next += 16; // amounts, position
                break;
            default: // the window's kinds have only a header
                break;
        }

        RequireZero(end - _next, "unused byte");
    }
}
