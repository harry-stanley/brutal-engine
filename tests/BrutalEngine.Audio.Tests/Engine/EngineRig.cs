using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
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
using Xunit;

namespace BrutalEngine.Audio.Tests.Engine;

/// <summary>
/// One engine with a leak-checked allocator, clips to play on it and the log it wrote. The rig also stands in for the
/// audio thread, which doesn't exist yet. A test either renders with <see cref="Render"/>, or has the rig take the commands
/// and report on the voices in the mixer's place, never both: the command ring has one consumer.
/// </summary>
internal sealed class EngineRig : IDisposable
{
    private readonly RecordingSink _sink = new();
    private readonly Logger _logger;
    private readonly List<AudioClip> _clips = [];
    private readonly float _headroom;

    /// <summary>
    /// Creates the engine, without <paramref name="setup"/> with the five built-in buses and no effects. The rows' samples go
    /// far beyond 1, where the mixer clamps them: master is turned down by <paramref name="headroom"/>, and
    /// <see cref="RenderInto"/> turns the output up again. A power of two changes no bit of a sample either way, unless the
    /// sample is so small that it is denormal once it's turned down. With <paramref name="effects"/>, those are what runs in
    /// the setup's slots, on master too before it is turned down. No thread reads the streams, so a test makes the passes of
    /// the stream worker itself, unless <paramref name="startStreams"/> starts one. Without a <paramref name="backend"/> the
    /// engine is silent.
    /// </summary>
    public EngineRig(
        int maxVoices = 64,
        int commandCapacity = 256,
        int sampleRate = 48_000,
        AudioMixerSetup? setup = null,
        float headroom = 65_536f,
        Func<AudioEffectSettings, BusEffect?>? effects = null,
        int maxStreams = 1,
        Action<Thread>? startStreams = null,
        IAudioBackend? backend = null)
    {
        _headroom = headroom;
        _logger = new Logger(new LoggerOptions { Sinks = [_sink], MinimumLevel = LogLevel.Trace });
        EngineMemory = new TrackingAllocator(new HeapAllocator(), "engine");
        ClipMemory = new TrackingAllocator(new HeapAllocator(), "clips");
        Allocator = new FailingAllocator(EngineMemory);
        AudioEngineOptions options = new()
        {
            Logger = _logger,
            Allocator = Allocator,
            MaxVoices = maxVoices,
            MaxStreams = maxStreams,
            CommandCapacity = commandCapacity,
            SampleRate = sampleRate,
            Setup = TurnDown(setup ?? new AudioMixerSetup(), headroom),
        };
        Engine = AudioEngine.CreateCore(backend, options, null, effects, startStreams ?? (static _ => { }));
    }

    public AudioEngine Engine { get; }

    public FailingAllocator Allocator { get; }

    public TrackingAllocator EngineMemory { get; }

    public TrackingAllocator ClipMemory { get; }

    /// <summary>
    /// How many samples of the output the test makes NaN or infinite. The mixer turns each into 0, so only its count tells of
    /// one that a mistake made, such as reading a clip whose memory is freed.
    /// </summary>
    public long NonFiniteSamples { get; set; }

    /// <summary>The events that <see cref="RenderStreams"/> has seen.</summary>
    public List<AudioEvent> Events { get; } = [];

    /// <summary>Whether <see cref="RenderStreams"/> makes the worker's passes on another thread, as the worker's own would.</summary>
    public bool PassesElsewhere { get; init; }

    /// <summary>Every log entry so far, as "Level Category: message".</summary>
    public IReadOnlyList<string> Log => _sink.Entries;

    /// <summary>Whether the log has no memory left: every entry then throws, as a sink's own exception of that kind does.</summary>
    public bool LogIsFull
    {
        set => _sink.IsFull = value;
    }

    /// <summary>The voices' references on a clip, read from its counter: bit 0 is the owner's, the bits above count voices.</summary>
    public static long VoiceReferences(AudioClip clip) => Volatile.Read(ref References(clip)) >> 1;

    public static float Parameter(in AudioCommand command, int word) => BitConverter.UInt32BitsToSingle(command.Parameters[word]);

    /// <summary>A stereo clip, so a limit in samples instead of frames shows. The rig disposes it, once.</summary>
    public AudioClip Clip(int frames = 100, int loopStart = 0) =>
        Clip(ClipPayloadWriter.Int16(2, new short[frames * 2]) with { LoopStart = (uint)loopStart });

    /// <summary>
    /// A clip of the samples in a payload, at the mixer's own rate unless another is given: then its frames are the output's,
    /// one by one. The rig disposes it, once.
    /// </summary>
    public AudioClip Clip(ClipPayloadWriter payload, int? sampleRate = null)
    {
        payload = payload with { SampleRate = (uint)(sampleRate ?? Engine.OutputFormat.SampleRate) };
        AudioClip clip = AudioClip.Load(payload.Write(), ClipMemory, null).Value;
        _clips.Add(clip);
        return clip;
    }

    /// <summary>Renders the next frames, as the audio thread will, and returns their samples: left, then right.</summary>
    public float[] Render(int frames)
    {
        // NaN first, so a sample the mixer doesn't write shows.
        float[] samples = new float[frames * 2];
        Array.Fill(samples, float.NaN);
        RenderInto(samples);
        return samples;
    }

    /// <summary>Renders like <see cref="Render"/>, with an update and a pass of the stream worker before each block.</summary>
    public float[] RenderStreams(int frames)
    {
        float[] samples = new float[frames * 2];
        for (int i = 0; i < samples.Length; i += Mixer.BlockSamples)
        {
            Engine.Update();
            Pass();
            RenderInto(samples.AsSpan(i, Math.Min(Mixer.BlockSamples, samples.Length - i)));
            foreach (AudioEvent e in Engine.Events)
            {
                Events.Add(e);
            }
        }

        return samples;
    }

    /// <summary>Makes a pass of the stream worker.</summary>
    public void Pass()
    {
        if (!PassesElsewhere)
        {
            Engine.Streams.RunOnce();
            return;
        }

        Thread pass = new(Engine.Streams.RunOnce);
        pass.Start();
        Assert.True(pass.Join(TimeSpan.FromSeconds(30)), "The pass didn't end.");
    }

    /// <summary>Renders into <paramref name="samples"/>. Allocates nothing.</summary>
    public void RenderInto(Span<float> samples)
    {
        Engine.Mixer.Render(samples);
        foreach (ref float sample in samples)
        {
            sample *= _headroom;
        }
    }

    /// <summary>The mixer's own record of a voice's slot.</summary>
    public ref MixVoice RecordOf(AudioVoice voice) => ref Voices(Engine.Mixer)[(int)voice.Value.Index];

    /// <summary>The mixer's own record of a bus.</summary>
    public ref MixBus BusOf(AudioBus bus) => ref Buses(Engine.Mixer.Buses)[Table(Engine).SlotOf(bus)];

    /// <summary>Applies a setup with master turned down as in the first one.</summary>
    public Result Apply(AudioMixerSetup setup, IReadOnlyDictionary<string, Func<IAudioEffect>>? customEffects = null) =>
        Engine.ApplySetup(TurnDown(setup, _headroom), customEffects);

    /// <summary>The place in its clip that a voice plays next, in 32.32 fixed point.</summary>
    public ulong PlaceOf(AudioVoice voice) => RecordOf(voice).Cursor.Position;

    /// <summary>Moves the mixer on to a frame, a multiple of 256, as if it had mixed every one before it.</summary>
    public void SkipTo(long frame) => NextFrame(Engine.Mixer) = frame;

    /// <summary>Queues a command that no call of the engine makes.</summary>
    public void Queue(in AudioCommand command) => Staging(Engine).Stage(in command);

    /// <summary>
    /// Fills the ring from the stream worker with failures of voices that never were, as the worker, from one of its sources.
    /// </summary>
    public void FillStreamEvents()
    {
        ManagedRing<StreamEventEntry> ring = StreamEvents(Engine);
        while (ring.TryWrite(new StreamEventEntry(new AudioVoice(new Handle(50, 9)), new EngineError(ErrorKind.Io, "nobody's"))))
        {
            // Until none fits.
        }

        ring.Publish();
    }

    /// <summary>Fills the ring from the audio thread with events of voices that never were, as the audio thread.</summary>
    public void FillAudioEvents()
    {
        NativeRing<AudioEventEntry> ring = AudioEvents(Engine);
        while (ring.TryWrite(new AudioEventEntry { Kind = (int)AudioEventKind.StreamUnderrun, Voice = new Handle(50, 9) }))
        {
            // Until none fits.
        }

        ring.Publish();
    }

    /// <summary>The failures the stream worker has reported and the engine hasn't seen.</summary>
    public int StreamEventCount => StreamEvents(Engine).Count;

    /// <summary>Takes every published command.</summary>
    public List<AudioCommand> TakeCommands()
    {
        List<AudioCommand> taken = [];
        while (Engine.TryTakeCommand(out AudioCommand command))
        {
            taken.Add(command);
        }

        return taken;
    }

    /// <summary>Plays a clip <paramref name="count"/> times; the start frame of play i is i, to tell the commands apart.</summary>
    public AudioVoice[] PlayMany(AudioClip clip, int count)
    {
        var voices = new AudioVoice[count];
        for (int i = 0; i < count; i++)
        {
            voices[i] = Engine.Play(clip, new AudioPlayOptions { StartAt = new AudioTime(i) });
            Assert.True(Engine.IsPlaying(voices[i]));
        }

        return voices;
    }

    /// <summary>Finds the place of what a voice plays, whether or not the voice is still live.</summary>
    public int SourceOf(AudioVoice voice)
    {
        for (int place = 0; place < Engine.Sources.Places; place++)
        {
            if (Engine.Sources[place].Voice == voice.Value)
            {
                return place;
            }
        }

        throw new InvalidOperationException($"No place of the source table is {voice}'s.");
    }

    /// <summary>The ring of a stream that is still in use, whose frames a test can give in the worker's place.</summary>
    public StreamRing RingOf(AudioVoice voice) => Engine.Sources[SourceOf(voice)].Ring!;

    /// <summary>Marks a voice's source done and reports it finished, as the audio thread will when its sound ends.</summary>
    public void Finish(AudioVoice voice, AudioFinishReason reason = AudioFinishReason.Ended)
    {
        Engine.Sources.Finish(SourceOf(voice));
        Engine.ReportVoice(voice.Value, AudioVoiceState.Finished, reason);
    }

    public void Dispose()
    {
        Engine.Dispose();
        foreach (AudioClip clip in _clips)
        {
            clip.Dispose();
        }

        _logger.Dispose();
        EngineMemory.ThrowIfLeaks();
        ClipMemory.ThrowIfLeaks();
        Assert.Equal(NonFiniteSamples, Engine.Mixer.NonFiniteSamples);
    }

    // The engine adds a bus that a setup leaves out behind the others, and master first, so this changes no bus's slot.
    private static AudioMixerSetup TurnDown(AudioMixerSetup setup, float headroom)
    {
        bool hasMaster = setup.Buses.Any(bus => bus.Name == "master");
        AudioBusSetup[] buses = hasMaster ? [.. setup.Buses] : [.. setup.Buses, new() { Name = "master" }];
        return new() { Buses = [.. buses.Select(bus => bus.Name == "master" ? bus with { Volume = bus.Volume / headroom } : bus)] };
    }

    // AudioClip has no reference count to read: this binds to its private field by name at run time.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_references")]
    private static extern ref long References(AudioClip clip);

    // No test can render that far: this binds to the mixer's private field by name at run time.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_nextFrame")]
    private static extern ref long NextFrame(Mixer mixer);

    // A sample tells a place to a few digits only: this binds to the mixer's private property by name at run time.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Voices")]
    private static extern Span<MixVoice> Voices(Mixer mixer);

    // A bus that is left out of a silent block sounds like one that isn't: these bind to private members by name at run time.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_buses")]
    private static extern ref BusTable Table(AudioEngine engine);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Buses")]
    private static extern Span<MixBus> Buses(BusGraph graph);

    // Only the worker writes to its ring: this binds to the engine's private field by name at run time.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_streamEvents")]
    private static extern ref ManagedRing<StreamEventEntry> StreamEvents(AudioEngine engine);

    // As above, for the mixer's ring.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_events")]
    private static extern ref NativeRing<AudioEventEntry> AudioEvents(AudioEngine engine);

    // The engine queues only what its calls ask for: this binds to its private field by name at run time.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_staging")]
    private static extern ref CommandStaging Staging(AudioEngine engine);

    private sealed class RecordingSink : ILogSink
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
