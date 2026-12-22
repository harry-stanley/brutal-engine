using System;
using System.Globalization;
using System.Threading;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio;

/// <summary>
/// A sound held whole in memory: immutable PCM in one native block, played by any number of voices at once
/// (docs/design/audio.md section 1, "Clips").
/// </summary>
/// <remarks>
/// <para>
/// Memory: the samples live in one 16-byte-aligned block from the allocator given to <see cref="Create"/> or
/// <see cref="Load"/>, freed through the same allocator exactly once, by whichever thread drops the clip's last
/// reference. The allocator must therefore be safe to call from every thread that may dispose the clip or release a
/// voice's reference.
/// </para>
/// <para>
/// Disposal while playing is safe: the clip counts references, one for its owner and one per voice playing it.
/// <see cref="Dispose"/> drops the owner's reference and marks the clip disposed at once; the block stays until the
/// last voice releases its reference too. Each engine that plays the clip stops its voices at its next
/// <see cref="IAudioEngine.Update"/>.
/// </para>
/// <para>
/// Threading: immutable once created; every member may be called from any thread. No member allocates managed memory
/// except <see cref="Create"/>, <see cref="Load"/> and a member that throws (its exception).
/// </para>
/// </remarks>
public sealed unsafe class AudioClip : IDisposable
{
    /// <summary>The lowest sample rate a clip can have, in Hz.</summary>
    internal const int MinSampleRate = 8_000;

    /// <summary>The highest sample rate a clip can have, in Hz.</summary>
    internal const int MaxSampleRate = 192_000;

    private const nuint BlockAlignment = 16;

    // The reference count: bit 0 is the owner's reference, set until Dispose; the bits above count the voices' references
    // in steps of VoiceReference. Only the change that reaches 0 frees the block, and 0 is final: an add needs the owner
    // bit and a release needs a voice, so nothing changes the count after it (2^62 voices would be needed to overflow).
    private const long OwnerReference = 1;
    private const long VoiceReference = 2;

    private readonly INativeAllocator _allocator;
    private readonly void* _samples;
    private readonly long _sampleCount;
    private long _references = OwnerReference;

    // Sound: the caller checked that sampleCount is at least 1 and a whole number of frames, so the size is above 0;
    // Allocate returns a block of exactly SizeBytes bytes, 16-byte aligned (more than any sample needs) and never null.
    // The block isn't initialised: the caller fills all of it before it hands the clip out.
    private AudioClip(
        AudioFormat format, AudioSampleFormat sampleFormat, long sampleCount, long loopStartFrame, string? name, INativeAllocator allocator)
    {
        _allocator = allocator;
        _sampleCount = sampleCount;
        Name = name;
        Format = format;
        SampleFormat = sampleFormat;
        FrameCount = sampleCount / format.Channels;
        LoopStartFrame = loopStartFrame;
        SizeBytes = sampleCount * SampleSize(sampleFormat);
        _samples = allocator.Allocate((nuint)SizeBytes, BlockAlignment);
    }

    /// <summary>Gets the clip's name, for diagnostics.</summary>
    /// <value>
    /// The name given to <see cref="Load"/>, which may be <see langword="null"/>; always <see langword="null"/> for a
    /// clip made by <see cref="Create"/>.
    /// </value>
    public string? Name { get; }

    /// <summary>Gets the clip's sample rate and channel count.</summary>
    /// <value>A rate from 8,000 to 192,000 Hz and 1 or 2 channels.</value>
    public AudioFormat Format { get; }

    /// <summary>Gets how each sample is stored in the block.</summary>
    /// <value>
    /// <see cref="AudioSampleFormat.Float32"/> for a clip made by <see cref="Create"/>; the payload's own format for one
    /// made by <see cref="Load"/>, which converts nothing.
    /// </value>
    public AudioSampleFormat SampleFormat { get; }

    /// <summary>Gets the number of frames: one sample per channel each.</summary>
    /// <value>At least 1.</value>
    public long FrameCount { get; }

    /// <summary>Gets the frame a looping voice jumps back to when it reaches the end.</summary>
    /// <value>
    /// 0 for a clip made by <see cref="Create"/>, the payload's loop start for one made by <see cref="Load"/>; always
    /// less than <see cref="FrameCount"/>.
    /// </value>
    public long LoopStartFrame { get; }

    /// <summary>Gets how long the clip plays at its own rate.</summary>
    /// <value><see cref="FrameCount"/> divided by the sample rate, in seconds, rounded down to whole ticks (100 ns).</value>
    public TimeSpan Duration => TimeSpan.FromTicks(FrameCount * TimeSpan.TicksPerSecond / Format.SampleRate);

    /// <summary>Gets the size of the PCM block in bytes.</summary>
    /// <value>
    /// The sample count times the sample size: 2 bytes for <see cref="AudioSampleFormat.Int16"/>, 4 for
    /// <see cref="AudioSampleFormat.Float32"/>.
    /// </value>
    public long SizeBytes { get; }

    /// <summary>Gets whether <see cref="Dispose"/> has been called.</summary>
    /// <value>
    /// <see langword="true"/> once disposed, even while voices still hold the block; <see langword="false"/> before.
    /// </value>
    public bool IsDisposed => (Volatile.Read(ref _references) & OwnerReference) == 0;

    /// <summary>Gets the first sample of the PCM block, for the mixer.</summary>
    /// <value>
    /// The block's address; it never changes. It may be read only while the reader holds a reference: the owner before
    /// it calls <see cref="Dispose"/>, or a voice between its <see cref="AddVoiceReference"/> and its
    /// <see cref="ReleaseVoiceReference"/>. Reading it after the last reference is dropped reads freed memory.
    /// <see cref="SampleFormat"/> gives the samples' type (<see cref="short"/> or <see cref="float"/>), and
    /// <see cref="SampleCount"/> counts samples of that type: reading an <see cref="AudioSampleFormat.Int16"/> block as
    /// floats runs past its end.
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
    /// <param name="allocator">Where the PCM block comes from; it must outlive the clip's last reference.</param>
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

        AudioClip clip = new(format, AudioSampleFormat.Float32, interleaved.Length, loopStartFrame: 0, name: null, allocator);

        // Sound: the clip's block holds exactly interleaved.Length floats, and the copy fills it.
        interleaved.CopyTo(new Span<float>(clip._samples, interleaved.Length));
        return clip;
    }

    /// <summary>Loads a clip from a cooked clip payload (kind <c>ACLP</c>), copying its samples into native memory.</summary>
    /// <param name="payload">
    /// The whole payload and nothing else, at any address: a 20-byte header, then the interleaved samples, all of it
    /// little-endian. The clip keeps a copy, so the span may change afterwards.
    /// </param>
    /// <param name="allocator">Where the PCM block comes from; it must outlive the clip's last reference.</param>
    /// <param name="name">The clip's <see cref="Name"/>, kept as given; <see langword="null"/> for none.</param>
    /// <returns>
    /// The clip, with the payload's format, sample format, loop start and exact samples; the caller owns it and disposes
    /// it. Otherwise an error whose message names the field that is wrong and its value:
    /// <see cref="ErrorKind.Unsupported"/> for a version above 1, more than 2 channels or a sample rate outside 8,000 to
    /// 192,000 Hz, and <see cref="ErrorKind.InvalidData"/> for everything else.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="allocator"/> is <see langword="null"/> (checked first).</exception>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    /// <remarks>
    /// <para>
    /// The checks run in this order, and the first that fails is the one reported: the payload holds a header; the
    /// version is 1; the sample format is 1 (<see cref="AudioSampleFormat.Int16"/>) or 2
    /// (<see cref="AudioSampleFormat.Float32"/>); 1 or 2 channels; the sample rate; at least 1 frame, and at most 1 GiB
    /// of samples; the loop start is less than the frame count; the reserved field is 0; the payload is exactly as long
    /// as the header says; every <see cref="AudioSampleFormat.Float32"/> sample is finite.
    /// </para>
    /// <para>
    /// Native memory is allocated only after every check has passed, so a bad payload never reaches the allocator. Any
    /// thread may call it.
    /// </para>
    /// </remarks>
    public static Result<AudioClip> Load(ReadOnlySpan<byte> payload, INativeAllocator allocator, string? name)
    {
        ArgumentNullException.ThrowIfNull(allocator);
        Result<ClipPayload> read = ClipPayload.Read(payload);
        if (read.TryGetError(out EngineError error))
        {
            return error;
        }

        ClipPayload header = read.Value;
        AudioClip clip = new(header.Format, header.SampleFormat, header.SampleCount, header.LoopStartFrame, name, allocator);

        // Sound: the clip's block holds exactly SizeBytes bytes, at most 1 GiB, and the copy fills it.
        header.CopySamples(payload, new Span<byte>(clip._samples, (int)clip.SizeBytes));
        return clip;
    }

    /// <summary>
    /// Drops the owner's reference and marks the clip disposed. The block is freed now if no voice holds a reference,
    /// otherwise by the release of the last one. Later calls do nothing.
    /// </summary>
    public void Dispose()
    {
        long references = Volatile.Read(ref _references);
        while ((references & OwnerReference) != 0)
        {
            long seen = Interlocked.CompareExchange(ref _references, references - OwnerReference, references);
            if (seen == references)
            {
                FreeIfLast(references - OwnerReference);
                return;
            }

            references = seen;
        }
    }

    /// <summary>Gets the size of one stored sample.</summary>
    /// <param name="sampleFormat">A defined sample format.</param>
    /// <returns>The size in bytes: 2 for <see cref="AudioSampleFormat.Int16"/>, 4 for <see cref="AudioSampleFormat.Float32"/>.</returns>
    internal static int SampleSize(AudioSampleFormat sampleFormat) =>
        sampleFormat == AudioSampleFormat.Int16 ? sizeof(short) : sizeof(float);

    /// <summary>Takes a reference for a voice that starts playing the clip, keeping the block alive until its release.</summary>
    /// <exception cref="ObjectDisposedException">The clip was disposed; no reference is taken.</exception>
    internal void AddVoiceReference()
    {
        long references = Volatile.Read(ref _references);
        while (true)
        {
            ObjectDisposedException.ThrowIf((references & OwnerReference) == 0, this);
            long seen = Interlocked.CompareExchange(ref _references, references + VoiceReference, references);
            if (seen == references)
            {
                return;
            }

            references = seen;
        }
    }

    /// <summary>Releases a voice's reference; the call that drops the clip's last reference frees the block.</summary>
    /// <exception cref="InvalidOperationException">No voice holds a reference; nothing changes.</exception>
    internal void ReleaseVoiceReference()
    {
        long references = Volatile.Read(ref _references);
        while (true)
        {
            if (references < VoiceReference)
            {
                throw new InvalidOperationException("No voice holds a reference to this clip.");
            }

            long seen = Interlocked.CompareExchange(ref _references, references - VoiceReference, references);
            if (seen == references)
            {
                FreeIfLast(references - VoiceReference);
                return;
            }

            references = seen;
        }
    }

    private void FreeIfLast(long remaining)
    {
        if (remaining == 0)
        {
            // Sound: only the one change that brought the count to 0 gets here, and 0 is final, so the block, which came
            // from this allocator, is freed exactly once and no reference holder is left to read it.
            _allocator.Free(_samples);
        }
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
