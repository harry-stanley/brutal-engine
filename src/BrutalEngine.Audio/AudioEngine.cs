using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Streaming;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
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
/// The engine opens no device yet, so nothing asks its mixer for sound: the plays, the calls that change a voice
/// and <see cref="Update"/> queue and publish what the mixer will read, but nothing is heard, <see cref="Time"/> stays 0,
/// every voice stays <see cref="AudioVoiceState.Pending"/> unless it is stolen or rejected, and the published commands stay
/// in their ring.
/// </para>
/// <para>
/// Memory: <see cref="Create"/> allocates everything the engine keeps: the command ring and the staging buffer
/// (<see cref="AudioEngineOptions.CommandCapacity"/> commands of 64 bytes each), the audio-event ring (2 x
/// <see cref="AudioEngineOptions.MaxVoices"/> + 64 slots, rounded up to a power of two), a completion word and a frame of 8
/// bytes each per voice, the mixer's two blocks of 256 stereo frames, its 9,000 stereo frames for a stream (72,000 bytes) and its
/// record of each voice and each fade slot (a quarter of
/// <see cref="AudioEngineOptions.MaxVoices"/>, at least 8), and a block of 256 stereo frames, 2 KiB, with a small record for
/// each bus of <see cref="AudioEngineOptions.Setup"/> in native memory, the effects of the buses, of which each limiter
/// has 1 ms of sound in native memory, and the worker-to-owner ring (4 x
/// <see cref="AudioEngineOptions.MaxStreams"/> slots, rounded up to a power of two), the voice, scope and bus tables, the
/// table of what the voices play (2 x <see cref="AudioEngineOptions.MaxVoices"/> places and one per fade slot) and the one of
/// effects and setups that change (512 places), and two lists of 4 x <see cref="AudioEngineOptions.MaxVoices"/> + 64
/// <see cref="Events"/>, in managed memory. <see cref="SetBusEffect"/> allocates the effect of another
/// kind, and nothing for new settings of the same kind; <see cref="ApplySetup"/> allocates the new setup's buses and new
/// effects. What they allocate is freed once it is replaced. Only the staging buffer, which holds the
/// calls made since the last <see cref="Update"/> and those the command ring had no room for, grows after that: it doubles
/// when a call, or the stop of a disposed clip, finds it full (one frame with many calls, or a mixer that doesn't take
/// them), keeps its new size, and logs the first growth once, at <c>Warning</c> in the <c>Audio</c> category. Apart from a
/// growth and a call that throws, <see cref="Update"/>, <see cref="Events"/>, the play of a clip, the calls that take a voice and
/// those that find a bus allocate nothing. An update that disposes replaced buses and effects frees their memory. The play of a
/// stream allocates its ring, 128 KiB of native memory that is freed once its source is disposed, a small record, and the stream
/// thread when it is the first. <see cref="OpenStream"/> allocates a small record. The stream thread allocates native memory of the
/// payload's encoded length when it starts such a source, and the backend what its decoder needs; reading it then allocates
/// nothing but what the decoder does.
/// <see cref="Setup"/> allocates when it is first read after a change.
/// <see cref="Dispose"/> frees the native memory.
/// </para>
/// <para>
/// Threading: the thread that calls <see cref="Create"/> owns the engine. Every member, <see cref="Dispose"/> included,
/// throws <see cref="WrongThreadException"/> naming it when called from another thread, in every build, before it
/// checks whether the engine is disposed. The sources of streams are called on a thread of the engine's own, so they can't call
/// the engine: the exception ends their stream. For the sources of <see cref="OpenStream"/> that thread also calls the allocator
/// and <see cref="IAudioBackend.CreateDecoder"/>.
/// </para>
/// </remarks>
public sealed class AudioEngine : IAudioEngine
{
    // The ring sizes of docs/design/audio.md section 4: the audio-event ring holds 2 x MaxVoices + 64 entries and the
    // worker-to-owner ring 4 x MaxStreams, each rounded up to the power of two a ring needs.
    private const int EventSlotsPerVoice = 2;
    private const int ExtraEventSlots = 64;
    private const int StreamEventSlotsPerStream = 4;

    // The list the game reads has room for 4 x MaxVoices + 64 events: the ends of all voices, and as many plays again that steal
    // a voice or are rejected, with something to spare.
    private const int EventRoomPerVoice = 4;

    // The source table of the same section has room for the live voices, for as many stolen ones that the mixer still has to
    // hear of, and for those in the fade slots.
    private const int SourcesPerVoice = 2;

    private const string LogCategoryName = "Audio";

    private readonly ThreadAffinity _owner;
    private readonly AudioEngineOptions _options;
    private readonly IAudioBackend? _backend;
    private readonly AudioFormat _outputFormat;
    private readonly NativeRing<AudioCommand> _commands;
    private readonly NativeRing<AudioEventEntry> _events;
    private readonly ManagedRing<StreamEventEntry> _streamEvents;
    private readonly StreamWorker _streams;
    private readonly EventList _eventList;
    private readonly CommandStaging _staging;
    private readonly VoiceTable _voices;
    private readonly SourceTable _sources;
    private readonly EffectTable _effects;
    private readonly Func<AudioEffectSettings, BusEffect?> _makeEffect;
    private readonly Mixer _mixer;
    private readonly HandleAllocator _scopes;
    private readonly INativeAllocator _allocator;
    private readonly LogCategory _log;

    // The game's effects that aren't disposed yet, wherever they are by now: the graphs' slots belong to the audio thread.
    private readonly List<CustomBusEffect> _customEffects = [];
    private BusTable _buses;
    private AudioTime _time;
    private bool _disposed;

    // Whether a factory or an effect's Prepare runs, in the middle of ApplySetup.
    private bool _makesEffect;

    // Whether an update is running, which can dispose an effect that calls the next one.
    private bool _isUpdating;

    // The caller validated the options, which gave the buses. The log category, which a disposed logger refuses, comes before
    // any native block, and a failure part-way frees the blocks allocated before it and disposes the effects.
    private AudioEngine(
        IAudioBackend? backend,
        AudioEngineOptions options,
        ResolvedBus[] buses,
        INativeAllocator allocator,
        Func<AudioEffectSettings, BusEffect?>? effects,
        Action<Thread>? startStreamThread)
    {
        _owner = ThreadAffinity.CurrentThread();
        _options = options;
        _backend = backend;
        _allocator = allocator;
        _log = options.Logger.CreateCategory(LogCategoryName);
        _outputFormat = new AudioFormat(options.SampleRate ?? AudioEngineOptions.DefaultSampleRate, 2);
        int streamSlots = (int)BitOperations.RoundUpToPowerOf2((uint)(StreamEventSlotsPerStream * options.MaxStreams));
        _streamEvents = new ManagedRing<StreamEventEntry>(streamSlots);
        _scopes = new HandleAllocator(options.MaxScopes, options.MaxScopes);
        _buses = new BusTable(options.Setup, buses, null);
        _buses.HandOut(null);
        _effects = new EffectTable();
        _eventList = new EventList((EventRoomPerVoice * options.MaxVoices) + ExtraEventSlots);
        _makeEffect = effects ?? (settings => BusEffect.Create(settings, _outputFormat.SampleRate, allocator));
        _voices = new VoiceTable(options.MaxVoices, allocator);
        BusGraph? graph = null;
        try
        {
            _streams = new StreamWorker(options.MaxStreams, _streamEvents, _log, startStreamThread);
            _sources = new SourceTable((SourcesPerVoice * options.MaxVoices) + Mixer.FadeSlotsFor(options.MaxVoices), _streams);
            _commands = new NativeRing<AudioCommand>(options.CommandCapacity, allocator);
            int eventSlots = (int)BitOperations.RoundUpToPowerOf2((uint)((EventSlotsPerVoice * options.MaxVoices) + ExtraEventSlots));
            _events = new NativeRing<AudioEventEntry>(eventSlots, allocator);
            _staging = new CommandStaging(options.CommandCapacity, allocator, _log);
            graph = new BusGraph(buses, _buses, allocator, (bus, slot) => _makeEffect(bus.Effects[slot]));

            // Throws when a sink of the logger runs out of memory. It comes before the mixer, which isn't freed below.
            WarnOfMissingFactories(buses, graph);
            _mixer = new Mixer(_commands, _events, _voices, _sources, _effects, graph, _outputFormat.SampleRate, allocator);
        }
        catch
        {
            graph?.Dispose();
            _staging?.Dispose();
            _events?.Dispose();
            _commands?.Dispose();
            _streams?.Dispose();
            _voices.Dispose();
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

    /// <inheritdoc />
    public AudioTime Time
    {
        get
        {
            ThrowIfUnusable("AudioEngine.Time");
            return _time;
        }
    }

    /// <inheritdoc />
    public ReadOnlySpan<AudioEvent> Events
    {
        get
        {
            ThrowIfUnusable("AudioEngine.Events");
            return _eventList.Current;
        }
    }

    /// <inheritdoc />
    public AudioBus Master
    {
        get
        {
            ThrowIfUnusable("AudioEngine.Master");
            return _buses.Master;
        }
    }

    /// <inheritdoc />
    public AudioMixerSetup Setup
    {
        get
        {
            ThrowIfUnusable("AudioEngine.Setup");
            return _buses.Setup;
        }
    }

    /// <summary>Creates an engine on the calling thread, which becomes its owner thread.</summary>
    /// <param name="backend">The backend to play through, borrowed; <see langword="null"/> for a silent engine.</param>
    /// <param name="options">The engine's settings; checked before any native memory is allocated.</param>
    /// <returns>The engine. The caller owns it and disposes it on the owner thread, before the backend.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/>, its <see cref="AudioEngineOptions.Logger"/>, its
    /// <see cref="AudioEngineOptions.TimeProvider"/> or its <see cref="AudioEngineOptions.Setup"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An option is outside its range; the message names the option, and nothing was allocated.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="AudioEngineOptions.Setup"/> breaks a rule. The message is the one <see cref="AudioMixerSetup.FromJson"/> gives
    /// for a file that breaks it, and names the bus if the fault is in one; no native memory was allocated.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// <see cref="AudioEngineOptions.Logger"/> is disposed; no native memory was allocated.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="AudioEngineOptions.Logger"/> already holds 1,024 categories, none of them <c>Audio</c>; no native
    /// memory was allocated.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator failed; whatever <see cref="Create"/> had allocated before is freed first.
    /// </exception>
    /// <remarks>Allocates the engine's memory (see the type's remarks); opens no device.</remarks>
    public static AudioEngine Create(IAudioBackend? backend, AudioEngineOptions options) => CreateCore(backend, options, null);

    /// <inheritdoc />
    public void Update()
    {
        ThrowIfUnusable("AudioEngine.Update");
        _eventList.ClearCurrent();

        // An effect may call this again when it is disposed in here. Only the outer update shows the events, those that the
        // inner one found too: exchanged twice, they would be gone.
        bool isInner = _isUpdating;
        _isUpdating = true;
        try
        {
            UpdateVoicesAndEffects();
        }
        finally
        {
            _isUpdating = isInner;
        }

        // Behind all that can throw: the events of an update that did wait for the next one.
        if (!isInner)
        {
            _eventList.Swap();
        }
    }

    /// <inheritdoc />
    public AudioVoice Play(AudioClip clip, in AudioPlayOptions options)
    {
        ThrowIfUnusable("AudioEngine.Play");
        ArgumentNullException.ThrowIfNull(clip);
        ObjectDisposedException.ThrowIf(clip.IsDisposed, clip);
        options.Validate();
        ThrowIfPastEnd(clip, options);
        int bus = _buses.SlotForClip(options.Bus);
        if (!TryFindRoom(options.Priority, out Handle stolen))
        {
            return Reject();
        }

        // What can fail comes first, so a call that throws steals no voice and leaves no command, reference or handle behind:
        // the staging buffer's growth, then the reference, which a Dispose of the clip on another thread can still refuse.
        _staging.EnsureRoom();
        clip.AddVoiceReference();
        VoiceSource source = new()
        {
            Clip = clip,
            StartFrame = options.StartFrame,
            LoopStartFrame = options.LoopStartFrame < 0 ? clip.LoopStartFrame : options.LoopStartFrame,
            Loops = options.Loops,
            Bus = bus,
        };
        return StartVoice(source, in options, stolen);
    }

    /// <inheritdoc />
    public AudioVoice Play(IAudioStreamSource source, in AudioPlayOptions options)
    {
        ThrowIfUnusable("AudioEngine.Play");
        ArgumentNullException.ThrowIfNull(source);
        if (_streams.Has(source))
        {
            throw new ArgumentException("The engine already plays this source, or hasn't disposed it yet.", nameof(source));
        }

        if (source is CookedStream cooked && cooked.Engine != this)
        {
            throw new ArgumentException("Another engine opened this source, and only that one can play it.", nameof(source));
        }

        options.Validate();
        int bus = _buses.SlotForStream(options.Bus);
        if (_sources.FindStreamSlot() < 0)
        {
            Collect();
        }

        int slot = _sources.FindStreamSlot();
        if (slot < 0 || !TryFindRoom(options.Priority, out Handle stolen))
        {
            // The disposal comes last: it is the game's code, and it may call the engine.
            AudioVoice rejected = Reject();
            StreamFeed.DisposeSource(source, _log);
            return rejected;
        }

        // As for a clip, what can fail comes first: a stolen voice can't be given back, and neither can a source that the worker
        // has.
        StreamRing ring = new(_allocator);
        try
        {
            StreamFeed feed = _streams.Prepare(source, new AudioStreamStart(options.StartFrame, options.Loops, options.LoopStartFrame), ring);
            _staging.EnsureRoom();
            _streams.Start();
            AudioVoice voice = StartVoice(new VoiceSource { Ring = ring, StreamSlot = slot, Bus = bus }, in options, stolen);
            _streams.Add(slot, voice, feed);
            return voice;
        }
        catch
        {
            ring.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public IAudioStreamSource OpenStream(Stream payload)
    {
        ThrowIfUnusable("AudioEngine.OpenStream");
        ArgumentNullException.ThrowIfNull(payload);
        if (!payload.CanRead)
        {
            throw new ArgumentException("The stream can't be read.", nameof(payload));
        }

        return new CookedStream(this, payload, _backend, _backend?.Codecs ?? AudioCodecs.None, _allocator);
    }

    /// <inheritdoc />
    public bool Stop(AudioVoice voice) => Stop(voice, AudioTime.Immediate, 0f);

    /// <inheritdoc />
    public bool Stop(AudioVoice voice, AudioTime at, float fadeSeconds)
    {
        ThrowIfUnusable("AudioEngine.Stop");
        ThrowIfOutside(fadeSeconds, 0f, 60f);
        return Queue(AudioCommandKind.Stop, voice, AudioCommand.FadeWord, BitConverter.SingleToUInt32Bits(fadeSeconds), at.Frame);
    }

    /// <inheritdoc />
    public bool SetPaused(AudioVoice voice, bool paused)
    {
        ThrowIfUnusable("AudioEngine.SetPaused");
        return Queue(AudioCommandKind.SetPaused, voice, AudioCommand.PausedWord, paused ? 1u : 0u);
    }

    /// <inheritdoc />
    public bool SetVolume(AudioVoice voice, float volume)
    {
        ThrowIfUnusable("AudioEngine.SetVolume");
        ThrowIfOutside(volume, 0f, 4f);
        return Queue(AudioCommandKind.SetVolume, voice, AudioCommand.VolumeWord, BitConverter.SingleToUInt32Bits(volume));
    }

    /// <inheritdoc />
    public bool SetPitch(AudioVoice voice, float pitch)
    {
        ThrowIfUnusable("AudioEngine.SetPitch");
        ThrowIfOutside(pitch, 0.25f, 4f);
        return Queue(AudioCommandKind.SetPitch, voice, AudioCommand.PitchWord, BitConverter.SingleToUInt32Bits(pitch));
    }

    /// <inheritdoc />
    public bool SetPan(AudioVoice voice, float pan)
    {
        ThrowIfUnusable("AudioEngine.SetPan");
        ThrowIfOutside(pan, -1f, 1f);
        return Queue(AudioCommandKind.SetPan, voice, AudioCommand.PanWord, BitConverter.SingleToUInt32Bits(pan));
    }

    /// <inheritdoc />
    public bool SetPosition(AudioVoice voice, Vector2 position)
    {
        ThrowIfUnusable("AudioEngine.SetPosition");
        return false;
    }

    /// <inheritdoc />
    public bool IsPlaying(AudioVoice voice)
    {
        ThrowIfUnusable("AudioEngine.IsPlaying");
        return _voices.IsPlaying(voice.Value);
    }

    /// <inheritdoc />
    public AudioVoiceState GetState(AudioVoice voice)
    {
        ThrowIfUnusable("AudioEngine.GetState");
        return _voices.GetState(voice.Value);
    }

    /// <inheritdoc />
    public AudioBus GetBus(string name)
    {
        ThrowIfUnusable("AudioEngine.GetBus");
        ArgumentNullException.ThrowIfNull(name);
        return _buses.TryGet(name, out AudioBus bus)
            ? bus
            : throw new ArgumentException($"The mixer setup has no bus '{AudioMixerSetup.Printable(name)}'.", nameof(name));
    }

    /// <inheritdoc />
    public bool TryGetBus(string name, out AudioBus bus)
    {
        ThrowIfUnusable("AudioEngine.TryGetBus");
        ArgumentNullException.ThrowIfNull(name);
        return _buses.TryGet(name, out bus);
    }

    /// <inheritdoc />
    public Result SetBusEffect(AudioBus bus, int slot, in AudioEffectSettings settings)
    {
        ThrowIfUnusable("AudioEngine.SetBusEffect");
        int index = _buses.SlotOf(bus);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, AudioMixerSetup.MaxEffects);
        if (!settings.TryValidate(out string? field))
        {
            throw new ArgumentOutOfRangeException(nameof(settings), $"The {settings.Kind} effect's {field} isn't valid.");
        }

        if (settings.Kind is AudioEffectKind.Custom or AudioEffectKind.Reverb)
        {
            return new EngineError(ErrorKind.Unsupported, $"SetBusEffect can't make a {settings.Kind} effect");
        }

        AudioCommand command = new() { Kind = AudioCommandKind.ConfigureEffect };
        command.Parameters[AudioCommand.BusWord] = (uint)index;
        command.Parameters[AudioCommand.EffectSlotWord] = (uint)slot;
        if (settings.Kind != _buses.KindOf(index, slot))
        {
            if (!_effects.HasFreePlace)
            {
                return NoFreePlace();
            }

            // What can fail comes first, so a call that throws leaves no effect and no command behind.
            _staging.EnsureRoom();
            command.Kind = AudioCommandKind.ReplaceEffect;
            command.Parameters[AudioCommand.EffectWord] = (uint)_effects.Add(MakeEffect(in settings));
            _staging.Stage(in command);
        }
        else if (settings.Kind != AudioEffectKind.None)
        {
            command.SetEffectSettings(in settings);
            _staging.Stage(in command);
        }

        _buses.SetEffect(index, slot, in settings);
        return Result.Success;
    }

    /// <inheritdoc />
    public Result ApplySetup(AudioMixerSetup setup, IReadOnlyDictionary<string, Func<IAudioEffect>>? customEffects)
    {
        ThrowIfUnusable("AudioEngine.ApplySetup");
        ArgumentNullException.ThrowIfNull(setup);
        Result<ResolvedBus[]> buses = setup.Resolve();
        if (buses.TryGetError(out EngineError error))
        {
            return error;
        }

        if (!_effects.HasFreePlace)
        {
            return NoFreePlace();
        }

        // What can fail comes first, so a call that throws leaves no effect, no memory and no command behind.
        _staging.EnsureRoom();
        BusTable table = new(setup, buses.Value, _buses);
        BusGraph graph = new(buses.Value, table, _allocator, (bus, slot) => _makeEffect(bus.Effects[slot]) ?? MakeCustomEffect(bus, slot, customEffects));
        AudioCommand command = new() { Kind = AudioCommandKind.ReplaceGraph };
        command.Parameters[AudioCommand.EffectWord] = (uint)_effects.AddGraph(graph);
        _staging.Stage(in command);
        table.HandOut(_buses);
        _buses = table;
        WarnOfMissingFactories(buses.Value, graph);
        return Result.Success;
    }

    /// <summary>
    /// Disposes the engine on the owner thread: ends the stream thread, which disposes every source it still has first, releases
    /// every reference its voices hold on clips, so a clip disposed before frees its samples now, then frees the engine's native
    /// memory. Waits for the call of a source that the stream thread is in, however long that takes. Never disposes a clip, the backend or a given
    /// allocator. Later calls do nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the owner thread, disposed or not; nothing is freed then.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Called by a factory of a custom effect or by its <see cref="IAudioEffect.Prepare"/>; nothing is freed then.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// A custom effect threw, and a sink of the logger had no memory left for that. Everything is freed all the same.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("AudioEngine.Dispose");
        if (_disposed)
        {
            return;
        }

        ThrowIfMakesEffect("AudioEngine.Dispose");
        _disposed = true;

        // Section 9's order: the device first once it exists, then the stream worker with the sources, which writes to the rings
        // until then, then the voices' clips and rings, then the effects: those of the graph the mixer uses by now, then the
        // replaced ones and those it never took, with their graphs. The engine's native memory is freed last. The backend and a
        // given allocator are borrowed and stay as they are, and the engine's own HeapAllocator is stateless, so it holds
        // nothing more to release.
        _streams.Dispose();
        _sources.Dispose();
        _mixer.Buses.Dispose();
        _effects.Dispose();
        _voices.Dispose();
        _mixer.Dispose();
        _staging.Dispose();
        _events.Dispose();
        _commands.Dispose();
        ReportCustomEffects();
    }

    /// <summary>Gets the options the engine was created with.</summary>
    internal AudioEngineOptions Options => _options;

    /// <summary>Gets the mixer, which the tests render through until the engine opens a device.</summary>
    internal Mixer Mixer => _mixer;

    /// <summary>Gets the stream worker, whose passes a test can make itself.</summary>
    internal StreamWorker Streams => _streams;

    /// <summary>Gets the number of slots in the command ring.</summary>
    internal int CommandRingCapacity => _commands.Capacity;

    /// <summary>Gets the number of slots in the audio-event ring.</summary>
    internal int EventRingCapacity => _events.Capacity;

    /// <summary>Gets the number of slots in the worker-to-owner ring.</summary>
    internal int StreamEventRingCapacity => _streamEvents.Capacity;

    /// <summary>Gets the most voice handles the voice table issues at once.</summary>
    internal int VoiceSlots => _voices.Slots;

    /// <summary>Gets the number of live voices.</summary>
    internal int LiveVoices => _voices.LiveCount;

    /// <summary>Gets the number of voices that lost their slot to a new one.</summary>
    internal long VoicesStolen => _voices.StolenCount;

    /// <summary>Gets the number of voices that a play rejected.</summary>
    internal long VoicesRejected => _voices.RejectedCount;

    /// <summary>Gets the number of commands staged for a later <see cref="Update"/>.</summary>
    internal int StagedCommands => _staging.Count;

    /// <summary>Gets the number of commands the staging buffer holds before it grows.</summary>
    internal int StagingCapacity => _staging.Capacity;

    /// <summary>Gets the most scope handles the scope table issues at once.</summary>
    internal int ScopeSlots => _scopes.MaxSlots;

    // The tests' seam: defaultAllocator stands in for the engine's own HeapAllocator when the options name none, and effects
    // makes the effects that run in the buses' slots, those of SetBusEffect too, instead of BusEffect.Create. startStreamThread
    // starts the stream worker's thread; one that does nothing leaves the worker's passes to the test.
    internal static AudioEngine CreateCore(
        IAudioBackend? backend,
        AudioEngineOptions options,
        INativeAllocator? defaultAllocator,
        Func<AudioEffectSettings, BusEffect?>? effects = null,
        Action<Thread>? startStreamThread = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ResolvedBus[] buses = options.Validate();
        return new AudioEngine(backend, options, buses, options.Allocator ?? defaultAllocator ?? new HeapAllocator(), effects, startStreamThread);
    }

    /// <summary>
    /// The audio side's end of the command ring: takes the oldest published command. For tests that stand in for the
    /// mixer: the ring has one consumer, so they don't render.
    /// </summary>
    /// <param name="command">The command, when there was one; otherwise <see langword="default"/>.</param>
    /// <returns><see langword="false"/> when no published command is left.</returns>
    internal bool TryTakeCommand(out AudioCommand command) => _commands.TryRead(out command);

    /// <summary>
    /// Gets what the voices play. For tests that stand in for the mixer, which alone reads it and marks its places done
    /// otherwise.
    /// </summary>
    internal SourceTable Sources => _sources;

    /// <summary>Gets the number of events that fit between two updates.</summary>
    internal int EventRoom => _eventList.Room;

    /// <summary>Gets the number of events that found no room, over the engine's life, the mixer's and the stream worker's included.</summary>
    internal long DroppedEvents => _eventList.DroppedCount + _events.DroppedCount + _streamEvents.DroppedCount;

    /// <summary>Gets what the owner thread notes of the voice in a slot.</summary>
    /// <param name="voice">A voice this engine issued.</param>
    /// <returns>The entry of the voice's slot, which can have another voice by now.</returns>
    internal VoiceEntry GetEntry(Handle voice) => _voices[voice];

    /// <summary>
    /// The audio side's report on a voice, which the owner thread reads in <see cref="GetState"/> and
    /// <see cref="Update"/>. For tests that stand in for the mixer, which makes every report otherwise.
    /// </summary>
    /// <param name="voice">A voice whose play command the audio side has taken.</param>
    /// <param name="state">
    /// Its state. Before it reports <see cref="AudioVoiceState.Finished"/>, the audio side marks the voice's source done.
    /// </param>
    /// <param name="reason">Why it finished; <see cref="AudioFinishReason.None"/> with any other state.</param>
    /// <param name="frame">The first frame without it, when it has finished.</param>
    internal void ReportVoice(Handle voice, AudioVoiceState state, AudioFinishReason reason, long frame = 0) =>
        _voices.Report(voice, state, reason, frame);

    // In the order of AudioPlayOptions.Validate, which has checked both frames against the options' own ranges.
    private static void ThrowIfPastEnd(AudioClip clip, in AudioPlayOptions options)
    {
        bool loop = options.LoopStartFrame >= clip.FrameCount;
        if (loop || options.StartFrame >= clip.FrameCount)
        {
            string option = loop ? nameof(options.LoopStartFrame) : nameof(options.StartFrame);
            throw new ArgumentOutOfRangeException(
                nameof(options),
                loop ? options.LoopStartFrame : options.StartFrame,
                string.Create(CultureInfo.InvariantCulture, $"AudioPlayOptions.{option} must be less than the clip's FrameCount ({clip.FrameCount})."));
        }
    }

    private static void ThrowIfOutside(float value, float min, float max, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        // Accepts what is inside rather than rejecting what is outside: every comparison with NaN is false.
        if (!(value >= min && value <= max))
        {
            throw new ArgumentOutOfRangeException(
                paramName, value, string.Create(CultureInfo.InvariantCulture, $"The value must be from {min} to {max}."));
        }
    }

    private static EngineError NoFreePlace() =>
        new(ErrorKind.Unavailable, $"{EffectTable.Places} effect changes are waiting for the mixer");

    // Makes the effect that a setup names, ready for its first block, or returns null when the game has no factory for it.
    private CustomBusEffect? MakeCustomEffect(AudioBusSetup bus, int slot, IReadOnlyDictionary<string, Func<IAudioEffect>>? factories)
    {
        AudioEffectSettings settings = bus.Effects[slot];
        if (settings.Kind != AudioEffectKind.Custom || factories is null || !factories.TryGetValue(settings.CustomName, out Func<IAudioEffect>? factory))
        {
            return null;
        }

        // The object around the effect comes first, and its place in the list: once the effect is made, nothing can keep it from
        // being disposed, not even that there is no memory left.
        CustomBusEffect custom = new(settings.CustomName, bus.Name, slot, _log);
        _customEffects.Add(custom);
        try
        {
            _makesEffect = true;
            try
            {
                IAudioEffect effect = factory() ?? throw new InvalidOperationException($"The factory of the custom effect '{settings.CustomName}' returned null.");
                custom.Take(effect);
                effect.Prepare(_outputFormat, Mixer.BlockFrames);
            }
            finally
            {
                // Before the disposal below, in which an effect may call the engine.
                _makesEffect = false;
            }

            return custom;
        }
        catch
        {
            custom.Dispose();
            throw;
        }
    }

    private void WarnOfMissingFactories(ReadOnlySpan<ResolvedBus> buses, BusGraph graph)
    {
        for (int i = 0; i < buses.Length; i++)
        {
            AudioBusSetup bus = buses[i].Bus;
            for (int slot = 0; slot < bus.Effects.Count; slot++)
            {
                if (bus.Effects[slot].Kind == AudioEffectKind.Custom && graph.IsEmpty(i, slot))
                {
                    _log.Warning($"Bus '{bus.Name}' has the custom effect '{bus.Effects[slot].CustomName}' in slot {slot}, but there is no factory for it, so the slot passes sound through.");
                }
            }
        }
    }

    private void UpdateVoicesAndEffects()
    {
        // Publishing first gets this frame's commands to the audio thread sooner. A slot that is freed after it, or stolen,
        // can't mix up two voices: only a later Play takes the slot, and its command is staged behind every command of the
        // voice before. What is staged is published even when a stop finds no room, which makes room for it in the next Update.
        try
        {
            _voices.StopDisposed(_staging);
        }
        finally
        {
            _staging.PublishTo(_commands);
        }

        Collect();
        _effects.CollectDone();

        // Read behind the voices' reports: an event is then one block after this time at most.
        _time = _mixer.NextFrame;
        ReportCustomEffects();
    }

    // Comes after what is replaced was disposed, so that the engine lets go of a game's object in the same update. What an
    // effect threw in its last block can be read by then. Only the swap of the events comes later, because this throws when a
    // sink of the logger runs out of memory. The next update then reports what is left.
    private void ReportCustomEffects()
    {
        foreach (CustomBusEffect effect in _customEffects)
        {
            effect.Report();
        }

        _ = _customEffects.RemoveAll(static effect => effect.IsDisposed);
    }

    // Looks for a voice slot and a source place for a new voice, and changes nothing but what has finished. The stolen voice is
    // the one whose slot the new voice gets; null when a slot is free.
    private bool TryFindRoom(byte priority, out Handle stolen)
    {
        if (!_voices.HasFreeSlot || !_sources.HasFreePlace)
        {
            // What has finished since the last Update makes room before a voice is stolen.
            Collect();
        }

        stolen = _voices.HasFreeSlot ? default : _voices.FindCandidate(priority);
        return _sources.HasFreePlace && (_voices.HasFreeSlot || !stolen.IsNull);
    }

    private AudioVoice Reject()
    {
        Handle rejected = _voices.Reject();
        AddFinished(rejected, AudioFinishReason.Rejected);
        return new AudioVoice(rejected);
    }

    // Gives a source its voice and queues the play. Never throws behind TryFindRoom and the staging buffer's EnsureRoom.
    private AudioVoice StartVoice(VoiceSource source, in AudioPlayOptions options, Handle stolen)
    {
        VoiceEntry entry = new() { Clip = source.Clip, Priority = options.Priority };
        source.Voice = stolen.IsNull ? _voices.Add(in entry) : _voices.Steal(stolen, in entry);
        if (!stolen.IsNull)
        {
            AddFinished(stolen, AudioFinishReason.Stolen);
        }

        AudioCommand command = new() { Kind = AudioCommandKind.Play, Voice = source.Voice, Frame = options.StartAt.Frame };
        command.SetParameter(AudioCommand.VolumeWord, options.Volume);
        command.SetParameter(AudioCommand.PitchWord, options.Pitch);
        command.SetParameter(AudioCommand.PanWord, options.Pan);
        command.SetParameter(AudioCommand.FadeWord, options.FadeInSeconds);
        command.Parameters[AudioCommand.PausedWord] = options.StartPaused ? 1u : 0u;
        command.Parameters[AudioCommand.SourceWord] = (uint)_sources.Add(in source);
        _staging.Stage(in command);
        return new AudioVoice(source.Voice);
    }

    // For a voice that ends in a call of the game: the mixer has no part in it, so the time is the one the game knows.
    private void AddFinished(Handle voice, AudioFinishReason reason)
    {
        AudioEvent finished = new(AudioEventKind.VoiceFinished, new AudioVoice(voice), reason, _time, null);
        _eventList.Add(in finished);
    }

    // The mixer is done with a voice's clip before it reports the voice finished, so in this order one call sees both.
    private void Collect()
    {
        _voices.CollectFinished(_eventList, _events, _streamEvents, _time);
        _sources.CollectDone();
    }

    // Makes an effect that is ready for its first block.
    private BusEffect? MakeEffect(in AudioEffectSettings settings)
    {
        BusEffect? effect = _makeEffect(settings);
        try
        {
            effect?.Configure(in settings);
            return effect;
        }
        catch
        {
            effect?.Dispose();
            throw;
        }
    }

    // Stages a command with one parameter, unless the voice has finished or is default.
    private bool Queue(AudioCommandKind kind, AudioVoice voice, int word, uint bits, long frame = 0)
    {
        if (!_voices.IsPlaying(voice.Value))
        {
            return false;
        }

        AudioCommand command = new() { Kind = kind, Voice = voice.Value, Frame = frame };
        command.Parameters[word] = bits;
        _staging.Stage(in command);
        return true;
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfMakesEffect(apiName);
    }

    // The setup that is being made has decided by then what goes on from the one before, and from which slots.
    private void ThrowIfMakesEffect(string apiName)
    {
        if (_makesEffect)
        {
            throw new InvalidOperationException(
                $"{apiName} was called by a factory or an effect's Prepare, but a custom effect can't call the engine that is making it.");
        }
    }
}
