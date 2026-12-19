using System;
using System.Globalization;
using System.Threading;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio;

/// <summary>
/// A sound held whole in memory: immutable PCM in one native block, played by any number of voices at once
/// (docs/design/audio.md section 1, "Clips").
/// </summary>
/// <remarks>
/// <para>
/// Memory: the samples live in one 16-byte-aligned block from the allocator given to <see cref="Create"/>, freed
/// through the same allocator exactly once by <see cref="Dispose"/>. The allocator must be safe to call from the thread
/// that disposes the clip.
/// </para>
/// <para>
/// Threading: immutable once created; every member may be called from any thread. No member allocates managed memory
/// except <see cref="Create"/> and a member that throws (its exception).
/// </para>
/// </remarks>
public sealed unsafe class AudioClip : IDisposable
{
    private const int MinSampleRate = 8_000;
    private const int MaxSampleRate = 192_000;
    private const nuint BlockAlignment = 16;

    private readonly INativeAllocator _allocator;
    private readonly float* _samples;
    private readonly long _sampleCount;
    private int _disposed;

    // Sound: the caller checked the samples are non-empty and a whole number of frames; Allocate returns a block of
    // exactly samples.Length floats, 16-byte aligned (more than a float needs) and never null, and the copy fills it.
    private AudioClip(ReadOnlySpan<float> samples, AudioFormat format, INativeAllocator allocator)
    {
        _allocator = allocator;
        _sampleCount = samples.Length;
        Format = format;
        SampleFormat = AudioSampleFormat.Float32;
        FrameCount = samples.Length / format.Channels;
        SizeBytes = (long)samples.Length * sizeof(float);
        _samples = (float*)allocator.Allocate((nuint)SizeBytes, BlockAlignment);
        samples.CopyTo(new Span<float>(_samples, samples.Length));
    }

    /// <summary>Gets the clip's name, for diagnostics.</summary>
    /// <value>Always <see langword="null"/> for a clip made by <see cref="Create"/>.</value>
    public string? Name { get; }

    /// <summary>Gets the clip's sample rate and channel count.</summary>
    /// <value>A rate from 8,000 to 192,000 Hz and 1 or 2 channels.</value>
    public AudioFormat Format { get; }

    /// <summary>Gets how each sample is stored in the block.</summary>
    /// <value><see cref="AudioSampleFormat.Float32"/> for a clip made by <see cref="Create"/>.</value>
    public AudioSampleFormat SampleFormat { get; }

    /// <summary>Gets the number of frames: one sample per channel each.</summary>
    /// <value>At least 1.</value>
    public long FrameCount { get; }

    /// <summary>Gets the frame a looping voice jumps back to when it reaches the end.</summary>
    /// <value>0 for a clip made by <see cref="Create"/>; always less than <see cref="FrameCount"/>.</value>
    public long LoopStartFrame { get; }

    /// <summary>Gets how long the clip plays at its own rate.</summary>
    /// <value><see cref="FrameCount"/> divided by the sample rate, in seconds, rounded down to whole ticks (100 ns).</value>
    public TimeSpan Duration => TimeSpan.FromTicks(FrameCount * TimeSpan.TicksPerSecond / Format.SampleRate);

    /// <summary>Gets the size of the PCM block in bytes.</summary>
    /// <value>The sample count times the sample size (4 bytes for <see cref="AudioSampleFormat.Float32"/>).</value>
    public long SizeBytes { get; }

    /// <summary>Gets whether <see cref="Dispose"/> has been called.</summary>
    /// <value><see langword="true"/> once disposed; <see langword="false"/> before.</value>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Gets the first sample of the PCM block, for the mixer.</summary>
    /// <value>
    /// The block's address; it never changes. It may be read only before <see cref="Dispose"/>; reading it after the
    /// block is freed reads freed memory.
    /// </value>
    internal void* SampleData => _samples;

    /// <summary>Gets the number of samples in the block: <see cref="FrameCount"/> times the channel count.</summary>
    /// <value>At least 1.</value>
    internal long SampleCount => _sampleCount;

    /// <summary>Creates a clip from interleaved 32-bit float samples, copying them into native memory.</summary>
    /// <param name="interleaved">
    /// The samples, frame by frame (left then right for stereo); at least one frame, a whole number of frames, every
    /// sample finite. The clip keeps a copy, so the span may change afterwards.
    /// </param>
    /// <param name="format">The samples' rate (8,000 to 192,000 Hz) and channel count (1 or 2).</param>
    /// <param name="allocator">Where the PCM block comes from; it must outlive the clip.</param>
    /// <returns>
    /// A clip with <see cref="AudioSampleFormat.Float32"/> samples, loop start 0 and no name. The caller owns it and
    /// disposes it.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="allocator"/> is <see langword="null"/> (checked first).</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="format"/>'s rate is outside 8,000 to 192,000 Hz or its channel count isn't 1 or 2 (checked
    /// second).
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="interleaved"/> is empty, isn't a whole number of frames, or holds a NaN or infinite sample.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    /// <remarks>Every argument is checked before anything is allocated. Any thread may call it.</remarks>
    public static AudioClip Create(ReadOnlySpan<float> interleaved, AudioFormat format, INativeAllocator allocator)
    {
        ArgumentNullException.ThrowIfNull(allocator);
        ThrowIfFormatUnsupported(format);
        if (interleaved.IsEmpty)
        {
            throw new ArgumentException("A clip needs at least one frame of samples.", nameof(interleaved));
        }

        if (interleaved.Length % format.Channels != 0)
        {
            throw new ArgumentException(
                $"{interleaved.Length} samples aren't a whole number of {format.Channels}-channel frames.",
                nameof(interleaved));
        }

        for (int i = 0; i < interleaved.Length; i++)
        {
            if (!float.IsFinite(interleaved[i]))
            {
                throw new ArgumentException(
                    $"Sample {i} is {interleaved[i].ToString(CultureInfo.InvariantCulture)}; every sample must be finite.",
                    nameof(interleaved));
            }
        }

        return new AudioClip(interleaved, format, allocator);
    }

    /// <summary>Frees the PCM block and marks the clip disposed. Later calls do nothing.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // Sound: the exchange lets exactly one call through, and _samples came from this allocator.
        _allocator.Free(_samples);
    }

    private static void ThrowIfFormatUnsupported(AudioFormat format)
    {
        if (format.SampleRate is < MinSampleRate or > MaxSampleRate)
        {
            throw new ArgumentOutOfRangeException(
                nameof(format),
                format,
                $"The sample rate must be from 8,000 to 192,000 Hz; it is {format.SampleRate.ToString(CultureInfo.InvariantCulture)}.");
        }

        if (format.Channels is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(
                nameof(format),
                format,
                $"A clip has 1 or 2 channels; the format has {format.Channels.ToString(CultureInfo.InvariantCulture)}.");
        }
    }
}
