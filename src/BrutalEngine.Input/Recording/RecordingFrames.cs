using System;
using System.Buffers.Binary;

namespace BrutalEngine.Input.Recording;

/// <summary>
/// Walks the frames of an <see cref="InputRecording"/>, the first one first. The bytes have been checked or come from the
/// writer, so it checks nothing. Allocates nothing. Its properties are those of the frame that the last
/// <see cref="MoveNext"/> went to, and mean nothing before the first call and after one that returned
/// <see langword="false"/>.
/// </summary>
internal ref struct RecordingFrames
{
    // From the next frame to the end of the last one.
    private ReadOnlySpan<byte> _rest;
    private ReadOnlySpan<byte> _header;

    /// <summary>Starts before the first frame.</summary>
    /// <param name="recording">The bytes of a whole, valid recording.</param>
    internal RecordingFrames(ReadOnlySpan<byte> recording)
    {
        int startSize = BinaryPrimitives.ReadInt32LittleEndian(recording[RecordingFormat.StartSizeOffset..]);
        _rest = recording[(RecordingFormat.HeaderSize + startSize)..^RecordingFormat.HashSize];
    }

    /// <summary>The frame's events, 40 bytes each, as the format's table has them.</summary>
    internal ReadOnlySpan<byte> Events { get; private set; }

    /// <summary>The texts of the frame's events, which name their parts of it: UTF-8, without the padding.</summary>
    internal ReadOnlySpan<byte> Text { get; private set; }

    /// <summary>The number of fixed steps that the frame made: 0 to 65,535.</summary>
    internal readonly int FixedSteps => BinaryPrimitives.ReadUInt16LittleEndian(_header[RecordingFormat.FixedStepsOffset..]);

    /// <summary>The frame's time, 0 or more.</summary>
    internal readonly TimeSpan FrameDelta => new(BinaryPrimitives.ReadInt64LittleEndian(_header[RecordingFormat.FrameDeltaOffset..]));

    /// <summary>Whether batches were skipped before the frame.</summary>
    internal readonly bool BatchesSkipped => (_header[RecordingFormat.FrameFlagsOffset] & 1) != 0;

    /// <summary>Goes to the next frame.</summary>
    /// <returns><see langword="false"/> when there is none.</returns>
    internal bool MoveNext()
    {
        if (_rest.IsEmpty)
        {
            return false;
        }

        _header = _rest[..RecordingFormat.FrameHeaderSize];
        int events = BinaryPrimitives.ReadInt32LittleEndian(_header) * RecordingFormat.EventSize;
        int text = BinaryPrimitives.ReadInt32LittleEndian(_header[RecordingFormat.TextSizeOffset..]);
        Events = _rest.Slice(RecordingFormat.FrameHeaderSize, events);
        Text = _rest.Slice(RecordingFormat.FrameHeaderSize + events, text);
        _rest = _rest[(int)RecordingFormat.Pad(RecordingFormat.FrameHeaderSize + events + text)..];
        return true;
    }
}
