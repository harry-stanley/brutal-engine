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

## 3. The mixer

### Format, blocks and time

- **Format:** interleaved 32-bit float stereo at the engine's rate: `SampleRate` if set, otherwise the device's preferred rate from `IAudioDevice.Format` when it is within 22,050..192,000 Hz, otherwise 48,000. The rate is fixed for the engine's life; a device that changes format later is converted by the backend (section 7).
- **Blocks:** the mixer renders 256-frame blocks (5.3 ms at 48 kHz). `Render(span)` renders whole blocks into the span; a span that isn't a multiple of 256 frames keeps the rest of the last block for the next call, so block boundaries never depend on the device's request sizes.
- **Time:** `AudioTime` counts frames since `Create`. The audio thread publishes the frame at the start of its next block after each block; `Update` reads it into `Time`. `Time` plus the device's `BufferFrames` plus one block is the earliest frame a command from this frame can reach.

### Voices, scheduling and stealing

- **Pool:** `MaxVoices` voice slots plus `max(8, MaxVoices / 4)` fade slots, all allocated at `Create`. A voice is a struct in native memory: source, position (32.32 fixed point), step, gains and their ramps, filter state, state and generation.
- **Sample-accurate starts and stops.** A command applies at the start of the first block the audio thread renders after taking it. A `StartAt` or stop frame inside a block splits that voice's rendering at the exact frame; the first frame of a clip played at frame *t* is output frame *t*. A start that is already in the past starts at the block's first frame and skips the late frames of a clip, so it stays aligned with the timeline (a stream can't skip; it starts late), and `LateStarts` counts it.
- **Ramps:** volume, pan, pitch and scope or bus volume changes ramp linearly over one block; pause, resume and every stop ramp over 5 ms (240 frames at 48 kHz) to avoid clicks; `FadeInSeconds` and a stop's `fadeSeconds` ramp linearly in gain, never shorter than 5 ms.
- **Loops:** a clip voice with `Loops` jumps from the clip's end to `LoopStartFrame` (the play option, or the clip's own) `Loops` times, or forever for -1, without a gap: the resampler reads across the joint.
- **Stealing** happens on the owner thread at `Play`, when every voice slot is live (`MaxStreams` applies the same rule among streaming voices): the candidate is the live voice with the lowest `Priority`, the earliest-started among equals. If its priority is lower than or equal to the new voice's, it is stolen: its state moves to a fade slot for a 5 ms fade-out (`Stolen`), and the new voice takes its slot. Otherwise the new voice is rejected: `Play` returns a handle whose state is already `Finished` with `Rejected`, and `VoicesRejected` counts it. Rejection isn't a failure `Result`: running out of voices is the pool's normal policy, and a game that cares reads the state. With no free fade slot the stolen voice is cut without a fade.

### Resampling

Each voice steps through its source at `step = sourceRate / mixRate x pitch`, in 32.32 fixed point so positions are exact and the same on every OS. Samples are interpolated with the 4-point, third-order Hermite polynomial (Niemitalo's "x-form"): for the fraction *x* and samples *y-1..y2*, `c1 = (y1 - y-1) / 2`, `c2 = y-1 - 2.5 y0 + 2 y1 - y2 / 2`, `c3 = (y2 - y-1) / 2 + 1.5 (y0 - y1)`, output `((c3 x + c2) x + c1) x + y0`. Samples before the start and after the end are 0, except across a loop joint, where they come from the loop. A step of exactly 1.0 copies samples. Downsampling (a step above 1) has no anti-alias filter, so high pitches alias; that is accepted for game sound effects and noted for the reviewer of AU16. Pitch 0.25..4 and source rates 8,000..192,000 Hz bound the step to [0.01, 35].

### Bus graph and evaluation order

- Each voice mixes into its bus's stereo buffer. `ApplySetup` computes an evaluation order once: children before parents, ties in declaration order; `master` last.
- Per block, each bus in order: run its effects in slot order, apply its volume and pan (ramped), apply mute and solo, measure its levels, then add it into its parent. `master` then runs its effects, its volume, the non-finite guard (a NaN or infinity becomes 0 and is counted) and a final clamp to [-1, 1].
- **Solo:** if any bus is soloed, a bus is audible only when it is soloed, or an ancestor or descendant of a soloed bus. Effects run on muted buses, so a reverb tail continues correctly when the bus is unmuted.

### Gain and pan law

- A voice's gain is `Volume x fade x spatial gain x scope volume`, ramped as above.
- **Mono sources** pan with the constant-power law: `left = cos(theta)`, `right = sin(theta)`, `theta = (pan + 1) x pi / 4`, so the centre is -3 dB per side and `left^2 + right^2 = 1` everywhere.
- **Stereo sources and buses** pan with a balance law: `left x (pan <= 0 ? 1 : 1 - pan)`, `right x (pan >= 0 ? 1 : 1 + pan)`; the centre is unity.

### The DSP set

| Effect | Algorithm | Parameters (range, default) |
|--------|-----------|-----------------------------|
| Low-pass, high-pass | RBJ Audio EQ Cookbook biquad, transposed direct form II, per channel; state values below 1e-30 are flushed to 0 each block | cutoff 10..20,000 Hz, clamped at run time to 0.45 x rate (1,000); Q 0.1..10 (0.7071) |
| Reverb | Freeverb (Jezar, public domain): 8 parallel low-pass comb filters (1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 samples) and 4 series all-pass filters (556, 441, 341, 225; feedback 0.5) per channel, the right channel 23 samples longer, all scaled by rate / 44,100; input gain 0.015 | room size 0..1 (0.5, feedback 0.7 + 0.28 x size); damping 0..1 (0.5, scaled 0.4); wet 0..1 (0.33, scaled 3, so 0.33 is unity); dry 0..1 (0.5, scaled 2, so 0.5 is unity); width 0..1 (1) |
| Compressor | feed-forward, a stereo-linked peak detector on `max(abs(L), abs(R))`, hard knee, gain reduction smoothed in dB with one-pole attack and release (`exp(-1 / (time x rate))`) | threshold -60..0 dB (-18); ratio 1..20 (4); attack 0.1..100 ms (10); release 10..2,000 ms (100); makeup 0..24 dB (0) |
| Limiter | 1 ms lookahead delay; the gain drops at once to `ceiling / peak` over the lookahead window and recovers with one-pole release, so no output sample exceeds the ceiling | ceiling -12..0 dBFS (-1); release 10..1,000 ms (100) |

`AudioMixerSetup.Default` puts a limiter at its defaults on `master`. Parameter changes through `SetBusEffect` of the same kind take effect at the next block (filters recompute coefficients, so a sweep each frame is smooth at block resolution); a change of kind replaces the effect, and the old one is retired (section 4). Each built-in effect's state is allocated at `ApplySetup` or `SetBusEffect`, on the owner thread.

### 2D spatialisation

For a voice with `Spatial`, `Update` computes its gain and pan on the owner thread from `ListenerPosition` and the voice's position (`SetPosition` updates it), and queues them only when they change. With `d` the distance and `min`, `max` the settings:

- `Linear`: 1 up to `min`, 0 from `max`, `1 - (d - min) / (max - min)` between.
- `Inverse`: `(min / d - min / max) / (1 - min / max)` between `min` and `max` (1 below, 0 beyond): the inverse-distance curve, shifted so it reaches 0 at `max` instead of cutting off.
- `None`: 1 everywhere; the voice only pans.
- **Pan** is `clamp((position.X - listener.X) / max, -1, 1)` in world units, so a sound pans fully at the edge of its audible range; vertical offset only attenuates. There is no Doppler.

## 4. Threads and queues

| Thread | Runs | Rules |
|--------|------|-------|
| Owner (the thread that called `Create`; the main thread in a host) | every `IAudioEngine` member, `Update`, stealing, spatial updates, disposal of everything the other threads retire | checked with Core's `ThreadAffinity` in every build: `WrongThreadException` naming the API |
| Audio (the device's thread; the caller of `OfflineAudioBackend.Render`; the owner thread itself while `Silent`) | `IAudioRenderer.Render`: commands, voices, resampling, buses, effects, events | never allocates, locks, blocks or throws; reads only memory allocated before |
| Stream worker (one thread per engine, `BrutalEngine.Audio streams`, above-normal priority, started at the first stream) | `IAudioStreamSource.Start`, `Read` and `Dispose`; reading `ASTM` payloads; decoders | may allocate and block; never touches a voice or bus |

**Command queue** (owner to audio). Every engine call that changes mixing writes a 64-byte unmanaged command (kind, voice slot and generation, a frame, eight parameter words) into an owner-thread staging buffer. `Update` copies the staged commands into a single-producer single-consumer ring of `CommandCapacity` slots in native memory and publishes them with one release write of the ring's write index, so a frame's commands reach the mixer together. When the ring is full, the rest stay staged for the next `Update`: nothing is dropped, they arrive later. The staging buffer starts at `CommandCapacity` and doubles when a frame queues more (an allocation on the owner thread, logged once at `Warning`). Clips, sources and effects that a command refers to are stored in an owner-thread object table first; the command carries the table index, and the ring's release write publishes the table entry with it.

**Back to the game** (audio to owner):

- **Voice completion** is a per-slot word (state, generation, finish reason) the audio thread writes with release semantics and `Update` scans (at most `MaxVoices` reads), so completion can't be lost.
- **Events** (`StreamUnderrun`, `EffectFailed`, `StreamFailed` from the worker) go through a ring of `2 x MaxVoices + 64` slots; when full, the audio thread drops the event and counts it in `DroppedEvents`.
- **Time, statistics and levels** are written each block under a sequence counter (odd while writing); `Update` retries a torn read at most 4 times and otherwise keeps the previous snapshot, so the audio thread never waits for it.
- **Retired objects** (an effect replaced by `ApplySetup` or `SetBusEffect`, a finished stream's ring, a disposed clip's last voice) are handed back through the same mechanisms and disposed by `Update` on the owner thread. `DrainRetired` calls the same collection in a loop with 1 ms sleeps until nothing retired is left or the timeout passes; it returns false on timeout. A host calls it before unloading game code (Editor needs).

**What runs on the audio thread:** the mixer, `IAudioEffect.Process` and `Reset`, `Volatile` and `Interlocked` operations, `Stopwatch.GetTimestamp`, `GC.GetAllocatedBytesForCurrentThread`, and in Audio.Sdl3 one `SDL_PutAudioStreamData` per chunk (section 6). Everything it reads was allocated on the owner thread: voices, bus buffers, effect state, rings and the object table.

**How the rule is enforced:**

1. **Allocation counter, every build:** `Render` reads `GC.GetAllocatedBytesForCurrentThread` at entry and exit and adds the difference to `CallbackAllocatedBytes`. Development builds log an `Error` the first time it becomes non-zero. The first callback on a new native thread attaches it to the runtime and is excluded.
2. **The audio-thread guard, development builds:** `Render` sets a thread-static `bool` (a primitive, as the static-state rule allows) for its duration. Every public `AudioEngine` member, the engine's allocator calls, the staging buffer, the stream worker's entry points and `AudioClip.Dispose` call the guard; a call on the audio thread records the API's name (a constant string, no allocation) and the next `Update` throws `InvalidOperationException` naming it. That catches a custom effect that calls back into the engine, or allocates through it, where the lock inside `TrackingAllocator` would otherwise block the audio thread.
3. **Exceptions:** `Render` catches everything. An `IAudioEffect.Process` that throws is bypassed from then on, with an `EffectFailed` event. Any other exception is an engine bug: the device gets silence from then on, the exception is kept in a field, and the next `Update` throws `InvalidOperationException` with it as the inner exception, which reaches the host's crash boundary.
4. **Tests:** section 11's allocation test and the 256-voice churn stress test assert zero callback allocation and no guard hit.

Lock freedom on the audio path is by construction: the rings and published words above are the only shared state, and no engine code it calls takes a lock. Managed code on the audio thread still stops for a garbage collection started elsewhere; the engine's zero-allocation frames keep those rare, and a GC pause longer than the device buffer is an audible glitch that the statistics don't see (Not verified).

## 5. Streaming

**The contract** a decoder or a game's own source implements:

```csharp
namespace BrutalEngine.Audio;

public interface IAudioStreamSource : IDisposable   // the stream worker calls every member, one call at a time
{
    AudioFormat Format { get; }                      // valid after a successful Start: 1 or 2 channels, 8,000..192,000 Hz
    Result Start(in AudioStreamStart start);         // once, before the first Read; may block and allocate
    Result<int> Read(Span<float> destination);      // interleaved frames; fewer than requested only at the end
}

public readonly record struct AudioStreamStart(long StartFrame, int Loops, long LoopStartFrame);   // LoopStartFrame -1: the source's own
```

- A source produces the whole looped sequence itself: after `Start` with `Loops` *n*, `Read` returns the frames from `StartFrame` to the end, then *n* times from the loop start to the end (forever for -1), and reports the end with a short count only after the last pass. `Read` returning a failure, or throwing, ends the voice with `Failed` and a `StreamFailed` event carrying the error (an exception becomes `ErrorKind.Unspecified` with its message; the worker may allocate).
- **Disposal:** `Play` takes ownership. The worker disposes the source once the voice has finished and the audio thread no longer reads its ring; a rejected voice's source is disposed by `Play` itself. A source never passed to `Play` is its creator's to dispose.

**The cooked stream payload** (kind `ASTM`, payload version 1), written by the importer (#283); `OpenStream` reads it on the worker. Assets serves it uncompressed from a seekable `Stream` (#282).

| Offset | Size | Field | Rule (failure) |
|-------:|-----:|-------|----------------|
| 0 | 2 | Version | `u16`, 1 (above: `Unsupported`; 0: `InvalidData`) |
| 2 | 1 | Codec | `u8`, 1 Ogg Vorbis (`Unsupported`; also when the backend's `Codecs` lacks it) |
| 3 | 1 | Channels | `u8`, 1 or 2 (`Unsupported`) |
| 4 | 4 | SampleRate | `u32`, 8,000..192,000 (`Unsupported`) |
| 8 | 8 | FrameCount | `u64`, at least 1: the decoded length, which the importer measures with a full decode at cook time (`InvalidData`) |
| 16 | 8 | LoopStart | `u64`, less than FrameCount (`InvalidData`) |
| 24 | 8 | EncodedLength | `u64`, 1..128 MiB, and the payload ends exactly after it (`InvalidData`) |
| 32 | EncodedLength | Encoded | the Ogg Vorbis file's bytes |

**`OpenStream(Stream)`** returns an engine-owned source at once and touches the stream only on the worker: its `Start` reads the header and the encoded bytes into one native block from the engine's allocator, disposes the `Stream`, checks the header against `Start`'s frames, and calls the backend's `CreateDecoder` with the block. Reading the whole encoded file (a few MB for minutes of Vorbis) means the decoder never waits for I/O, and it is the in-memory path ADR-0017 measured (`SDL_IOFromConstMem`). The block is freed after the decoder's `Dispose`.

**Rings and the worker's schedule.** Each streaming voice gets a ring of 16,384 frames at the source's rate and channel count (128 KiB for stereo; 341 ms at 48 kHz), allocated by the owner thread at `Play`. The worker wakes every 10 ms, or at once when `Play` or a stop signals it, and for each stream in turn: runs `Start` if needed, then reads into the ring in chunks of at most 4,096 frames while at least 1,024 frames are free. A stream voice becomes audible once its ring holds 4,096 frames or its source has ended, which delays its start (a late start, counted); `StartPaused` lets the game buffer first and start it sample-accurately later. A paused stream's ring stays full and the worker stops reading it.

**Underruns:** when the ring holds fewer frames than a block needs, the audio thread plays what it has, then silence for the rest of the block, counts `StreamUnderruns`, and raises one `StreamUnderrun` event per run of starved blocks. It never waits for the worker.

**Truncation and corruption** (the second check carried from ADR-0017's review). SDL_mixer's decoders report a decode error and the end of the data the same way: stb_vorbis treats any frame it can't decode as the end (`src/decoder_stb_vorbis.c:227-230` at SDL_mixer `release-3.2.4`), and `MIX_DecodeAudio` stops at the first failed decode (`src/SDL_mixer.c:3181-3197`), so a file cut or broken after its headers ends early with a short count. The engine therefore judges the end against the payload's `FrameCount`: the expected total is `FrameCount - StartFrame` plus `Loops x (FrameCount - LoopStart)`. A decoder that ends before it fails the voice with `InvalidData` ("stream ended after X of Y frames"), and `StreamFailed`; with `Loops` -1, any end is a failure. A decoder that runs past the expected total is stopped there. Corruption that still decodes (a flipped bit inside an audio packet) can play as noise and can't be detected by the decoder; the pack's entry checksum (#282) is the defence. Garbage and headers cut short are refused when the decoder is created (ADR-0017's measurement) and fail the voice the same way.
