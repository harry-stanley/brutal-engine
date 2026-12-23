using System;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Audio.Streaming;

/// <summary>
/// One stream of the <see cref="StreamWorker"/>: calls its source and fills its ring (docs/design/audio.md section 5).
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

    private readonly AudioVoice _voice;
    private readonly IAudioStreamSource _source;
    private readonly AudioStreamStart _start;
    private readonly StreamRing _ring;
    private readonly ManagedRing<StreamEventEntry> _failures;
    private readonly LogCategory _log;

    // 0 until the source has started.
    private int _channels;
    private bool _isDone;
    private volatile bool _isReleased;

    /// <summary>Takes over a source. Calls none of its members.</summary>
    /// <param name="voice">The voice that a failure names.</param>
    /// <param name="source">The source; disposed by <see cref="DisposeSource"/>.</param>
    /// <param name="start">What the source is started with.</param>
    /// <param name="ring">The ring to fill, which nothing has been written to.</param>
    /// <param name="failures">Where a failure goes.</param>
    /// <param name="log">Where an exception from the source's disposal goes.</param>
    internal StreamFeed(
        AudioVoice voice,
        IAudioStreamSource source,
        in AudioStreamStart start,
        StreamRing ring,
        ManagedRing<StreamEventEntry> failures,
        LogCategory log)
    {
        _voice = voice;
        _source = source;
        _start = start;
        _ring = ring;
        _failures = failures;
        _log = log;
    }

    /// <summary>Gets whether nobody needs the stream any more. Any thread.</summary>
    internal bool IsReleased => _isReleased;

    // A stream that has ended costs the first comparison, and one with a full ring the last.
    private bool CanRead => !_isDone && !_isReleased && _ring.FreeFrames >= MinFreeFrames;

    /// <summary>Has the stream thread make no other call but the disposal. Any thread.</summary>
    internal void Release() => _isReleased = true;

    /// <summary>
    /// Starts the source if that hasn't been done, and reads until fewer than 1,024 frames are free, but no more than a whole
    /// ring, so that a stream whose frames are taken as fast as they come doesn't keep the others waiting.
    /// </summary>
    internal void Fill()
    {
        if (_isDone)
        {
            return;
        }

        if (_channels == 0)
        {
            Start();
        }

        for (int left = StreamRing.Frames; left > 0 && CanRead;)
        {
            left -= Read();
        }
    }

    /// <summary>Disposes the source. Call it once, as the last member. Never throws: what the source throws is logged.</summary>
    internal void DisposeSource()
    {
        try
        {
            _source.Dispose();
        }
#pragma warning disable CA1031 // The source is the game's code: any exception is logged, so that one source's bug doesn't keep the others from being disposed.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Log(exception);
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
        _ring.Start(format);
        _channels = format.Channels;
    }

    // Returns the frames it asked for.
    private int Read()
    {
        Span<float> room = _ring.Room(MaxReadFrames);
        int asked = room.Length / _channels;
        Result<int> result = _source.Read(room);
        if (result.TryGetError(out EngineError error))
        {
            Fail(error);
            return asked;
        }

        int frames = result.Value;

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
        StreamEventEntry entry = new(_voice, error);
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

    private void Log(Exception exception)
    {
        try
        {
            _log.Error($"The stream source {_source.GetType().ToString()} threw when it was disposed: {ExceptionText.Full(exception)}");
        }
#pragma warning disable CA1031 // Throws when a sink of the logger has no memory left. This thread has nobody to pass that on to.
        catch (Exception)
#pragma warning restore CA1031
        {
            // The line is lost.
        }
    }
}
