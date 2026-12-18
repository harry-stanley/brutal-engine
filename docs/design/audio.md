# Design: audio (`BrutalEngine.Audio`, backend `BrutalEngine.Audio.Sdl3`)

## Purpose

`BrutalEngine.Audio` is the engine's audio library: the game-facing engine (`IAudioEngine`), our real-time mixer behind it, the clip and streaming-source types, and the device abstraction a backend implements ([ADR-0004](../adr/0004-audio.md), [Architecture 3.11](../03-architecture.md#311-audio-brutalengineaudio-backend-audiosdl3)). `BrutalEngine.Audio.Sdl3` is its backend: an SDL3 audio stream as the device, and SDL3_mixer as a decoder for streamed Ogg Vorbis ([ADR-0017](../adr/0017-audio-decoding.md)). Audio is an L2 library and Audio.Sdl3 an L2 backend whose only engine edge is Audio.Sdl3 -> Audio (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:18`, `:23`, `:55`). Audio references only Core; only hosts and tools reference the backend.

This note is the API sketch for the Audio and Audio.Sdl3 code issues (section 12). Signatures are the contract; XML docs, `PublicAPI.Unshipped.txt` entries, argument validation and tests follow the usual rules ([Coding standards](../07-coding-standards.md#public-api-design)). It references, and doesn't redefine, the contracts of the [errors](errors.md), [handles](handles.md), [memory](memory.md) and [logging](logging.md) notes, the [runtime note](runtime.md) and the [platform note](platform.md). Merging it is the maintainer's approval of the API.

- Audio failure is degradable, "continuing without audio" (`docs/03-architecture.md:57`), and Audio is host-agnostic: it has no loop or window of its own (section 8).
- The Runtime wires Audio by default in M2 ([Roadmap, M2](../09-roadmap.md#m2-2d-essentials-03), and the scope update on #281): its reserved step 80 starts and stops the engine and a default module drives it each frame; a game can configure, replace or remove that default ([ADR-0019](../adr/0019-levels-of-control.md)). Section 8 states what Audio needs from the Runtime; the runtime note's revision is a separate issue. Platform isn't frozen any more, so this note could ask Platform for changes; it needs none (section 7).
- **Asset contract** (fixed with the [assets note](assets.md#9-gpu-resources-and-audio), #282): **Audio owns** the decoded-clip type `AudioClip` (PCM in `INativeAllocator` memory), the streaming-source contract (`IAudioStreamSource`, how a decoder feeds a streaming voice), their public creation APIs, and the cooked payload layouts they read (`ACLP` and `ASTM`, sections 1 and 5). **Assets owns** the loader contract and the audio-clip and stream loaders, which live in `BrutalEngine.Assets` and call Audio's public API; Audio, at L2, can't reference Assets. Saved data refers to clips as `AssetRef<AudioClip>` (#282).
- **The projects** (ADR-0016 at 0.3): `src/BrutalEngine.Audio/BrutalEngine.Audio.csproj` and `src/BrutalEngine.Audio.Sdl3/BrutalEngine.Audio.Sdl3.csproj` each declare exactly `<BrutalEngineMilestone>2</BrutalEngineMilestone>` and never set `IsPackable` or `BrutalEngineReleaseMilestone` ([ADR-0016](../adr/0016-trunk-based-milestones.md)); the release milestone is already 2 (`src/Directory.Build.props:30`), so both pack in 0.3.0. Their code PRs add CHANGELOG entries under `## [Unreleased]`; this docs PR adds none. Audio takes no BRUTAL package and joins the modules `PackageClosureRule` guards ([architecture tests](architecture-tests.md#rules)). Audio.Sdl3 takes `Ahwoo.Brutal.Sdl` (already pinned) and `Ahwoo.Brutal.Sdl.Mixer` 2026.10.3 with its `.Native` package, the version ADR-0017 approved, added by AS1.
- **Out of scope:** Opus, FMOD, 3D audio, ECS components for audio (a later gameplay or script-layer issue builds them on this API), the asset loaders (#282) and the audio importer (#283, whose cooked output this note defines).

## 1. Public types

### The engine

`IAudioEngine` is ADR-0004's abstraction and the type the game and the Runtime hold. `AudioEngine` is our mixer behind it, a sealed class that a backend feeds; an FMOD engine after 1.0 would implement `IAudioEngine` itself, because FMOD brings its own mixer. Keeping the engine an interface, and the device a separate backend interface (section 2), gives the two replace points ADR-0019 asks for without exposing the mixer's internals.

```csharp
namespace BrutalEngine.Audio;

public interface IAudioEngine : IDisposable    // owner thread for every member (section 4)
{
    AudioFormat OutputFormat { get; }           // the mixer's: 32-bit float, 2 channels, SampleRate in Hz
    AudioDeviceStatus DeviceStatus { get; }
    AudioTime Time { get; }                     // frames mixed so far, as published at the last Update
    AudioStatistics Statistics { get; }         // a snapshot taken at the last Update
    ReadOnlySpan<AudioEvent> Events { get; }    // what the last Update collected; valid until the next Update
    Vector2 ListenerPosition { get; set; }      // world units (section 3)
    AudioBus Master { get; }
    AudioScope DefaultScope { get; }
    AudioMixerSetup Setup { get; }

    void Update();                              // once per frame: publish commands, collect events, poll the device
    AudioVoice Play(AudioClip clip, in AudioPlayOptions options);
    AudioVoice Play(IAudioStreamSource source, in AudioPlayOptions options); // takes ownership of the source
    IAudioStreamSource OpenStream(Stream payload);                           // a cooked ASTM payload; takes ownership
    bool Stop(AudioVoice voice);                                             // a 5 ms declick
    bool Stop(AudioVoice voice, AudioTime at, float fadeSeconds);            // at a frame, over a fade
    bool SetPaused(AudioVoice voice, bool paused);
    bool SetVolume(AudioVoice voice, float volume);
    bool SetPitch(AudioVoice voice, float pitch);
    bool SetPan(AudioVoice voice, float pan);
    bool SetPosition(AudioVoice voice, Vector2 position);                    // spatial voices only
    bool IsPlaying(AudioVoice voice);
    AudioVoiceState GetState(AudioVoice voice);

    AudioBus GetBus(string name);               // ArgumentException when the setup has no such bus
    bool TryGetBus(string name, out AudioBus bus);
    void SetBusVolume(AudioBus bus, float volume);
    void SetBusPan(AudioBus bus, float pan);
    void SetBusMute(AudioBus bus, bool mute);
    void SetBusSolo(AudioBus bus, bool solo);
    Result SetBusEffect(AudioBus bus, int slot, in AudioEffectSettings settings);
    AudioLevels GetLevels(AudioBus bus);
    Result ApplySetup(AudioMixerSetup setup, IReadOnlyDictionary<string, Func<IAudioEffect>>? customEffects);

    AudioScope CreateScope(string name);
    void DestroyScope(AudioScope scope);        // stops its voices; DefaultScope can't be destroyed
    void SetScopePaused(AudioScope scope, bool paused);
    void SetScopeVolume(AudioScope scope, float volume);
    void StopScope(AudioScope scope);

    void GetPlaybackDevices(List<AudioDeviceInfo> destination);   // allocates
    Result SelectDevice(string? name);          // null: the system default
    bool DrainRetired(TimeSpan timeout);        // blocks until retired objects are disposed (section 4)
}

public sealed class AudioEngine : IAudioEngine
{
    public static AudioEngine Create(IAudioBackend? backend, AudioEngineOptions options);   // null backend: silent
    public IAudioBackend? Backend { get; }      // borrowed: the caller disposes it after the engine
    // ... every IAudioEngine member
}

public sealed record AudioEngineOptions
{
    public required Logger Logger { get; init; }
    public INativeAllocator? Allocator { get; init; }        // null: a HeapAllocator. Borrowed
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;  // device polls and the silent clock
    public AudioMixerSetup Setup { get; init; } = AudioMixerSetup.Default;
    public int MaxVoices { get; init; } = 64;                // 1..1024
    public int MaxStreams { get; init; } = 8;                // 1..64, counted inside MaxVoices
    public int MaxScopes { get; init; } = 32;                // 1..256
    public int? SampleRate { get; init; }                    // null: the device's preferred rate (section 3)
    public string? DeviceName { get; init; }                 // null: the system default, followed as it changes
    public int? DeviceBufferFrames { get; init; }            // null: SDL's choice; 64..8192
    public int CommandCapacity { get; init; } = 4096;        // ring slots; a power of two, 256..65536
}
```

- `Create` throws only for misuse (null options, values out of range: `ArgumentOutOfRangeException` naming the option). A device that won't open is not misuse: the engine starts silent (section 7) and `DeviceStatus` says so. `Create` and `Dispose` allocate; nothing else does in a steady frame (section 4).
- **The voice and setter calls return false** for a voice that has finished, was rejected, or is `default`; they never throw for it, because a voice ends on the audio thread whenever its sound ends, which the game can't predict. A voice from another engine is either unknown (false) or, if its slot and generation happen to match, treated as this engine's: handles carry no engine identity ([handles](handles.md#rules)). A `NaN` or out-of-range value throws `ArgumentOutOfRangeException` (`ArgumentException` for `NaN`) before anything is queued.
- **Ranges:** voice and bus volume 0..4 linear (+12 dB), scope volume 0..1, pan -1..1, pitch 0.25..4, fade 0..60 s.

### Handles, time and formats

```csharp
public readonly record struct AudioVoice(Handle Value) { public bool IsNone => Value.IsNull; }
public readonly record struct AudioBus(Handle Value) { public bool IsNone => Value.IsNull; }
public readonly record struct AudioScope(Handle Value) { public bool IsNone => Value.IsNull; }

public readonly record struct AudioTime(long Frame) : IComparable<AudioTime>  // mixer frames since Create
{
    public static AudioTime Immediate { get; }          // Frame 0: as soon as the command reaches the mixer
    public AudioTime AddSeconds(double seconds, int sampleRate);   // rounds to the nearest frame
    public double ToSeconds(int sampleRate);
    public int CompareTo(AudioTime other);
}

public readonly record struct AudioFormat(int SampleRate, int Channels);   // 8,000..192,000 Hz; 1 or 2 channels
public enum AudioSampleFormat { Int16 = 1, Float32 = 2 }
public enum AudioCodec { Vorbis = 1 }
[Flags] public enum AudioCodecs { None = 0, Vorbis = 1 }
public enum AudioVoiceState { None = 0, Pending, Playing, Paused, Stopping, Finished }
public enum AudioFinishReason { None = 0, Ended, Stopped, Stolen, Rejected, ScopeStopped, ClipDisposed, Failed }
public enum AudioDeviceStatus { Playing = 1, Silent, Offline }
```

- Voice handles come from a `HandleAllocator` of `MaxVoices` slots on the owner thread; the slot index is the mixer's voice slot. A finished voice's slot is freed at the `Update` that sees it finish, which advances its generation, so an old handle reads as `Finished` from then on. Bus handles keep their slot across `ApplySetup` for every bus name the new setup keeps; a removed bus's handle goes stale and its calls throw `StaleHandleException`, because buses don't end by themselves. Scope handles go stale at `DestroyScope`, with the same rule.
- `GetState`: `Pending` until the mixer has taken the command (and, for a stream, until its first block is buffered), `Playing`, `Paused`, `Stopping` during a fade-out, `Finished` after it; `None` for `default`.
- `AudioDeviceStatus`: `Playing` on a device; `Silent` with no device, the mixer running on the owner thread at real-time pace (section 7); `Offline` on `OfflineAudioBackend`, where the caller pulls frames.

### Play options

```csharp
public readonly record struct AudioPlayOptions
{
    public AudioPlayOptions();                    // the defaults below
    public AudioBus Bus { get; init; }            // None: "sfx" for clips, "music" for streams
    public AudioScope Scope { get; init; }        // None: DefaultScope
    public float Volume { get; init; } = 1f;
    public float Pitch { get; init; } = 1f;
    public float Pan { get; init; }               // ignored when Spatial is set
    public byte Priority { get; init; } = 128;    // higher keeps its voice (section 3)
    public int Loops { get; init; }               // 0: play once; n: n repeats; -1: until stopped
    public long LoopStartFrame { get; init; } = -1;  // -1: the clip's or stream's own loop start
    public long StartFrame { get; init; }         // offset into the source, in source frames
    public AudioTime StartAt { get; init; }       // Immediate, or a mixer frame
    public float FadeInSeconds { get; init; }
    public bool StartPaused { get; init; }        // buffer now, start with SetPaused(false)
    public AudioSpatial? Spatial { get; init; }   // null: not positional
}

public readonly record struct AudioSpatial(Vector2 Position, float MinDistance, float MaxDistance, AudioRolloff Rolloff);
public enum AudioRolloff { Linear = 0, Inverse, None }
```

`Play` checks `StartFrame` and `LoopStartFrame` against the clip's `FrameCount` (`ArgumentOutOfRangeException`); for a stream it checks them when the stream starts, and a bad one ends the voice with `Failed`. `Spatial` needs `0 < MinDistance < MaxDistance`, in world units.

### Clips

```csharp
public sealed class AudioClip : IDisposable      // immutable PCM; any thread may read it
{
    public static Result<AudioClip> Load(ReadOnlySpan<byte> payload, INativeAllocator allocator, string? name); // ACLP; any thread
    public static AudioClip Create(ReadOnlySpan<float> interleaved, AudioFormat format, INativeAllocator allocator); // any thread
    public string? Name { get; }
    public AudioFormat Format { get; }
    public AudioSampleFormat SampleFormat { get; }
    public long FrameCount { get; }
    public long LoopStartFrame { get; }
    public TimeSpan Duration { get; }
    public long SizeBytes { get; }              // the PCM block
    public bool IsDisposed { get; }
    public void Dispose();                       // any thread; idempotent
}
```

- **Memory.** The PCM is one block from the given allocator (16-byte aligned), freed through the same allocator. `Create` copies the samples (`Float32`, loop start 0); a non-finite sample throws `ArgumentException`, as do an empty span or a length that isn't a whole number of frames.
- **Disposal while playing is safe** (the assets note's requirement). A clip counts references: one for its owner and one per voice the owner thread started on it; the owner thread drops a voice's reference at the `Update` that sees the voice finish. `Dispose` drops the owner's reference and marks the clip; the next `Update` of every engine with a voice on it stops those voices (`ClipDisposed`, 5 ms declick) and the PCM is freed by whichever thread drops the last reference, never the audio thread. `Play` with a disposed clip throws `ObjectDisposedException`.

**The cooked clip payload** (kind `ACLP`, payload version 1), written by the audio importer (#283) and read by `Load`. Little-endian:

| Offset | Size | Field | Rule (failure) |
|-------:|-----:|-------|----------------|
| 0 | 2 | Version | `u16`, 1 (above: `Unsupported`; 0: `InvalidData`) |
| 2 | 1 | SampleFormat | `u8`, 1 `Int16` or 2 `Float32` (`InvalidData`) |
| 3 | 1 | Channels | `u8`, 1 or 2 (`Unsupported` above 2, `InvalidData` for 0) |
| 4 | 4 | SampleRate | `u32`, 8,000..192,000 (`Unsupported`) |
| 8 | 4 | FrameCount | `u32`, at least 1, with the sample bytes at most 1 GiB (`InvalidData`) |
| 12 | 4 | LoopStart | `u32`, less than FrameCount (`InvalidData`) |
| 16 | 4 | Reserved | 0 (`InvalidData`) |
| 20 | FrameCount x Channels x 2 or 4 | Samples | interleaved; the payload is exactly this long (`InvalidData`); `Float32` samples are finite (`InvalidData`) |

`Load` validates before it allocates, so a bad header allocates nothing native; its failure messages name the field. ADR-0017 left two choices to this note: **the sample format** is `Int16` by default (half the memory) with `Float32` as an importer setting for sounds that need the range, and **the short/long threshold** is 10 s of audio. Sources up to it cook to `ACLP`; longer Ogg Vorbis sources ship as `ASTM` and stream (section 5); a longer source that isn't Ogg Vorbis cooks to `ACLP` with a cook warning, because nothing in our stack encodes Vorbis, and an importer setting that forces streaming on such a source is a cook error naming the file. Sources keep their own rate (the mixer resamples) and must have 1 or 2 channels. CI doesn't re-cook audio and compare bytes as it does for SPIR-V ([ADR-0012](../adr/0012-m1-shader-cooking.md)): cooked audio isn't committed, and the cooker's own determinism tests (#283) cover the audio importer on both OSes.

### Mixer setup and effects

The bus graph and its effects are data: what the editor edits and saves (Editor needs), and what `ApplySetup` swaps in at run time.

```csharp
public sealed record AudioMixerSetup
{
    public static AudioMixerSetup Default { get; }   // the five built-in buses; a limiter on master
    public IReadOnlyList<AudioBusSetup> Buses { get; init; } = [];
    public static Result<AudioMixerSetup> FromJson(ReadOnlySpan<byte> utf8);
    public byte[] ToJson();                          // the fixed layout (Editor needs)
}

public sealed record AudioBusSetup
{
    public required string Name { get; init; }       // [a-z0-9._-]{1,64}, unique
    public string? Parent { get; init; }             // null: "master" (and none for master itself)
    public float Volume { get; init; } = 1f;
    public float Pan { get; init; }
    public bool Mute { get; init; }
    public bool Solo { get; init; }
    public IReadOnlyList<AudioEffectSettings> Effects { get; init; } = [];   // at most 4, in processing order
}

public enum AudioEffectKind { None = 0, LowPass, HighPass, Reverb, Compressor, Limiter, Custom }

public readonly record struct AudioEffectSettings
{
    public AudioEffectKind Kind { get; }
    public static AudioEffectSettings LowPass(FilterSettings settings);
    public static AudioEffectSettings HighPass(FilterSettings settings);
    public static AudioEffectSettings Reverb(ReverbSettings settings);
    public static AudioEffectSettings Compressor(CompressorSettings settings);
    public static AudioEffectSettings Limiter(LimiterSettings settings);
    public static AudioEffectSettings Custom(string name);     // a name in customEffects; same grammar as bus names
    public FilterSettings Filter { get; }            // LowPass and HighPass; otherwise InvalidOperationException
    public ReverbSettings ReverbParameters { get; }  // Reverb only
    public CompressorSettings CompressorParameters { get; }
    public LimiterSettings LimiterParameters { get; }
    public string CustomName { get; }                // Custom only
}

public readonly record struct FilterSettings(float CutoffHz, float Q);                     // 10..20,000 Hz; 0.1..10
public readonly record struct ReverbSettings(float RoomSize, float Damping, float Wet, float Dry, float Width); // each 0..1
public readonly record struct CompressorSettings(float ThresholdDb, float Ratio, float AttackMs, float ReleaseMs, float MakeupDb);
public readonly record struct LimiterSettings(float CeilingDb, float ReleaseMs);           // -12..0 dBFS; 10..1,000 ms

public interface IAudioEffect : IDisposable           // the extension point for custom DSP (Levels of control)
{
    void Prepare(AudioFormat format, int maxBlockFrames); // owner thread, before the first Process; may allocate
    void Process(Span<float> block);                     // audio thread: interleaved stereo, in place
    void Reset();                                        // audio thread: clear tails (the bus was re-routed)
}
```

- **Built-in buses.** `master`, `music`, `sfx`, `ui` and `voice` exist in every setup; a setup may set their values but not remove them, and one that leaves a built-in out gets it with defaults (parent `master`). User buses may nest; at most 64 buses.
- **Validation** (`FromJson`, `ApplySetup` and `Create`'s `Setup`): names and their grammar, unique names, parents that exist, no cycle, at most 64 buses and 4 effects per bus, every value in its range (section 3's table). Invalid data is `InvalidData` naming the bus and field; `Create` throws `ArgumentException` for the same rules, because its setup comes from code.
- `CompressorSettings`: threshold -60..0 dB, ratio 1..20, attack 0.1..100 ms, release 10..2,000 ms, makeup 0..24 dB.
- `SetBusEffect` sets one slot (0..3, `ArgumentOutOfRangeException` otherwise) on the live graph: `default` settings (`None`) clear it, a built-in kind sets or replaces it, and `Custom` returns `Unsupported`, because custom effects come only through `ApplySetup`'s factories. The setup that `Setup` returns reflects the change.

### Events, levels and statistics

```csharp
public readonly record struct AudioEvent(AudioEventKind Kind, AudioVoice Voice, AudioFinishReason Reason, AudioTime Time, EngineError? Error);
public enum AudioEventKind { None = 0, VoiceFinished, StreamFailed, StreamUnderrun, DeviceChanged, DeviceLost, DeviceRestored, EffectFailed }
public readonly record struct AudioLevels(float PeakLeft, float PeakRight, float RmsLeft, float RmsRight);   // linear, last block

public readonly record struct AudioStatistics
{
    public int ActiveVoices { get; init; }
    public int ActiveStreams { get; init; }
    public long VoicesStolen { get; init; }
    public long VoicesRejected { get; init; }
    public long LateStarts { get; init; }
    public long StreamUnderruns { get; init; }
    public long StreamFailures { get; init; }
    public long DroppedEvents { get; init; }
    public long DeviceChanges { get; init; }
    public long Callbacks { get; init; }
    public long CallbackAllocatedBytes { get; init; }  // managed bytes the audio thread allocated (section 4)
    public float PeakCallbackLoad { get; init; }       // render time over buffer time, worst since the last Update
    public long NonFiniteSamples { get; init; }        // replaced by 0 before output
    public long SilentFrames { get; init; }            // mixed with no device
}
```

`VoiceFinished` carries the reason; `StreamFailed`, `DeviceLost` and `EffectFailed` carry an `EngineError`; `EffectFailed` names the bus in its message. Events come from the owner thread's own checks and from a bounded ring the audio thread writes (section 4); a full ring drops the event and counts it, but voice completion never depends on that ring.

## 2. The backend interface

The backend contract lives in `BrutalEngine.Audio.Backend`, public because Audio.Sdl3 (another assembly) implements it and because backends are a supported level-4 extension point ([ADR-0019](../adr/0019-levels-of-control.md), decision 5). Nothing in it is an SDL type.

```csharp
namespace BrutalEngine.Audio.Backend;

public interface IAudioBackend : IDisposable           // owner thread unless a member says otherwise
{
    string Name { get; }                                // "sdl3", "offline"
    AudioCodecs Codecs { get; }                         // what CreateDecoder accepts
    Result<IAudioDevice> OpenDevice(in AudioDeviceRequest request, IAudioRenderer renderer);
    void GetPlaybackDevices(List<AudioDeviceInfo> destination);   // allocates
    Result<IAudioDecoder> CreateDecoder(in AudioDecoderRequest request);   // thread-safe: the stream worker calls it
}

public interface IAudioDevice : IDisposable             // owner thread; Dispose returns after the last Render call
{
    AudioFormat Format { get; }                         // what Render must produce: 2 channels, the negotiated rate
    int BufferFrames { get; }                           // the device period, for latency estimates
    string Name { get; }
    void Start();                                       // begins calling Render on the device's audio thread
    AudioDevicePoll Poll();                             // at most every 500 ms (section 7)
}

public enum AudioDevicePoll { Unchanged = 0, FormatChanged, Lost }

public interface IAudioRenderer                         // implemented by AudioEngine
{
    void Render(Span<float> destination);              // audio thread: whole frames, interleaved; never allocates,
}                                                       // locks, blocks or throws

public interface IAudioDecoder : IDisposable            // one thread at a time: the stream worker
{
    Result<int> Decode(Span<float> destination);       // frames; fewer than requested means the decoder's end
}

public readonly record struct AudioDeviceRequest(string? DeviceName, int? SampleRate, int? BufferFrames);
public readonly record struct AudioDeviceInfo(string Name, AudioFormat PreferredFormat);   // physical devices; the default is null
public readonly record struct AudioDecoderRequest(AudioCodec Codec, nint Data, long Length, AudioFormat Format, AudioStreamStart Start);

public sealed class OfflineAudioBackend : IAudioBackend  // the caller pulls frames: tests, offline bounces, level 4
{
    public OfflineAudioBackend(AudioFormat format);     // channels must be 2
    public bool IsDeviceOpen { get; }
    public void Render(Span<float> destination);        // the caller's thread becomes the audio thread for the call
    // ... IAudioBackend: Name "offline", Codecs None, one device at a time
}
```

- **Format negotiation:** the engine asks for a rate (`AudioEngineOptions.SampleRate`, or null for the device's preferred one) and always 2 channels of 32-bit float; the device reports what `Render` must produce, and the backend converts to the hardware's format and channel layout. `Render` is the pull callback: the device calls it with a buffer of whole frames and plays what it returns.
- **Decoder services:** `CreateDecoder` turns encoded bytes the engine keeps alive into frames at `Format`, honouring `Start` (start frame, loops, loop start). `Data` stays valid until the decoder's `Dispose` returns. A decoder that reaches its end returns a short count, then 0. Whether the end came early is the engine's to judge (section 5), because only the cooked payload knows the expected length.
- `OfflineAudioBackend.Render` throws `InvalidOperationException` with no device open, and `ArgumentException` for a span that isn't whole frames.
