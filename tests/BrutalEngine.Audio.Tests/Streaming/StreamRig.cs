using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Streaming;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>
/// A stream worker with its log and its ring of failures, and the rings of the streams it was given. Its thread is started
/// only when a test asks for that; otherwise the test makes the passes itself.
/// </summary>
internal sealed class StreamRig : IDisposable
{
    private readonly TrackingAllocator _memory = new(new HeapAllocator(), nameof(StreamRig));
    private readonly List<StreamRing> _rings = [];
    private readonly Sink _sink = new();
    private readonly Logger _logger;

    public StreamRig(bool runs = false, int passMilliseconds = 10, int failureSlots = 4, Action<Thread>? startThread = null)
    {
        _logger = new Logger(new LoggerOptions { Sinks = [_sink], MinimumLevel = LogLevel.Trace });
        Failures = new ManagedRing<StreamEventEntry>(failureSlots);
        Worker = new StreamWorker(
            4, Failures, _logger.CreateCategory("Audio"), startThread ?? (runs ? null : static _ => { }), passMilliseconds);
    }

    public StreamWorker Worker { get; }

    public ManagedRing<StreamEventEntry> Failures { get; }

    /// <summary>The log so far, as "Level Category: message".</summary>
    public IReadOnlyList<string> Log => _sink.Entries;

    /// <summary>Whether the log has no memory left: every entry then throws.</summary>
    public bool LogIsFull
    {
        set => _sink.IsFull = value;
    }

    /// <summary>The voice that <see cref="Add"/> gives the stream of a slot.</summary>
    public static AudioVoice VoiceOf(int slot) => new(new Handle((uint)slot, 7));

    /// <summary>Copies the next frames out of a ring, as many as are there.</summary>
    public static float[] Take(StreamRing ring, int frames)
    {
        float[] samples = new float[frames * ring.Format.Channels];
        int taken = ring.Read(samples);
        return samples[..(taken * ring.Format.Channels)];
    }

    /// <summary>Hands a source to the worker with a new ring, which the rig disposes, and starts the thread before.</summary>
    public StreamRing Add(int slot, IAudioStreamSource source, AudioStreamStart start = default)
    {
        StreamRing ring = new(_memory);
        _rings.Add(ring);
        StreamFeed feed = Worker.Prepare(source, in start, ring);
        Worker.Start();
        Worker.Add(slot, VoiceOf(slot), feed);
        return ring;
    }

    public void Dispose()
    {
        Worker.Dispose();
        _rings.ForEach(ring => ring.Dispose());
        _logger.Dispose();
        _memory.ThrowIfLeaks();
    }

    private sealed class Sink : ILogSink
    {
        public List<string> Entries { get; } = [];

        public bool IsFull { get; set; }

        public void Write(scoped in LogEntry entry)
        {
            if (IsFull)
            {
                throw new InsufficientMemoryException("The sink has no room left.");
            }

            Entries.Add($"{entry.Level} {entry.Category}: {Encoding.UTF8.GetString(entry.Message)}");
        }

        public void Flush()
        {
        }
    }
}
