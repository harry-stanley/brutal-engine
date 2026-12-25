using System;
using System.Threading;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Streaming;

/// <summary>
/// The frames of one stream between the thread that reads its source and the audio thread that plays them
/// (docs/design/audio.md section 5, "Rings and the worker's schedule").
/// </summary>
/// <remarks>
/// <para>
/// Threading: one writer calls <see cref="Start"/>, <see cref="FreeFrames"/>, <see cref="Room"/> and <see cref="Publish"/>, and
/// one reader calls <see cref="Look"/>, <see cref="Format"/>, <see cref="Copy"/> and <see cref="Take"/>. The owner creates the ring, and disposes it
/// once neither of them uses it any more.
/// </para>
/// <para>
/// The writer publishes frames with a release write of its index and only then the state, and the reader takes the state first
/// and then the index. So a reader that sees <see cref="StreamState.Ended"/> and no frames has read all there were.
/// </para>
/// <para>
/// Memory: one block of 131,200 bytes from the allocator, 64-byte aligned. What the writer writes, its index and the state, and
/// the reader's index have a cache line each; behind them is room for 16,384 stereo frames of 32-bit float samples. A mono
/// stream uses half of it, because the ring is made before the format is known. Both indexes count frames and never go back, so
/// they don't wrap in practice (2^63 frames). Only the constructor allocates.
/// </para>
/// </remarks>
internal sealed unsafe class StreamRing : IDisposable
{
    /// <summary>The frames that fit, whatever the channel count.</summary>
    internal const int Frames = 16_384;

    private const int MaxChannels = 2;
    private const int CacheLine = 64;
    private const int HeaderBytes = 2 * CacheLine;

    private readonly INativeAllocator _allocator;
    private byte* _memory;
    private AudioFormat _format;

    /// <summary>Creates an empty ring whose stream hasn't started.</summary>
    /// <param name="allocator">Where the memory comes from; it must outlive the ring.</param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal StreamRing(INativeAllocator allocator)
    {
        _allocator = allocator;

        // Sound: the block holds the two lines and Frames frames of the most channels, and Allocate never returns null. Clear
        // sets both indexes and the state to 0. A sample is written before it's published, and only then read.
        _memory = (byte*)allocator.Allocate(HeaderBytes + (Frames * MaxChannels * sizeof(float)), CacheLine);
        new Span<byte>(_memory, HeaderBytes).Clear();
    }

    /// <summary>Gets the stream's format. Reader only, and not while the state is <see cref="StreamState.Waiting"/>.</summary>
    /// <value>The one <see cref="Start"/> was given; <c>default</c> for a stream that failed before that.</value>
    internal AudioFormat Format => _format;

    /// <summary>Gets the frames that can be written until the reader takes some. Writer only.</summary>
    internal int FreeFrames => Frames - (int)(Written - Volatile.Read(ref Taken));

    // Sound, all four: _memory is live until Dispose, after which no member is used, and 64-byte aligned. The writer's line has
    // its index and the state, the next one the reader's index, and the samples come behind both.
    private ref long Written => ref *(long*)_memory;

    private ref int State => ref *(int*)(_memory + sizeof(long));

    private ref long Taken => ref *(long*)(_memory + CacheLine);

    private float* Samples => (float*)(_memory + HeaderBytes);

    /// <summary>Sets the format and the state <see cref="StreamState.Running"/>. Writer only, once, before any frame.</summary>
    /// <param name="format">The format, with 1 or 2 channels.</param>
    internal void Start(AudioFormat format)
    {
        _format = format;
        Volatile.Write(ref State, (int)StreamState.Running);
    }

    /// <summary>
    /// Gets the memory for the next frames. The reader doesn't see them before <see cref="Publish"/>. Writer only, and not
    /// before <see cref="Start"/>, which says how large a frame is.
    /// </summary>
    /// <param name="maxFrames">The most frames to give room for, 0 or more.</param>
    /// <returns>
    /// Room for whole frames: for fewer than <paramref name="maxFrames"/> when fewer are free, or when the ring's memory ends
    /// before that, behind which it goes on at the beginning.
    /// </returns>
    internal Span<float> Room(int maxFrames)
    {
        // Sound: the frames from first on, to the end of the memory at most, are in the block, and they are free.
        int first = (int)(Written % Frames);
        int frames = Math.Min(Math.Min(maxFrames, FreeFrames), Frames - first);
        return new Span<float>(Samples + (first * _format.Channels), frames * _format.Channels);
    }

    /// <summary>
    /// Shows the reader the next frames, and then the state. Writer only, and not again after
    /// <see cref="StreamState.Ended"/> or <see cref="StreamState.Failed"/>, because the reader may be done with the stream
    /// by then. Nothing here checks either.
    /// </summary>
    /// <param name="frames">
    /// The frames written to <see cref="Room"/> since the last call, at most as many as it gave room for; 0 for only the
    /// state.
    /// </param>
    /// <param name="state">The state from behind these frames on.</param>
    internal void Publish(int frames, StreamState state)
    {
        Volatile.Write(ref Written, Written + frames);
        Volatile.Write(ref State, (int)state);
    }

    /// <summary>Gets how far the writer has come. Reader only.</summary>
    /// <param name="frames">
    /// The frames that can be read. With <see cref="StreamState.Ended"/> or <see cref="StreamState.Failed"/>, no others follow.
    /// </param>
    /// <returns>The state.</returns>
    internal StreamState Look(out int frames)
    {
        var state = (StreamState)Volatile.Read(ref State);
        frames = (int)(Volatile.Read(ref Written) - Taken);
        return state;
    }

    /// <summary>Copies the next frames out, which stay in the ring until <see cref="Take"/>. Reader only.</summary>
    /// <param name="destination">Room for whole frames in the stream's format.</param>
    /// <returns>The frames copied: as many as fit, or as there are. What is behind them stays as it was.</returns>
    internal int Copy(Span<float> destination)
    {
        _ = Look(out int frames);
        if (frames == 0)
        {
            // The format may not be known yet.
            return 0;
        }

        // Sound: the published frames are in the block, from first to its end and then from its beginning on, and the writer
        // leaves them alone until Taken has passed them.
        int channels = _format.Channels;
        frames = Math.Min(frames, destination.Length / channels);
        int first = (int)(Taken % Frames);
        int samples = Math.Min(frames, Frames - first) * channels;
        new ReadOnlySpan<float>(Samples + (first * channels), samples).CopyTo(destination);
        new ReadOnlySpan<float>(Samples, (frames * channels) - samples).CopyTo(destination[samples..]);
        return frames;
    }

    /// <summary>Makes room for others in place of the next frames, which the reader is done with. Reader only.</summary>
    /// <param name="frames">The frames, no more than there are.</param>
    internal void Take(int frames) => Volatile.Write(ref Taken, Taken + frames);

    /// <summary>Frees the memory. Neither thread may use the ring any more. Later calls do nothing.</summary>
    public void Dispose()
    {
        // Sound: the memory came from this allocator; Free ignores the null left by an earlier Dispose.
        _allocator.Free(_memory);
        _memory = null;
    }
}
