using System;
using System.Diagnostics;
using System.Threading;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Audio.Streaming;

/// <summary>
/// Reads the sources of an engine's streams into their rings, a little ahead of the audio thread
/// (docs/design/audio.md section 5, "Rings and the worker's schedule").
/// </summary>
/// <remarks>
/// <para>
/// The owner thread calls every member but <see cref="RunOnce"/>, which is the stream thread's.
/// </para>
/// <para>
/// A slot has one stream at a time. The source is the worker's from <see cref="Add"/> on, and disposed once, on the stream
/// thread. The ring stays the owner's, who disposes it when <see cref="IsReleased"/> says that the slot is free.
/// </para>
/// <para>
/// <see cref="Add"/> allocates a small record. A pass allocates nothing itself, except for a failure.
/// </para>
/// </remarks>
internal sealed class StreamWorker : IDisposable
{
    private readonly StreamFeed?[] _feeds;
    private readonly ManagedRing<StreamEventEntry> _failures;
    private readonly LogCategory _log;
    private bool _isDisposed;

    /// <summary>Creates a worker with free slots.</summary>
    /// <param name="maxStreams">The number of slots, at least 1.</param>
    /// <param name="failures">Where the streams' failures go. The worker is the ring's one producer.</param>
    /// <param name="log">Where an exception from a source's disposal goes.</param>
    internal StreamWorker(int maxStreams, ManagedRing<StreamEventEntry> failures, LogCategory log)
    {
        _feeds = new StreamFeed?[maxStreams];
        _failures = failures;
        _log = log;
    }

    /// <summary>Hands a source over, to be started and read on the stream thread.</summary>
    /// <param name="slot">A free slot.</param>
    /// <param name="voice">The voice that a failure names.</param>
    /// <param name="source">The source.</param>
    /// <param name="start">What the source is started with.</param>
    /// <param name="ring">A new ring, which must stay until the slot is free again.</param>
    internal void Add(int slot, AudioVoice voice, IAudioStreamSource source, in AudioStreamStart start, StreamRing ring)
    {
        Debug.Assert(IsReleased(slot), "The caller waits until the slot is free.");
        Volatile.Write(ref _feeds[slot], new StreamFeed(voice, source, in start, ring, _failures, _log));
    }

    /// <summary>
    /// Has the source of a slot disposed, behind the start or the read that it is in or about to get. Does nothing when the
    /// slot is free.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal void Release(int slot) => Volatile.Read(ref _feeds[slot])?.Release();

    /// <summary>Gets whether a slot is free: its source is disposed, and nothing writes to its ring any more.</summary>
    /// <param name="slot">The slot.</param>
    internal bool IsReleased(int slot) => Volatile.Read(ref _feeds[slot]) is null;

    /// <summary>Makes one pass over all streams, in the order of their slots. Never throws. Stream thread only.</summary>
    internal void RunOnce()
    {
        for (int slot = 0; slot < _feeds.Length; slot++)
        {
            StreamFeed? feed = Volatile.Read(ref _feeds[slot]);
            if (feed is null)
            {
                continue;
            }

            if (!feed.IsReleased)
            {
                feed.Fill();
            }

            // Also when the release came during the reads.
            if (feed.IsReleased)
            {
                feed.DisposeSource();
                Volatile.Write(ref _feeds[slot], null);
            }
        }
    }

    /// <summary>Disposes every source. Later calls do nothing, and no other member may be called.</summary>
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        foreach (ref StreamFeed? feed in _feeds.AsSpan())
        {
            Volatile.Read(ref feed)?.Release();
        }

        RunOnce();
    }
}
