using System;
using System.Diagnostics;
using System.Threading;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Audio.Streaming;

/// <summary>
/// The thread that reads the sources of an engine's streams into their rings, a little ahead of the audio thread
/// (docs/design/audio.md section 5, "Rings and the worker's schedule").
/// </summary>
/// <remarks>
/// <para>
/// The owner thread calls every member but <see cref="RunOnce"/>, which is the stream thread's. The thread starts at the first
/// <see cref="Start"/>, and makes a pass over all of them every 10 ms, or at once when one is added or released. It is a background thread,
/// so it never keeps a process alive.
/// </para>
/// <para>
/// A slot has one stream at a time. The source is the worker's from <see cref="Add"/> on, and disposed once, on the stream
/// thread. The ring stays the owner's, who disposes it when <see cref="IsReleased"/> says that the slot is free.
/// </para>
/// <para>
/// <see cref="Prepare"/> allocates a small record, and the first <see cref="Start"/> the thread. A pass allocates nothing itself,
/// except for a failure.
/// </para>
/// </remarks>
internal sealed class StreamWorker : IDisposable
{
    private const string ThreadName = "BrutalEngine.Audio streams";

    private readonly StreamFeed?[] _feeds;
    private readonly ManagedRing<StreamEventEntry> _failures;
    private readonly LogCategory _log;
    private readonly Action<Thread> _startThread;
    private readonly int _passMilliseconds;
    private readonly AutoResetEvent _wake = new(initialState: false);
    private Thread? _thread;
    private volatile bool _stops;

    /// <summary>Creates a worker with free slots, and no thread.</summary>
    /// <param name="maxStreams">The number of slots, at least 1.</param>
    /// <param name="failures">Where the streams' failures go. The worker is the ring's one producer.</param>
    /// <param name="log">Where an exception from a source's disposal goes.</param>
    /// <param name="startThread">
    /// Starts the thread; <see langword="null"/> for <see cref="Thread.Start()"/>. A test that calls <see cref="RunOnce"/> itself
    /// gives one that does nothing.
    /// </param>
    /// <param name="passMilliseconds">The time between two passes; -1 for passes only when a call asks for one.</param>
    internal StreamWorker(
        int maxStreams,
        ManagedRing<StreamEventEntry> failures,
        LogCategory log,
        Action<Thread>? startThread = null,
        int passMilliseconds = 10)
    {
        _feeds = new StreamFeed?[maxStreams];
        _failures = failures;
        _log = log;
        _startThread = startThread ?? (static thread => thread.Start());
        _passMilliseconds = passMilliseconds;
    }

    /// <summary>Gets the number of slots.</summary>
    internal int Slots => _feeds.Length;

    /// <summary>Makes what <see cref="Add"/> hands over. The source stays the caller's until then, and none of its members is called.</summary>
    /// <param name="source">The source.</param>
    /// <param name="start">What the source is started with.</param>
    /// <param name="ring">A new ring, which must stay until the slot of the source is free again.</param>
    /// <exception cref="OutOfMemoryException">There was no memory.</exception>
    internal StreamFeed Prepare(IAudioStreamSource source, in AudioStreamStart start, StreamRing ring) =>
        new(source, in start, ring, _failures, _log);

    /// <summary>
    /// Starts the thread if that hasn't been done, so that <see cref="Add"/> can't fail. When this throws, nothing has changed,
    /// and the next call tries again.
    /// </summary>
    /// <exception cref="OutOfMemoryException">There was no memory, or the thread couldn't be started.</exception>
    /// <exception cref="ThreadStartException">The thread couldn't be started.</exception>
    internal void Start()
    {
        if (_thread is null)
        {
            Thread thread = new(Run) { Name = ThreadName, IsBackground = true, Priority = ThreadPriority.AboveNormal };
            _startThread(thread);
            _thread = thread;
        }
    }

    /// <summary>Hands a source over, to be started and read on the stream thread. Never throws behind <see cref="Start"/>.</summary>
    /// <param name="slot">A free slot.</param>
    /// <param name="voice">The voice that a failure names.</param>
    /// <param name="feed">What <see cref="Prepare"/> made for the source.</param>
    internal void Add(int slot, AudioVoice voice, StreamFeed feed)
    {
        Debug.Assert(IsReleased(slot), "The caller waits until the slot is free.");
        feed.Voice = voice;
        Volatile.Write(ref _feeds[slot], feed);
        _ = _wake.Set();
    }

    /// <summary>Gets whether a source was handed over and isn't disposed yet.</summary>
    /// <param name="source">The source.</param>
    internal bool Has(IAudioStreamSource source)
    {
        foreach (ref StreamFeed? feed in _feeds.AsSpan())
        {
            if (ReferenceEquals(Volatile.Read(ref feed)?.Source, source))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Has the source of a slot disposed, behind the start or the read that it is in or about to get. Does nothing when the
    /// slot is free.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal void Release(int slot)
    {
        Volatile.Read(ref _feeds[slot])?.Release();
        _ = _wake.Set();
    }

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

    /// <summary>
    /// Ends the thread and has it dispose every source. Waits for the call it is in, however long that takes, because the source
    /// may still write to a ring in it. Later calls do nothing, and no other member may be called.
    /// </summary>
    public void Dispose()
    {
        if (_stops)
        {
            return;
        }

        // The streams first: a thread that sees the stop makes one more pass, in which it finds all of them released.
        foreach (ref StreamFeed? feed in _feeds.AsSpan())
        {
            Volatile.Read(ref feed)?.Release();
        }

        _stops = true;
        _ = _wake.Set();
        if (_thread is { IsAlive: true })
        {
            _thread.Join();
        }
        else
        {
            // Nothing to do without a stream, or a test never started the thread.
            RunOnce();
        }

        _wake.Dispose();
    }

    private void Wait()
    {
        try
        {
            _ = _wake.WaitOne(_passMilliseconds);
        }
        catch (ThreadInterruptedException)
        {
            // A source has interrupted the thread that it was called on. That ends this wait and nothing else.
        }
    }

    private void Run()
    {
        for (bool isLast = false; !isLast;)
        {
            isLast = _stops;
            RunOnce();
            if (!isLast)
            {
                Wait();
            }
        }
    }
}
