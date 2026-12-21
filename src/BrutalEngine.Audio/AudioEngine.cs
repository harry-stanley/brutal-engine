using System;
using System.Numerics;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio;

/// <summary>
/// The engine's own audio mixer behind <see cref="IAudioEngine"/>, fed by an <see cref="IAudioBackend"/>
/// (docs/design/audio.md section 1, "The engine").
/// </summary>
/// <remarks>
/// <para>
/// Ownership: the backend and a given allocator are borrowed. The caller disposes the backend after the engine, and the
/// allocator must outlive it; <see cref="Dispose"/> disposes neither. With no allocator in the options the engine uses
/// a <see cref="HeapAllocator"/> of its own, which is stateless, so freeing the engine's memory through it releases
/// everything.
/// </para>
/// <para>
/// Memory: <see cref="Create"/> allocates everything the engine keeps, once: the command ring
/// (<see cref="AudioEngineOptions.CommandCapacity"/> slots of 64 bytes) and the audio-event ring (2 x
/// <see cref="AudioEngineOptions.MaxVoices"/> + 64 slots, rounded up to a power of two) in native memory, and the
/// worker-to-owner ring (4 x <see cref="AudioEngineOptions.MaxStreams"/> slots, rounded up to a power of two) and the
/// voice and scope handle tables in managed memory. <see cref="Dispose"/> frees the native memory.
/// </para>
/// <para>
/// Threading: the thread that calls <see cref="Create"/> owns the engine. Every member, <see cref="Dispose"/> included,
/// throws <see cref="WrongThreadException"/> naming it when called from another thread, in every build, before it
/// checks whether the engine is disposed.
/// </para>
/// </remarks>
public sealed class AudioEngine : IAudioEngine
{
    // The ring sizes of docs/design/audio.md section 4: the audio-event ring holds 2 x MaxVoices + 64 entries and the
    // worker-to-owner ring 4 x MaxStreams, each rounded up to the power of two a ring needs.
    private const int EventSlotsPerVoice = 2;
    private const int ExtraEventSlots = 64;
    private const int StreamEventSlotsPerStream = 4;

    private readonly ThreadAffinity _owner;
    private readonly AudioEngineOptions _options;
    private readonly IAudioBackend? _backend;
    private readonly AudioFormat _outputFormat;
    private readonly NativeRing<AudioCommand> _commands;
    private readonly NativeRing<AudioEventEntry> _events;
    private readonly ManagedRing<StreamEventEntry> _streamEvents;
    private readonly HandleAllocator _voices;
    private readonly HandleAllocator _scopes;
    private bool _disposed;

    // The caller validated the options. Allocates the managed parts first, so only the native rings need undoing when an
    // allocation fails: a failure part-way frees the ring allocated before it.
    private AudioEngine(IAudioBackend? backend, AudioEngineOptions options, INativeAllocator allocator)
    {
        _owner = ThreadAffinity.CurrentThread();
        _options = options;
        _backend = backend;
        _outputFormat = new AudioFormat(options.SampleRate ?? AudioEngineOptions.DefaultSampleRate, 2);
        int streamSlots = (int)BitOperations.RoundUpToPowerOf2((uint)(StreamEventSlotsPerStream * options.MaxStreams));
        _streamEvents = new ManagedRing<StreamEventEntry>(streamSlots);
        _voices = new HandleAllocator(options.MaxVoices, options.MaxVoices);
        _scopes = new HandleAllocator(options.MaxScopes, options.MaxScopes);
        _commands = new NativeRing<AudioCommand>(options.CommandCapacity, allocator);
        try
        {
            int eventSlots = (int)BitOperations.RoundUpToPowerOf2((uint)((EventSlotsPerVoice * options.MaxVoices) + ExtraEventSlots));
            _events = new NativeRing<AudioEventEntry>(eventSlots, allocator);
        }
        catch
        {
            _commands.Dispose();
            throw;
        }
    }

    /// <summary>Gets the backend the engine was created with.</summary>
    /// <value>The backend, borrowed; <see langword="null"/> for a silent engine.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public IAudioBackend? Backend
    {
        get
        {
            ThrowIfUnusable("AudioEngine.Backend");
            return _backend;
        }
    }

    /// <summary>Gets the mixer's output format: 32-bit float samples, 2 channels.</summary>
    /// <value>
    /// <see cref="AudioEngineOptions.SampleRate"/>, or 48,000 Hz when it is <see langword="null"/>, and 2 channels.
    /// </value>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public AudioFormat OutputFormat
    {
        get
        {
            ThrowIfUnusable("AudioEngine.OutputFormat");
            return _outputFormat;
        }
    }

    /// <summary>Creates an engine on the calling thread, which becomes its owner thread.</summary>
    /// <param name="backend">The backend to play through, borrowed; <see langword="null"/> for a silent engine.</param>
    /// <param name="options">The engine's settings; checked before anything is allocated.</param>
    /// <returns>The engine. The caller owns it and disposes it on the owner thread, before the backend.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/>, its <see cref="AudioEngineOptions.Logger"/> or its
    /// <see cref="AudioEngineOptions.TimeProvider"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An option is outside its range; the message names the option, and nothing was allocated.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator failed; whatever <see cref="Create"/> had allocated before is freed first.
    /// </exception>
    /// <remarks>Allocates the engine's memory (see the type's remarks); opens no device.</remarks>
    public static AudioEngine Create(IAudioBackend? backend, AudioEngineOptions options) => CreateCore(backend, options, null);

    /// <summary>
    /// Disposes the engine on the owner thread: frees the engine's native memory, last of everything it owns. Never
    /// disposes the backend or a given allocator. Later calls do nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the owner thread, disposed or not; nothing is freed then.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("AudioEngine.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Section 9's order: the device, the stream worker, sources, clips and effects come first once they exist; the
        // engine's native memory is freed last. The backend and a given allocator are borrowed and stay as they are, and
        // the engine's own HeapAllocator is stateless, so it holds nothing more to release.
        _events.Dispose();
        _commands.Dispose();
    }

    /// <summary>Gets the options the engine was created with.</summary>
    internal AudioEngineOptions Options => _options;

    /// <summary>Gets the number of slots in the command ring.</summary>
    internal int CommandRingCapacity => _commands.Capacity;

    /// <summary>Gets the number of slots in the audio-event ring.</summary>
    internal int EventRingCapacity => _events.Capacity;

    /// <summary>Gets the number of slots in the worker-to-owner ring.</summary>
    internal int StreamEventRingCapacity => _streamEvents.Capacity;

    /// <summary>Gets the most voice handles the voice table issues at once.</summary>
    internal int VoiceSlots => _voices.MaxSlots;

    /// <summary>Gets the most scope handles the scope table issues at once.</summary>
    internal int ScopeSlots => _scopes.MaxSlots;

    // The tests' seam: defaultAllocator stands in for the engine's own HeapAllocator when the options name none.
    internal static AudioEngine CreateCore(IAudioBackend? backend, AudioEngineOptions options, INativeAllocator? defaultAllocator)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return new AudioEngine(backend, options, options.Allocator ?? defaultAllocator ?? new HeapAllocator());
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
