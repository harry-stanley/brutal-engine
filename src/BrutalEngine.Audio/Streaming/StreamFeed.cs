using System;
using System.Globalization;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Audio.Streaming;

/// <summary>
/// One stream of the <see cref="StreamWorker"/>: calls its source, fills its ring, and keeps what the source throws from the
/// other streams (docs/design/audio.md section 5).
/// </summary>
/// <remarks>
/// Only the stream thread calls the members, except the constructor, <see cref="Release"/> and <see cref="IsReleased"/>.
/// Allocates nothing itself, except for a failure.
/// </remarks>
internal sealed class StreamFeed
{
    private const int MaxReadFrames = 4_096;

    // With fewer free frames than this no read is worth its call.
    private const int MinFreeFrames = 1_024;

    private const int MaxMessageLength = 1_024;

    // The range of an AudioFormat's sample rate.
    private const int MinSampleRate = 8_000;
    private const int MaxSampleRate = 192_000;

    private readonly IAudioStreamSource _source;
    private readonly AudioStreamStart _start;
    private readonly StreamRing _ring;
    private readonly ManagedRing<StreamEventEntry> _failures;
    private readonly LogCategory _log;

    // 0 until the source has started.
    private int _channels;
    private bool _isDone;
    private volatile bool _isReleased;

    /// <summary>Gets a source ready to be taken over. Calls none of its members.</summary>
    /// <param name="source">The source; disposed by <see cref="DisposeSource()"/>.</param>
    /// <param name="start">What the source is started with.</param>
    /// <param name="ring">The ring to fill, which nothing has been written to.</param>
    /// <param name="failures">Where a failure goes.</param>
    /// <param name="log">Where an exception from the source's disposal goes.</param>
    internal StreamFeed(
        IAudioStreamSource source,
        in AudioStreamStart start,
        StreamRing ring,
        ManagedRing<StreamEventEntry> failures,
        LogCategory log)
    {
        _source = source;
        _start = start;
        _ring = ring;
        _failures = failures;
        _log = log;
    }

    /// <summary>Gets the source, to tell it from others. Any thread.</summary>
    internal IAudioStreamSource Source => _source;

    /// <summary>Gets or sets the voice that a failure names. Set once, before the stream thread sees the feed.</summary>
    internal AudioVoice Voice { get; set; }

    /// <summary>Gets whether nobody needs the stream any more. Any thread.</summary>
    internal bool IsReleased => _isReleased;

    // A stream that has ended costs the first comparison, and one with a full ring the last.
    private bool CanRead => !_isDone && !_isReleased && _ring.FreeFrames >= MinFreeFrames;

    /// <summary>
    /// Has the stream thread dispose the source, behind the start or the read that it is in or about to make. Any thread.
    /// </summary>
    internal void Release() => _isReleased = true;

    /// <summary>
    /// Starts the source if that hasn't been done, and reads until fewer than 1,024 frames are free, but no more than a whole
    /// ring, so that a stream whose frames are taken as fast as they come doesn't keep the others waiting. Never throws.
    /// </summary>
    internal void Fill()
    {
        if (_isDone)
        {
            return;
        }

        try
        {
            if (_channels == 0)
            {
                Start();
            }

            for (int left = StreamRing.Frames; left > 0 && CanRead;)
            {
                left -= Read(left);
            }
        }
#pragma warning disable CA1031 // The source is the game's code, and its bugs must stop neither the other streams nor the process (docs/design/audio.md section 5): any exception ends the stream, and is reported.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(new EngineError(ErrorKind.Unspecified, MessageOf(exception)));
        }
    }

    /// <summary>Disposes the source. Call it once, as the last member. Never throws: what the source throws is logged.</summary>
    internal void DisposeSource() => DisposeSource(_source, _log);

    /// <summary>Disposes a source, one that never got a feed too. Never throws: what the source throws is logged.</summary>
    /// <param name="source">The source, on which nothing else is called behind this.</param>
    /// <param name="log">Where the exception goes.</param>
    internal static void DisposeSource(IAudioStreamSource source, LogCategory log)
    {
        try
        {
            source.Dispose();
        }
#pragma warning disable CA1031 // As above: one source's bug must not keep the others from being disposed.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Log(source, log, exception);
        }
    }

    /// <summary>Gets the message of an exception, cut at 1,024 characters, or its type's name when it has none.</summary>
    /// <param name="exception">The exception, from code that isn't the engine's.</param>
    /// <remarks>
    /// Never throws, because nothing behind it would keep the exception from ending the thread, and with it the process.
    /// </remarks>
    internal static string MessageOf(Exception exception)
    {
        try
        {
            // Not cut between the two halves of a character.
            string text = exception.Message is { Length: > 0 } message ? message : exception.GetType().ToString();
            return text.Length <= MaxMessageLength ? text
                : text[..(char.IsHighSurrogate(text[MaxMessageLength - 1]) ? MaxMessageLength - 1 : MaxMessageLength)];
        }
#pragma warning disable CA1031 // The message is the game's code too, and there may be no memory left for any text but a fixed one.
        catch (Exception)
#pragma warning restore CA1031
        {
            return "The stream's source threw an exception whose message can't be read.";
        }
    }

    private void Start()
    {
        if (_source.Start(in _start).TryGetError(out EngineError error))
        {
            Fail(error);
            return;
        }

        AudioFormat format = _source.Format;
        if (format.Channels is not (1 or 2) || format.SampleRate is < MinSampleRate or > MaxSampleRate)
        {
            Fail(new EngineError(ErrorKind.Unsupported, string.Create(
                CultureInfo.InvariantCulture,
                $"The stream has {format.Channels} channels at {format.SampleRate} Hz, but 1 or 2 channels at 8,000 to 192,000 Hz are supported.")));
            return;
        }

        _ring.Start(format);
        _channels = format.Channels;
    }

    // Returns the frames it asked for.
    private int Read(int maxFrames)
    {
        Span<float> room = _ring.Room(Math.Min(maxFrames, MaxReadFrames));
        int asked = room.Length / _channels;
        Result<int> result = _source.Read(room);
        if (result.TryGetError(out EngineError error))
        {
            Fail(error);
            return asked;
        }

        int frames = result.Value;
        if (frames < 0 || frames > asked)
        {
            Fail(new EngineError(ErrorKind.InvalidData, string.Create(
                CultureInfo.InvariantCulture, $"The stream's source gave {frames} frames where {asked} were asked for.")));
            return asked;
        }

        // One NaN would stay in the filter of a bus for good.
        for (int i = 0; i < frames * _channels; i++)
        {
            room[i] = float.IsFinite(room[i]) ? room[i] : 0f;
        }

        _isDone = frames < asked;
        _ring.Publish(frames, _isDone ? StreamState.Ended : StreamState.Running);
        return asked;
    }

    // The error comes first, so whoever sees that the stream has failed finds it, unless it was dropped.
    private void Fail(EngineError error)
    {
        _isDone = true;
        StreamEventEntry entry = new(Voice, error);
        if (_failures.TryWrite(in entry))
        {
            _failures.Publish();
        }
        else
        {
            _failures.RecordDrop();
        }

        _ring.Publish(0, StreamState.Failed);
    }

    private static void Log(IAudioStreamSource source, LogCategory log, Exception exception)
    {
        try
        {
            log.Error($"The stream source {source.GetType().ToString()} threw when it was disposed: {ExceptionText.Full(exception)}");
        }
#pragma warning disable CA1031 // Throws when a sink of the logger has no memory left. The stream thread has nobody to pass that on to, and a play that rejects a source is done all the same.
        catch (Exception)
#pragma warning restore CA1031
        {
            // The line is lost.
        }
    }
}
