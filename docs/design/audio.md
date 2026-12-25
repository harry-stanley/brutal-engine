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
    AudioVoice Play(IAudioStreamSource source, in AudioPlayOptions options); // the engine's source once this returns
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
    void HaltOutput();                          // silence from the next block on; collects nothing (below)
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
    public int? SampleRate { get; init; }                    // 22,050..192,000; null: the device's preferred rate (section 3)
    public string? DeviceName { get; init; }                 // null: the system default, followed as it changes
    public int? DeviceBufferFrames { get; init; }            // null: SDL's choice; 64..8192
    public int CommandCapacity { get; init; } = 4096;        // ring slots; a power of two, 256..65536
}
```

- `Create` throws only for misuse (null options, values out of range: `ArgumentOutOfRangeException` naming the option). A device that won't open is not misuse: the engine starts silent (section 7) and `DeviceStatus` says so. `Create` and `Dispose` allocate; nothing else does in a steady frame (section 4).
- **The voice and setter calls return false** for a voice that has finished, was rejected, or is `default`; they never throw for it, because a voice ends on the audio thread whenever its sound ends, which the game can't predict. A voice from another engine is either unknown (false) or, if its slot and generation happen to match, treated as this engine's: handles carry no engine identity ([handles](handles.md#rules)). A `NaN` or out-of-range value throws `ArgumentOutOfRangeException` (`ArgumentException` for `NaN`) before anything is queued.
- **`Play` of a stream** owns the source once it returns, also when it rejects the voice. If it throws, the source is still the caller's: none of its members was called, no voice was stolen and nothing is left behind. So everything that can fail comes first: the ring, the room for the command and the start of the worker's thread, then the voice slot, for which another voice may be stolen, and last the handover to the worker. A source that the engine still has is refused with an `ArgumentException`.
- **`MaxStreams` is a limit of its own.** A stream without a free place is rejected whatever its priority, because a stolen stream still fades out and couldn't make room at once. A stream holds its place until the worker has disposed the source and the engine has seen that.
- **Ranges:** voice and bus volume 0..4 linear (+12 dB), scope volume 0..1, pan -1..1, pitch 0.25..4, fade 0..60 s.
- **`HaltOutput`** is for a host's crash path ([runtime note, section 6](runtime.md#6-crash-reports)): the device gets silence from the next block on, as after an audio-thread fault (section 4), and the engine disposes, collects and drains nothing, so no effect or stream source code runs; it is idempotent, never throws for a halted or faulted engine, and nothing plays on that engine again (only `Dispose` follows, or the process exits). It keeps the owner-thread rule (`WrongThreadException` from any other thread) and isn't defined after `Dispose`: a host calls it only from its main-thread crash path while the engine is alive, and its off-thread crash handler doesn't call it.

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
    public int CompareTo(AudioTime other);             // and the operators <, <=, > and >=
}

public readonly record struct AudioFormat(int SampleRate, int Channels);   // 8,000..192,000 Hz; 1 or 2 channels
public enum AudioSampleFormat { Int16 = 1, Float32 = 2 }
public enum AudioCodec { Vorbis = 1 }
[Flags] public enum AudioCodecs { None = 0, Vorbis = 1 }
public enum AudioVoiceState { None = 0, Pending, Playing, Paused, Stopping, Finished }
public enum AudioFinishReason { None = 0, Ended, Stopped, Stolen, Rejected, ScopeStopped, ClipDisposed, Failed }
public enum AudioDeviceStatus { Playing = 1, Silent, Offline }
```

- **`AudioTime`'s rules.** Decision (recorded with #704): `AddSeconds` and `ToSeconds` take a sample rate in 8,000..192,000 and throw `ArgumentOutOfRangeException` for any other; `AddSeconds` rounds `seconds` times the rate to the nearest frame, half away from zero, and a non-finite `seconds`, or a result outside 0..`long.MaxValue`, throws `ArgumentOutOfRangeException` naming `seconds`. `AudioFormat`'s range is checked where a format is used, not in its constructor, so `default` and any pair of values construct.
- Voice handles come from a `HandleAllocator` of `MaxVoices` slots on the owner thread; the slot index is the mixer's voice slot. A finished voice's slot is freed at the `Update` that sees it finish, which advances its generation, so an old handle reads as `Finished` from then on. Bus handles keep their slot across `ApplySetup` for every bus name the new setup keeps; a removed bus's handle goes stale and its calls throw `StaleHandleException`, because buses don't end by themselves. Scope handles go stale at `DestroyScope`, with the same rule.
- `GetState`: `Pending` until the mixer has played the block with the start frame (and, for a stream, until its first block is buffered), `Playing`, `Paused`, `Stopping` during a fade-out, `Finished` after it; `None` for `default`.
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
- `ApplySetup` replaces the whole setup between two blocks, in order with the calls around it. A bus whose name both setups have is the same bus: it keeps its handle and its voices, its volume, pan, mute and solo ramp to the new values over one block, and a new parent applies at once. A removed bus's voices go on, on `master`. An effect of the same built-in kind in the same slot of the same bus keeps its state and takes the new settings, and it is reset when the bus has another parent; every other effect starts fresh. Custom effects are always made again, because the code behind the name may have been reloaded. An invalid setup, a factory or `Prepare` that throws and running out of memory change nothing.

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
    public long DeviceOpenAttempts { get; init; }      // OpenDevice calls, failed ones included (section 7)
}
```

`DeviceOpenAttempts` counts every `OpenDevice` call the engine makes (at `Create`, on a reopen and on each retry in silent mode), so a host can mark the frame of a failed retry non-steady: a failed open allocates its error message (section 9) but leaves `DeviceChanges` unchanged.

`VoiceFinished` carries the reason; `StreamFailed`, `DeviceLost` and `EffectFailed` carry an `EngineError`; `EffectFailed` names the bus in its message. Events come from the owner thread's own checks and from two bounded rings, one written by the audio thread and one by the stream worker (section 4); a full ring drops the event and counts it, but voice completion never depends on either ring.

- **Kinds:** each one is added to the enum together with what raises it, with the number it has above. So far these are `VoiceFinished`, `StreamFailed` and `StreamUnderrun`. Every voice gives exactly one `VoiceFinished`, a rejected one included, unless there is no room for it. A `StreamFailed` comes before that of its voice, and there is none for a voice that is gone by then, stopped or stolen while the source was in the call that failed. Its `Time` is the one the game knew when the engine found it. A `StreamUnderrun` comes before the end of its voice too, with the first silent frame, and there is none for a voice that has lost its slot.
- **`Time`** of a `VoiceFinished` is the first frame without the voice, exact also inside a block and at any pitch: a clip of 300 frames started at frame 1,000 finishes at 1,300, and a fade-out of *n* frames from frame *s* on at *s + n*. A voice that makes no sound at its stop, paused or not started yet, finishes at the stop's frame, and one whose clip is over before it can start at the start of the block that finds that. An `Update` can run while the mixer is inside a block, so the frame can be up to one block after `AudioEngine.Time`. A voice that is rejected or stolen finishes in the call of `Play` that did it, at the engine's `Time` of that moment: a stolen voice still fades out, but the game has no part in that, and it gives no second event.
- **One update's events:** the engine has two managed arrays of `4 x MaxVoices + 64` events. What it finds goes into one, also when a `Play` finds voices that are over because it needs a slot, and the last thing `Update` does is to exchange them. So `Events` stays the same from one update to the next, in the order the engine found them: rejections, thefts and what a `Play` found over in the order of the calls, then the voices the update finds, in the order of their slots. That needn't be the order of their times. An `Update` that an effect's `Dispose` calls inside another one leaves the exchange to the outer one. An update that throws leaves `Events` empty and keeps what it has collected for the next one, so a game that reads `Events` behind every update sees each event once.
- **No room:** the events that come first are kept, and later ones are dropped and counted. The state of a voice never depends on an event.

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
public readonly record struct AudioDeviceInfo(string Name, AudioFormat PreferredFormat);   // one per physical device; the system
                                                        // default has no entry: a null DeviceName selects it
public readonly record struct AudioDecoderRequest(AudioCodec Codec, nint Data, long Length, AudioFormat Format, AudioStreamStart Start, long FrameCount);

public sealed class OfflineAudioBackend : IAudioBackend  // the caller pulls frames: tests, offline bounces, level 4
{
    public OfflineAudioBackend(AudioFormat format);     // channels must be 2
    public bool IsDeviceOpen { get; }
    public void Render(Span<float> destination);        // the caller's thread becomes the audio thread for the call
    // ... IAudioBackend: Name "offline", Codecs None, one device at a time
}
```

- **Format negotiation:** the engine asks for a rate (`AudioEngineOptions.SampleRate`, or null for the device's preferred one) and always 2 channels of 32-bit float; the device reports what `Render` must produce, and the backend converts to the hardware's format and channel layout. `Render` is the pull callback: the device calls it with a buffer of whole frames and plays what it returns.
- **Decoder services:** `CreateDecoder` turns encoded bytes the engine keeps alive into frames at `Format`, honouring `Start` (start frame, loops, loop start). `Data` stays valid until the decoder's `Dispose` returns. `FrameCount` is the cooked decoded length of one pass from frame 0 (the `ASTM` header's): a decoder fails `Decode` with `InvalidData` as soon as it finds a pass that ended before `FrameCount`, or one that another pass follows and that ran past it (section 5's pass check). The last pass ends at `FrameCount`, even if the bytes go on: only there does `Decode` return a short count, then 0. The engine also checks that end against the expected total (section 5), for a decoder that can only report its end.
- **A valid decoder request** has a `Length` and a `FrameCount` of at least 1, a `Format` of 1 or 2 channels at 8,000 to 192,000 Hz, a `StartFrame` and a `LoopStartFrame` from 0 to below `FrameCount` (the second also when nothing loops), and `Loops` of -1 or more. A loop start of -1 isn't valid here, because the bytes don't say where their loop starts. Whoever makes the request checks this, in the engine its own stream source; a decoder may rely on it.
- `OfflineAudioBackend.Render` throws `InvalidOperationException` with no device open or before its `Start`, and `ArgumentException` for a span that isn't whole frames.
- **Calls while the offline renderer runs.** From inside the renderer, `Render` and the `Dispose` of the device and of the backend throw `InvalidOperationException` and change nothing: they would have to wait for the call they come from. The thread is checked before that, so off the owner thread both `Dispose`s throw `WrongThreadException` there too. From another thread, a second `Render` waits for the first, and a `Dispose` on the owner thread waits as well; no call of the renderer starts once it has returned.

## 3. The mixer

### Format, blocks and time

- **Format:** interleaved 32-bit float stereo at the engine's rate: `SampleRate` if set, otherwise the device's preferred rate from `IAudioDevice.Format` when it is within 22,050..192,000 Hz, otherwise 48,000. The rate is fixed for the engine's life; a device that changes format later is converted by the backend (section 7).
- **Blocks:** the mixer renders 256-frame blocks (5.3 ms at 48 kHz). `Render(span)` renders whole blocks into the span; a span that isn't a multiple of 256 frames keeps the rest of the last block for the next call, so block boundaries never depend on the device's request sizes.
- **Time:** `AudioTime` counts frames since `Create`. The audio thread publishes the frame at the start of its next block after each block; `Update` reads it into `Time`. `Time` plus the device's `BufferFrames` plus one block is the earliest frame a command from this frame can reach.

### Voices, scheduling and stealing

- **Pool:** `MaxVoices` voice slots plus `max(8, MaxVoices / 4)` fade slots, all allocated at `Create`. A voice is a struct in native memory: source, position (32.32 fixed point), step, gains and their ramps, filter state, state and generation.
- **Sample-accurate starts and stops.** A command applies at the start of the first block the audio thread renders after taking it. A `StartAt` or stop frame inside a block splits that voice's rendering at the exact frame; the first frame of a clip played at frame *t* is output frame *t*. A start that is already in the past starts at the block's first frame and skips the late frames of a clip, so it stays aligned with the timeline (a stream can't skip; it starts late), and `LateStarts` counts it. A start at frame 0 or less means as soon as possible and is never late.
- **Ramps:** volume, pan, pitch and scope or bus volume changes ramp linearly over one block; pause, resume and every stop ramp over 5 ms (240 frames at 48 kHz) to avoid clicks; `FadeInSeconds` and a stop's `fadeSeconds` ramp linearly in gain, never shorter than 5 ms. A change before the voice's first frame applies at once.
  - **Which stop wins:** until a fade-out has begun, the last stop replaces the earlier one. From then on another stop only counts if it ends sooner, so none brings sound back. The stop of a disposed clip can't be put off either, begun or not: the clip's memory waits for it. A fade-out starts from the gain the fade-in or the earlier fade-out has reached.
  - **Stopping a silent voice:** a voice that makes no sound at the stop frame (paused, or not started before it) finishes there, without a fade. One that a pause silences during its fade-out finishes with the pause's ramp. A clip that ends during a fade-out finishes for the stop's reason.
- **Loops:** a clip voice with `Loops` jumps from the clip's end to `LoopStartFrame` (the play option, or the clip's own) `Loops` times, or forever for -1, without a gap: the resampler reads across the joint.
- **Stealing** happens on the owner thread at `Play`, when every voice slot is live, for clips and streams alike (`MaxStreams` is a limit of its own, section 1): the candidate is the live voice with the lowest `Priority`, the earliest-started among equals. If its priority is lower than or equal to the new voice's, it is stolen: its state moves to a fade slot for a 5 ms fade-out (`Stolen`), and the new voice takes its slot. Otherwise the new voice is rejected: `Play` returns a handle whose state is already `Finished` with `Rejected`, and `VoicesRejected` counts it. Rejection isn't a failure `Result`: running out of voices is the pool's normal policy, and a game that cares reads the state or the event. With no free fade slot the stolen voice is cut without a fade.

### Resampling

Each voice steps through its source at `step = sourceRate / mixRate x pitch`, in 32.32 fixed point so positions are exact and the same on every OS. Samples are interpolated with the 4-point, third-order Hermite polynomial (Niemitalo's "x-form"): for the fraction *x* and samples *y-1..y2*, `c1 = (y1 - y-1) / 2`, `c2 = y-1 - 2.5 y0 + 2 y1 - y2 / 2`, `c3 = (y2 - y-1) / 2 + 1.5 (y0 - y1)`, output `((c3 x + c2) x + c1) x + y0`. Samples before the clip's first frame and after its end are 0. A voice that starts at a later frame has the real frame before it, and across a loop joint the samples come from the loop: on a repeat, the frame before the loop start is the clip's last one, and a loop shorter than the four samples is read as often as they need. A voice ends when its position reaches the frame count, so the last frame still falls to silence through the polynomial. A position without a fraction plays its frame unchanged, so a step of exactly 1.0 copies samples, unless an earlier pitch has left a fraction. A start that is *n* frames late skips *n* x step source frames, repeats included, in the same fixed point and at the pitch of the voice's first frame: one that is set behind the play in the same block counts. Downsampling (a step above 1) has no anti-alias filter, so high pitches alias; that is accepted for game sound effects and noted for the reviewer of AU16. Pitch 0.25..4, source rates 8,000..192,000 Hz and mix rates 22,050..192,000 Hz (the range `SampleRate` accepts and the device-rate fallback keeps) bound the step to [0.01, 35]: 192,000 / 22,050 x 4 = 34.8 and 8,000 / 192,000 x 0.25 = 0.0104. A lower mix rate would let the step reach 96 and is refused for that reason.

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
| Low-pass, high-pass | the response of the RBJ Audio EQ Cookbook's biquads, as a state-variable filter with trapezoidal integrators, per channel: with `g = tan(pi x cutoff / rate)`, `k = 1 / Q` and `a = 1 / (1 + g (g + k))`, each frame does `v1 = a (s1 + g (x - s2))`, `v2 = s2 + g v1`, `s1 = 2 v1 - s1`, `s2 = 2 v2 - s2`; the low-pass output is `v2`, the high-pass one `x - k v1 - v2`; state values below 1e-30 are flushed to 0 each block | cutoff 10..20,000 Hz, clamped at run time to 0.45 x rate (1,000); Q 0.1..10 (0.7071) |
| Reverb | Freeverb (Jezar, public domain): 8 parallel low-pass comb filters (1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 samples) and 4 series all-pass filters (556, 441, 341, 225; feedback 0.5) per channel, the right channel 23 samples longer, all scaled by rate / 44,100; input gain 0.015 | room size 0..1 (0.5, feedback 0.7 + 0.28 x size); damping 0..1 (0.5, scaled 0.4); wet 0..1 (0.33, scaled 3, so 0.33 is unity); dry 0..1 (0.5, scaled 2, so 0.5 is unity); width 0..1 (1) |
| Compressor | feed-forward, a stereo-linked peak detector on `max(abs(L), abs(R))`, hard knee: above the threshold a reduction of `(20 log10(peak) - threshold) x (1 - 1 / ratio)` dB, smoothed in dB with one-pole attack while it grows and release while it shrinks (`exp(-1 / (time x rate))`); no delay | threshold -60..0 dB (-18); ratio 1..20 (4); attack 0.1..100 ms (10); release 10..2,000 ms (100); makeup 0..24 dB (0) |
| Limiter | 1 ms lookahead delay (`round(rate / 1,000)` frames), stereo-linked like the compressor; the gain drops at once to `ceiling / peak` of the lookahead window, the delay line and the new frame, and recovers with one-pole release; the output is clamped to the ceiling on top, so no output sample exceeds it | ceiling -12..0 dBFS (-1); release 10..1,000 ms (100) |

The filters, the compressor and the limiter keep their state in `double`. A `float` would stop before its goal, where one frame changes it by less than it can hold: with the longest release at 192,000 Hz, a compressor's reduction on its way from 40 to 13.5 dB stops 0.18 dB too high, and a limiter's gain stops at 0.994 instead of 1. After each block a state value of a filter or a compressor below 1e-30 becomes 0; the limiter's gain goes back to 1, not to 0. A sample that isn't finite turns nothing down in the compressor and the limiter and leaves them as it came, because the mixer's last step repairs it and counts it.

`AudioMixerSetup.Default` puts a limiter at its defaults on `master`, which delays everything alike by 1 ms; one on another bus delays that bus only. A bus's volume comes after its effects, so a volume above 1 on `master` takes the output above the ceiling again, up to the final clamp. Each built-in effect's state is allocated at `ApplySetup` or `SetBusEffect`, on the owner thread.

**Changing settings.** Settings of the same kind through `SetBusEffect` go to the running effect, which takes them at the next block and keeps its state. A setting that acts on the sound directly reaches its new value in an even ramp over that block, as a voice's volume and pan do: a filter's `g` and `k`, a compressor's make-up gain (in dB) and a limiter's ceiling (as a magnitude; no sample is above the ceiling of its own frame). A compressor's threshold and ratio and all times apply at once, because the reduction and the gain follow them with the attack and the release. The settings before an effect's first block apply at once, of several changes between two blocks the last one counts, and the same settings again change nothing. A change of kind replaces the effect, and the old one is retired (section 4).

The filters are state-variable filters because of these changes: the state of a direct form means something else under other coefficients. At a `Q` of 0.7071 and 48,000 Hz, a low-pass in transposed direct form II that jumps from 20,000 to 200 Hz makes up to 32 times full scale of a sine at full scale, and still 17 times with its coefficients ramped over a block. The state-variable form with its ramp makes at most 1.07 times of it in every jump between 20, 200, 1,000 and 20,000 Hz. A high-pass filter in this form makes up to 2.1 times of it where the cutoff falls: what it held back at that moment stays as an offset, which fades with the new cutoff. Settled at the lower cutoff, it makes more than that of other signals at full scale. With a high `Q`, a cutoff that sweeps past a frequency emphasises it on the way, and a `Q` that falls at a low cutoff makes a high-pass filter louder for a moment (from 10 to 0.1 at 100 Hz, a sine there goes from 10 to 13.3 times full scale before it fades).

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

**Command queue** (owner to audio). Every engine call that changes mixing writes a 64-byte unmanaged command (kind, voice slot and generation, a frame, eight parameter words) into an owner-thread staging buffer. `Update` copies the staged commands into a single-producer single-consumer ring of `CommandCapacity` slots in native memory and publishes them with one release write of the ring's write index, so a frame's commands reach the mixer together. When the ring is full, the rest stay staged for the next `Update`: nothing is dropped, they arrive later. The staging buffer starts at `CommandCapacity`. A call that finds it full doubles it, because a frame queues more or because the mixer lags behind and the ring has no room; so does the stop that `Update` queues for a disposed clip. That is an allocation on the owner thread, of which the first is logged at `Warning`, and the buffer keeps its new size. Clips, sources and effects that a command refers to are stored in an owner-thread object table first; the command carries the table index, and the ring's release write publishes the table entry with it. The table of what the voices play has `2 x MaxVoices + max(8, MaxVoices / 4)` places: for the live voices, for as many stolen ones that the mixer still has to hear of, and for those in the fade slots. The audio thread marks a place done with a release write once it won't read the clip again; the next `Update`, or a `Play` that needs room, then releases the clip and frees the place. For a stream that takes two steps, because the worker uses the ring as well: `Update` lets go of the source, and once the worker has disposed that, a later one frees the ring, the stream's slot and the place. A `Play` that needs room does either step too. A `Play` that finds no free place is rejected.

**Back to the game** (audio to owner):

- **Voice completion** is a per-slot word (state, generation, finish reason) the audio thread writes with release semantics and `Update` scans (at most `MaxVoices` reads), so completion can't be lost. The word has no room for the frame the voice finished at: the audio thread writes that into a second array of the same block first, and the word's release write publishes both.
- **Audio events** (`StreamUnderrun`, `EffectFailed`) go through the audio-to-owner ring: `2 x MaxVoices + 64` slots, rounded up to a power of two, in native memory, each a kind, a voice slot and generation, a frame and a bus index, with no managed reference. When it is full the audio thread drops the event and adds one to a counter only it writes. For `EffectFailed`, the audio thread keeps the exception in the bus slot's preallocated reference field, and `Update` builds the `EngineError` from it.
- **Stream events** (`StreamFailed`) go through the worker-to-owner ring: `4 x MaxStreams` slots, rounded up to a power of two, of the engine's own entries (the voice and its `EngineError`), in a managed array allocated at `Create`, so the worker can store the `EngineError` it built (it may allocate). When it is full the worker drops the event and adds one to a counter only it writes. A dropped `StreamFailed` loses only the error's detail: the worker also sets the failed flag in that stream ring's header, and the audio thread ends the voice with `Failed` through its completion word once it has played what the ring holds.
- **Every ring has one producer and one consumer:** commands (owner to audio), audio events (audio to owner), stream events (the stream worker to owner, the worker-to-owner ring), and each stream's sample ring (worker to audio, section 5). No ring is written from two threads. `Update` empties the audio events and then the stream ring behind the scan of the voices, and before the end of each voice it finds: the audio thread publishes an underrun before it reports the end of the voice, and the worker a failure before the audio thread can see it, so both are always there before their voice is gone. It adds both drop counters into `DroppedEvents`.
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

public interface IAudioStreamSource : IDisposable   // the stream worker makes every call, one at a time; only a rejected source is disposed by Play
{
    AudioFormat Format { get; }                      // valid after a successful Start: 1 or 2 channels, 8,000..192,000 Hz
    Result Start(in AudioStreamStart start);         // once, before the first Read; may block and allocate
    Result<int> Read(Span<float> destination);      // 1 to 4,096 whole interleaved frames; fewer than fit only at the end
}

public readonly record struct AudioStreamStart(long StartFrame, int Loops, long LoopStartFrame);   // LoopStartFrame -1: the source's own
```

- A source produces the whole looped sequence itself: after `Start` with `Loops` *n*, `Read` returns the frames from `StartFrame` to the end, then *n* times from the loop start to the end (forever for -1), and reports the end with a short count only after the last pass. `Read` returning a failure, or throwing, ends the voice with `Failed` and a `StreamFailed` event carrying the error (an exception becomes `ErrorKind.Unspecified` with its message, cut at 1,024 characters; the worker may allocate). So do a failure or an exception from `Start`, a format outside the range above (`Unsupported`), and a count below 0 or above what fits (`InvalidData`). The frames given before a failure are still played.
- **A sample that isn't finite** becomes 0 on the worker: one NaN would stay in the filter of a bus for good.
- **Disposal:** the source is the engine's when `Play` returns (section 1). The worker disposes the source once the voice has finished and the audio thread no longer reads its ring; a rejected voice's source is disposed by `Play` itself, on the thread that called it. A source never passed to `Play` is its creator's to dispose. An exception from `Dispose` is logged at `Error` and changes nothing else. The end of the worker waits for the call it is in, without a limit, because the source may still write to its ring in it: so a source must not block for ever.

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

**`OpenStream(Stream)`** returns a source at once and reads nothing: a stream that is `null` or can't be read throws and stays the caller's. A source that is never played is the caller's to dispose, which disposes the `Stream`, also after the engine's disposal. The call reads the backend's `Codecs` once, because that member belongs to the owner thread. Everything else happens on the worker, in the source's `Start`:

1. It reads the header and checks it in the table's order. A stream that can seek is then compared with `EncodedLength`, from its position on, so that a damaged length doesn't cost its memory.
2. It reads the encoded bytes into one native block from the engine's allocator, checks that nothing follows them, and disposes the `Stream`. So the allocator of `AudioEngineOptions.Allocator` is called on the stream thread as well as on the owner thread, and a given one has to be safe for that. Reading the whole encoded file (a few MB for minutes of Vorbis) means the decoder never waits for I/O, and it is the in-memory path ADR-0017 measured (`SDL_IOFromConstMem`).
3. It checks `Start`'s frames against the header: a start or loop frame outside the sound is `InvalidData`. A loop start of -1 is the file's.
4. It calls the backend's `CreateDecoder` with the block, which is freed after the decoder's `Dispose`.

A failure frees what the steps before it made, and the `Stream` is disposed in every case. What the `Stream` throws is an `Io` failure with its message, cut at 1,024 characters. An exception of the allocator or the backend passes through once everything is freed, and ends the voice as any source's does.

**A source of `OpenStream` belongs to its engine,** whose allocator and backend it uses: `Play` of another engine throws an `ArgumentException` before anything changes, and the source stays the caller's. **A silent engine** has no backend, and so no codec: a cooked stream fails there with `Unsupported`, and its voice ends. A game's own source does play there.

**Rings and the worker's schedule.** Each streaming voice gets a ring of 16,384 frames at the source's rate (341 ms at 48 kHz), allocated by the owner thread at `Play`. It always has room for two channels (128 KiB), because a source knows its format only after `Start`, which runs on the worker; a mono stream uses half of it. The worker publishes frames first and then the state of the stream, and the audio thread takes the state first, so a stream that has ended and has nothing left to read is really over. The worker wakes every 10 ms, or at once when `Play` or a stop signals it, and for each stream in turn: runs `Start` if needed, then reads into the ring in chunks of at most 4,096 frames while at least 1,024 frames are free, but no more than a whole ring in one turn, so that a stream whose frames are taken as fast as they come doesn't keep the others waiting. A stream voice becomes audible once its ring holds 4,096 frames or its source has ended, which can delay its start (a late start, counted, if it had a start frame); `StartPaused` lets the game buffer first and start it sample-accurately later. A paused stream's ring stays full and the worker stops reading it.

**From the ring to the voice.** A clip's frames can be read in any order, those of a ring only once and forwards. So for each stretch of a block the mixer copies the frames it needs out of the ring, with the neighbours the resampler reads, plays the copy like a clip, and frees what the voice has passed, but for the one frame before its place. A block needs 9,000 frames at most (192,000 Hz at pitch 4 into 22,050 Hz); that room is part of the mixer's memory. A stream therefore sounds exactly as the same frames in a clip do. The one difference is at a start frame above 0: the resampler reads the frame before it from a clip, and silence from a stream, whose source begins there. A stream that is late, because its ring hadn't enough or its start frame had passed, skips nothing: it starts with its first frame and its whole fade-in, and counts as one late start if it had a start frame. The threshold holds for the start alone: a voice that has started plays whatever its ring has.

**Underruns:** when the ring holds fewer frames than a block needs, the audio thread plays what it has, then silence for the rest of the block, adds one to `StreamUnderruns`, and raises one `StreamUnderrun` event per run of starved blocks. The voice goes on at the frame where it was, so a gap delays the rest and loses nothing, while its fades and a stop go on by the clock. A pause in between doesn't end the run. The fade-out of a stolen voice counts too, but raises no event. It never waits for the worker.

**Truncation and corruption** (the second check carried from ADR-0017's review). Streams run on SDL_mixer's track path (section 6), and there a decode error and the end of the data look the same. stb_vorbis treats a frame it can't decode as the end (`src/decoder_stb_vorbis.c:227-230` at SDL_mixer `release-3.2.4`); the track's callback takes any read of 0 or less as the end of the audio (`src/SDL_mixer.c:388-389`), and while loops remain it seeks back to the loop start and plays on, never decrementing a count of -1 (`src/SDL_mixer.c:448-466`). So a looping stream over a file broken after its headers (bytes damaged in the middle, its last pages intact) never ends by itself: it replays the shortened section, and `MIX_Generate` keeps returning full buffers. A file cut short usually ends with a short count instead, because the seek back to the loop start fails and the track stops (`src/SDL_mixer.c:461-462`); the end-total check below catches that. The end can't reveal a broken file; the track's position can.

**The pass check** (Audio.Sdl3's decoder, AS4). SDL_mixer **wraps lazily**: the track adds the frames it hands over to its position, and a read that takes the last frame of a pass simply finishes the call, leaving the position at `FrameCount` (`src/SDL_mixer.c:437-438`). Only the next read, in the next call, sees the end (`src/SDL_mixer.c:388`) and sets the position to the loop start (`src/SDL_mixer.c:464`). The decoder's model follows the same rule. It starts at `StartFrame`, moves one frame per frame generated, and stays at `FrameCount` at the end of a pass; the first frame of the next call moves it to `LoopStart` when another pass is due. Two rules make the comparison exact:

- **Calls end on pass ends.** Each `MIX_Generate` request is at most 4,096 frames and the ring's free space, and never runs past the model's next pass end: a request that would cross it is split there, so every pass end is the end of some call. Looping stays SDL_mixer's, inside its read, so it stays gapless.
- **One loop at a time.** The decoder plays the track with a loop count of 1, or 0 for `Loops` 0, which is the only way 0 is ever set (through `MIX_PlayTrack`). It sets the count to 1 with `MIX_SetTrackLoops` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:458`) at the end of every pass that another pass follows, including the pass before the last. SDL_mixer's own decrement at the wrap (`src/SDL_mixer.c:455-456`) then leaves 0 for the last pass. Setting the count to 0 ahead of the last pass would stop the track at the end of the pass before it instead of wrapping (`src/SDL_mixer.c:448-452`). So the track can wrap at most once per call. A count of -1 is never handed to SDL_mixer, where a loop section that decodes nothing would wrap forever inside one `MIX_Generate` call (`src/SDL_mixer.c:448-466`).

After every call the decoder reads `MIX_GetTrackPlaybackPosition` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:428`) and compares it with the model. On intact data they agree exactly: the headless mixer runs at the stream's own rate, channel count and f32 format with one track and no fade or frame limit, so it asks the track for exactly the frames requested (`src/SDL_mixer.c:586-587`). An intact pass reads exactly `FrameCount` at its end. A pass that ends early at frame *e* wraps inside the call in which it ends, so that call ends at `LoopStart + (m - e)` instead of the model's *m* (`FrameCount` when the call reaches the pass end): the check **fires on the call that ends the short pass**, whatever the loop section's length, and `Decode` fails with `InvalidData` ("stream pass N ended at frame X of Y"); the voice ends `Failed`, with `StreamFailed`. The only way the two can agree is *e* = `LoopStart` with the seek back decoding the very frame that just failed, and then every frame of the pass was played. A pass that ends early with no loop left, or whose seek back fails, ends the call short instead, which the end-total check catches. A pass that runs long (or a decoder looping by itself) still reads `FrameCount` at the split; it fails one call later, when the model has wrapped and the track hasn't. This holds for every pass, the first included (a break inside the intro wraps to `LoopStart` early), and for `Loops` 0, *n* and -1 alike.

The final pass ends the stream: when the model reaches the expected total, `FrameCount - StartFrame` plus `Loops x (FrameCount - LoopStart)`, the decoder returns a short count, then 0, without asking SDL_mixer for more; a short count from `MIX_Generate` before that is the **end-total check**, and fails the same way. The engine's own source repeats that check for a backend's decoder that reports only its end: it asks for no frame behind the total, and a decoder that ends earlier fails with `InvalidData` ("stream ended at frame X of Y", counted over all passes). The frames of that last `Read`, at most 4,095, aren't heard, because a `Read` gives frames or an error. SDL_mixer also loops by itself when an Ogg file's comments carry its loop tags, and its decode would then never end. The tags are `LOOPSTART`, `LOOPLENGTH`, `LOOPEND` and `LOOPCOUNT`, matched ignoring case after a `_` or `-` at position 4 is removed, so `LOOP_START` and `loop-end` count too (`src/SDL_mixer_metadata_tags.c:1280-1283`, `src/SDL_mixer_metadata_tags.c:1295-1303`). So the audio importer (#283) refuses a source carrying any comment that is one of them under that normalisation (loop points come from the `.meta`), and its one-shot decoder sets `MIX_PROP_AUDIO_LOAD_IGNORE_LOOPS_BOOLEAN` (`Brutal.Sdl.Mixer/Generated/SdlMixer.Constants.gen.cs:15`) for the decoders that honour it. The stream path can't rely on that property: `MIX_SetTrackIOStream` builds its own load properties without it (`src/SDL_mixer.c:1758-1761`), and stb_vorbis, the only stream codec, reads the tags and loops on them whatever the property says (`MIX_PROP_AUDIO_LOAD_IGNORE_LOOPS_BOOLEAN` is never read there, `src/decoder_stb_vorbis.c:170-180`). That is why the pass check still has to catch a tagged file. A tagged file that reaches the runtime anyway fails the pass check when it loops, because the track's position runs past `FrameCount`. With `Loops` 0 there is no wrap to compare, and the end-total check stops it at `FrameCount`, so it plays exactly its cooked length. Corruption that still decodes (a flipped bit inside an audio packet) can play as noise without changing any length, so no check sees it; the pack's entry checksum (#282) is the defence. Garbage and headers cut short are refused when the decoder is created (ADR-0017's measurement) and fail the voice the same way.

## 6. Audio.Sdl3

```csharp
namespace BrutalEngine.Audio.Sdl3;

public static class SdlAudioBackend
{
    public static Result<IAudioBackend> Create(SdlAudioBackendOptions options);   // owner thread
}

public sealed record SdlAudioBackendOptions
{
    public required Logger Logger { get; init; }
    public string? Driver { get; init; }        // sets the SDL_AUDIO_DRIVER hint before the subsystem starts
}
```

That is the backend's whole public surface; the device, decoders and the status helper are internal, and no SDL type appears in a public signature.

**Lifetime.** `Create`, on the thread that will own the engine:

1. `MIX_Init` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:21`). SDL_mixer counts `MIX_Init` and `MIX_Quit` calls, so the audio importer in the same development-build process (ADR-0017) is unaffected (`src/SDL_mixer.c:687-723`). A failure fails `Create` with `Native`.
2. If `Driver` is set, `SDL_SetHint` for `Sdl.Constants.HintAudioDriver` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:11814`; `Brutal.Sdl/Generated/Sdl.Constants.gen.cs:133`). An `SDL_AUDIO_DRIVER` environment variable wins over the hint, as the platform's video hint does ([platform note section 3](platform.md#3-headless-mode)), so CI's `dummy` driver applies whatever the options say.
3. `SDL_InitSubSystem(SdlInitFlags.Audio)` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:11938`; `Brutal.Sdl/Generated/Enums/SdlInitFlags.gen.cs:10`). SDL counts subsystem references, so this works before, after or without the platform's `SDL_Init(SdlInitFlags.Video)` (`src/BrutalEngine.Platform.Sdl3/SdlVideoSession.cs:245`). A failure doesn't fail `Create`: the backend keeps its decoders, and every `OpenDevice` returns `Unavailable` with SDL's message, so the engine runs silent but streams still decode (section 7). The driver in use is read with `SDL_GetCurrentAudioDriver` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3408`) and logged at `Information`.

`Dispose` undoes exactly the steps that ran, in reverse: the open device first (the engine has already disposed it), `SDL_QuitSubSystem(SdlInitFlags.Audio)` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:11948`), `SDL_ResetHint` for the driver hint (`:11829`), but only if SDL took the backend's value and it is still there, because that call deletes any value, whoever set it, then `MIX_Quit` through `SdlMixer.PInvoke.Quit()` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:35`; not BRUTAL's `SdlMixer.Quit`, which also frees the callback handles of every other SDL_mixer user in the process), and finally `SDL_Quit` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:11968`) only when `SDL_WasInit(0)` (`:11958`) reports no subsystem left. That is the platform's rule from the other side (`src/BrutalEngine.Platform.Sdl3/SdlVideoSession.cs:186-189`; its stop already leaves another module's subsystem running, `src/BrutalEngine.Platform.Sdl3/SdlVideoSession.cs:19-21`), so either can stop first and SDL stops once, with the last. The recommended order in a host is still: platform, then audio, and audio stopped before the platform (section 8).

**The default device and its format.** `OpenDevice` with no name reads the default device's preferred format with `SDL_GetAudioDeviceFormat(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, ...)` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3456`). The binding has no named constant for the default device, so Audio.Sdl3 declares `0xFFFFFFFF`, SDL's value (`include/SDL3/SDL_audio.h:385`). It opens `SDL_OpenAudioDeviceStream` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3950`) on that id with an `SdlAudioSpec` (`Brutal.Sdl/Generated/Sdl.Structs.gen.cs:65-70`) of `SdlAudioFormat.F32` (`Brutal.Sdl/Generated/Enums/SdlAudioFormat.gen.cs:20`), 2 channels and the engine's rate, so the stream's input is exactly what the mixer writes and SDL converts to the hardware. The rate is the request's, or else the device's preferred one, or else 48,000 Hz when SDL can't tell that one or it is outside 22,050 to 192,000 Hz. A backend has one open device at a time: a second open is `Unavailable`. A rate outside 8,000 to 192,000 Hz and a period below 1 frame are misuse in every backend and throw before a device is looked for. A `BufferFrames` request sets `Sdl.Constants.HintAudioDeviceSampleFrames` (`Brutal.Sdl/Generated/Sdl.Constants.gen.cs:127`) just before the open and resets it after, also when the open fails or throws. A value that the hint has already, from the environment or another user of SDL, wins over the request and stays. A request above 8,192 frames, the most that `AudioEngineOptions.DeviceBufferFrames` allows, is lowered to 8,192 first, because SDL counts the buffer's bytes in an `int`, which wraps from 268,435,456 frames of stereo float on (`SDL_UpdatedAudioDeviceFormat` in SDL 3.4.12's `src/audio/SDL_audio.c`), and because closing a device can wait for the period to end. The hint counts at the hardware's rate. SDL reads the hint again when it opens a new default device (`src/audio/SDL_audio.c:1843` and `:2447` at `release-3.4.12`); ours is gone by then, so that device has SDL's own period. The device's `BufferFrames` is the period SDL reports for the open device, converted to frames of `Format`'s rate and rounded up, because the engine adds it to a time in those frames; when SDL reports none, it is the request's number, lowered the same way. It stays as it was when the device opened, also after the system's default device has changed. `SDL_GetAudioStreamDevice` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3606`) gives the logical device id the device then polls. A null stream, or a failure of a call after it, fails `OpenDevice` with `Unavailable` and SDL's message, and undoes the steps before it.

**The get-callback.** The stream is opened with the callback directly, so no separate `SDL_SetAudioStreamGetCallback` call is needed:

```csharp
internal sealed unsafe class SdlAudioDevice : IAudioDevice
{
    private GCHandle _self;                     // GCHandle.Alloc(this); its IntPtr is SDL's userdata
    private SdlAudioStream _stream;
    private float* _scratch;                    // 8,192 frames of stereo f32, allocated with the device

    // Sound: SDL passes back the userdata given to SDL_OpenAudioDeviceStream; the handle is freed only after
    // SDL_DestroyAudioStream has returned, so no callback can see a freed handle.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAudio(void* userdata, SdlAudioStream stream, int additional, int total);
    public AudioFormat Format { get; }
    // ... IAudioDevice
}
```

- The function pointer `&OnAudio` matches the binding's `delegate* unmanaged[Cdecl]<void*, SdlAudioStream, int, int, void>` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3954`); `[UnmanagedCallersOnly]` and a `GCHandle` need no reflection and no static state, so the path is NativeAOT-clean and reload-safe.
- `OnAudio` turns `additional` bytes into frames, rounds up to whole 256-frame blocks, renders them into the scratch buffer in chunks of at most 8,192 frames and hands each chunk to `SDL_PutAudioStreamData` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3752`). SDL calls it with the stream's lock held, so the put needs no locking of ours, and nothing else in the engine touches the stream while it runs. A `false` from the put is counted (it can't be logged on the audio thread), and the device goes on with the next chunk, so the renderer's time keeps up with the device's. Everything is inside a `try`/`catch` (section 4): an exception never crosses into SDL. After the renderer's first one the callback gives SDL nothing more and doesn't call the renderer again, so the device plays silence. `Poll`, on the owner thread, logs that exception, with at most 2,048 characters of its text, and the number of refused chunks, each once at `Error`.
- `Start` calls `SDL_ResumeAudioStreamDevice` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3864`): the stream opens paused. `Dispose` calls `SDL_DestroyAudioStream` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3940`), which also closes the logical device and returns after any running callback, then frees the handle and the scratch buffer.

**Status checks.** Audio.Sdl3 has its own internal helper, shaped like the platform's `SdlCheck` (`src/BrutalEngine.Platform.Sdl3/SdlCheck.cs:15`): `Check(byte status, string call)`, `NotNull(nint pointer, string call)` and `Count(int frames, string call)` for SDL_mixer's negative counts, each turning a failure into `EngineError.Native` with `SDL_GetError`'s text (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:2134`). Every SDL and SDL_mixer status goes through it; teardown calls that return nothing are the exceptions listed above.

**Decoding Ogg Vorbis** (`CreateDecoder`, on the stream worker; ADR-0017's track path, because the decoder API can't seek or loop):

1. `MIX_CreateMixer` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:76`) with an f32 spec at the stream's rate and channels: a headless mixer, never a device.
2. `MIX_CreateTrack` (`:283`), then `SDL_IOFromConstMem` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:2916`) over the engine's block, and `MIX_SetTrackIOStream` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:343`) with `closeio` true.
3. A properties set (`SDL_CreateProperties`, `SDL_SetNumberProperty`, `SDL_DestroyProperties`, `Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:2167`, `:2266`, `:2447`) with `PropPlayLoopsNumber` (1, or 0 for `Loops` 0: section 5's one-loop-at-a-time rule) and `PropPlayLoopStartFrameNumber` (`Brutal.Sdl.Mixer/Generated/SdlMixer.Constants.gen.cs:36-37`) and `PropPlayStartFrameNumber` (`Brutal.Sdl.Mixer/Generated/SdlMixer.Constants.gen.cs:41`) for `AudioStreamStart`, passed to `MIX_PlayTrack` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:558`) and destroyed after it.
4. `Decode` calls `MIX_Generate` (`:993`) for at most the destination, split at the model's next pass end, then runs section 5's pass check and the loop renewal. It then fills the rest of the destination with a further `MIX_Generate` call (more than one when the loop section is shorter than the destination), each split and checked the same way, so a split never returns fewer frames than requested; only the end of the last pass does (the `IAudioDecoder` contract, section 2). `Dispose` destroys the track and the mixer (`MIX_DestroyTrack` `:293`, `MIX_DestroyMixer` `:86`). `MIX_Generate` takes and returns bytes, not frames: `buflen` must be a whole number of frames (`include/SDL3_mixer/SDL_mixer.h:3141-3144`), so `Decode` passes `destination.Length x 4` for a destination of whole frames (`ArgumentException` otherwise) and divides the result by the frame size, 4 x channels (the byte count it returns, `src/SDL_mixer.c:658`). A negative result is a failure; a short one is the end of the last pass.

**Stream ownership on failure** (the first check carried from ADR-0017's review). For `MIX_CreateAudioDecoder_IO` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:1018`; used only by the importer) the header documents it: with `closeio` true a failed call closes the stream before it returns (`include/SDL3_mixer/SDL_mixer.h:3256-3258` at `release-3.2.4`). For `MIX_SetTrackIOStream` the header says nothing, but SDL_mixer's source closes the stream on every failure path when `closeio` is true: a bad track, an audio it can't load, and a failure inside the track set-up (`src/SDL_mixer.c:1749-1777`, `src/SDL_mixer.c:1677-1679`). So the rule for both: **after passing a stream with `closeio` true, the caller never closes it, whatever the result.** AS4 pins it with a test that passes a counting stream (`SDL_OpenIO`, `Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:2936`) and expects exactly one close after a refused stream, and none from our code.

**BRUTAL's log category.** Every generated wrapper traces on BRUTAL's `Sdl` or `SdlMixer` category (`Brutal.Sdl/Sdl.cs:151`, `Brutal.Sdl.Mixer/SdlMixer.cs:23`). BRUTAL's `LogSystem` is process-global and Platform.Sdl3 owns its bridge ([platform note section 10](platform.md#10-native-status-checks-and-the-brutal-log-bridge)), so Audio.Sdl3 installs none: with a platform running, those lines reach the engine logger at the bridge's levels; without one, `Trace` returns at its first check (`Brutal.Logging/LogCategory.cs:122`). With the bridge on and trace off it returns at the next (`Brutal.Logging/LogCategory.cs:128`), allocation-free, which matters because `SDL_PutAudioStreamData`'s wrapper traces on the audio thread; AS5's allocation check measures it. Audio.Sdl3's own messages go to `SdlAudioBackendOptions.Logger`.

**NativeAOT.** No reflection, `[UnmanagedCallersOnly]` callbacks only, both projects `IsAotCompatible`; BRUTAL declares no `IsAotCompatible`, so AS5 adds an `audio-stream` scenario to `tests/BrutalEngine.Aot.Smoke`: an Ogg Vorbis stream with a loop, decoded through Audio.Sdl3 and mixed under the `dummy` driver, with allocation checks on the decode loop and the callback. The importer's one-shot decode entries per format are #283's.

## 7. Device change and loss

**The approach: SDL's migration plus polling, no Platform events.** A logical device opened on the default device follows the system default: when the default changes, SDL moves it to the new device, and when its device disappears it stays on an internal "zombie" device that keeps consuming audio at the device's pace until a new default arrives (`src/audio/SDL_audio.c:782-798`, `src/audio/SDL_audio.c:2442-2531` at SDL `release-3.4.x`). So with the default device the engine never reopens anything, and the callback keeps running through a removal. SDL also reports these changes as events (`AudioDeviceAdded`, `AudioDeviceRemoved`, `AudioDeviceFormatChanged`, `Brutal.Sdl/Generated/Enums/SdlEventType.gen.cs:106-108`), but the platform's pump ignores them (`src/BrutalEngine.Platform.Sdl3/SdlEventTranslator.cs:14-15`), and Audio.Sdl3 can't reference Platform (same layer, no edge). Polling needs neither, works without a platform, and costs one or two SDL calls every 500 ms on the owner thread, so this note asks no Platform change.

`IAudioDevice.Poll`, from `Update` at most every 500 ms (by `TimeProvider`):

| Case | Detected by | Engine does | Game sees |
|------|-------------|-------------|-----------|
| Default device changed (headphones plugged in) | `SDL_GetAudioDeviceFormat` on the logical id reports a new rate or channel count (`FormatChanged`) | nothing: the mixer keeps its rate and the SDL stream converts | `DeviceChanged`, `DeviceChanges` + 1 |
| Default device changed, same format | not detected | nothing | nothing; sound moves with the default |
| Every output device removed | `SDL_GetAudioPlaybackDevices` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3421`, freed with `SDL_free` `:41`) returns none (`Lost`) | keeps the stream; SDL's zombie device keeps the callback running, so voices keep their timing | `DeviceLost`; `DeviceRestored` when a device is back |
| A device chosen by name was removed | its physical id is missing from the list (`Lost`) | disposes the device and opens the default device with the same renderer | `DeviceChanged`, then sound on the default |
| Opening fails (no driver, no device, a failed reopen) | `OpenDevice`'s `Result` | runs `Silent`: renders on the owner thread at real-time pace, retries `OpenDevice` every 2 s | `DeviceLost` with the error once; `DeviceRestored` on success |

- **Reopening never loses voices:** voices, buses and streams live in the engine, not the device, so a new device just starts calling the same `Render`. Before the new device starts, the old one is disposed (its last callback has returned), so `Render` never has two callers.
- **Silent mode** keeps everything the game observes the same as with a device: `Update` renders the frames the clock says have passed since the last `Update` (at most 100 ms; a longer gap, such as a debugger break, is skipped and counted in `SilentFrames`) into a scratch block and discards them, so voices finish, events fire and streams advance on time. `Create` with a null backend runs silent from the start; the headless host and tests use it.
- **Device choice by name** (`DeviceName`, `SelectDevice`): the first device whose name matches exactly (ordinal), from `SDL_GetAudioDeviceName` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:3443`); SDL instance ids don't persist across runs, names do. No match opens the default device and logs a `Warning`; `SelectDevice` returns `NotFound` in that case and keeps the current device.

## 8. Host integration

Audio has no loop of its own: a host creates it, calls `Update` once per frame on the owner thread, and disposes it. The Runtime does that by default from M2. **What Audio needs from the Runtime** (for the runtime note's revision):

1. **Step 80 (`HostStep` value reserved at `docs/design/runtime.md:154`):** after `GraphicsDevice` (70) and before the asset database (90), so loaders can create clips and every module finds audio ready. It creates the backend through a `HostBackends` audio factory (null: `SdlAudioBackend.Create` with the host's logger and the options' driver), then `AudioEngine.Create`. A backend failure, or an engine whose device didn't open, is **degradable**: a `Warning` "Audio device unavailable (continuing without audio)", a `HostFailure` for the step in `Degradations`, and the run continues with a silent engine (a null backend), so `EngineContext.Audio` is never null and game code needs no checks. `NoSurface` runs and the headless host default to a silent engine.
2. **Per frame:** `Update` from the default Audio module's `EndFrame`. The runtime's frame hooks run on every loop path, the minimised wait (`docs/design/runtime.md:316`) and the end of every frame (`docs/design/runtime.md:335`), so commands issued by this frame's schedules reach the mixer the same frame and device polls never stop. The module's other hooks do nothing.
3. **Order at shutdown:** the reverse of start: modules stop, the asset database is disposed (it disposes its clips), then the audio engine, then the backend, then the graphics device, window and platform. The engine must be disposed before the platform, because the platform's teardown is where SDL may stop (section 6).
4. **Context and options:** `EngineContext.Audio` (`IAudioEngine`) and an `EngineOptions` audio record carrying `AudioEngineOptions`' values (the setup file, voice limits, device name, buffer frames) plus a silent switch, and the project's mixer setup file loaded at start-up (Editor needs).
5. **Replace and remove** (ADR-0019): `HostBackends` takes an audio backend factory (level 4) or a whole `IAudioEngine` factory (FMOD after 1.0); removing the default Audio module leaves the game to call `Update` itself.

**Without the Runtime** (a test, a tool, a level-4 host), the same calls:

```csharp
Result<IAudioBackend> backend = SdlAudioBackend.Create(new SdlAudioBackendOptions { Logger = logger });
using AudioEngine audio = AudioEngine.Create(backend.GetValueOrDefault(null), new AudioEngineOptions { Logger = logger });
// each frame, on this thread:
audio.Update();
// at the end: dispose audio (the using), then the backend if it was created
```

## 9. Memory and ownership

| Object | Owner | Disposed by, when | Memory |
|--------|-------|-------------------|--------|
| `AudioEngine` | its creator (the Runtime) | owner thread, after every module and the asset database | native: voices, fade slots, bus buffers, rings, effect state, stream rings and encoded blocks, from `AudioEngineOptions.Allocator` |
| `IAudioBackend` | its creator; borrowed by the engine | owner thread, after the engine | SDL's and SDL_mixer's own |
| `IAudioDevice` | the engine | the engine (device change, `Dispose`) | the scratch buffer, the backend's own memory |
| `AudioClip` | its creator (Assets' loader) | any thread; PCM freed at the last reference (section 1) | native, from the allocator given to `Load` or `Create` |
| `IAudioStreamSource` | the engine after `Play`; the creator before | the stream worker after the voice ends | the source's own; the engine's for `OpenStream` |
| `IAudioEffect` | the engine after `ApplySetup` or `SetBusEffect` | owner thread, after the audio thread retires it | the effect's own (allocate in `Prepare`) |
| Handles, options, settings, events | values | | none |

- **Disposal order inside `AudioEngine.Dispose`:** dispose the device (no `Render` call after it returns), end the stream worker, which disposes every live source and decoder itself, on its thread, before the join returns, release every voice's clip reference and free the streams' rings, dispose every effect, free the engine's native memory. Clips outlive the engine safely; the engine never disposes a clip.
- **Leak checks:** every test wraps the engine's allocator, and the clips', in a `TrackingAllocator` and calls `ThrowIfLeaks` after `Dispose` ([memory](memory.md#rules)). The audio thread never calls an allocator, so `TrackingAllocator`'s lock is never taken there (section 4's guard checks it).
- **Allocation:** steady frames allocate no managed memory in `Update`, `Play` on a clip, the setters, the bus and scope calls, `Events`, `Statistics` and `GetLevels`. These allocate and belong to load time (the runtime's `MarkFrameNonSteady`): `Create`, `ApplySetup`, `SetBusEffect` of a new kind, `CreateScope`, `OpenStream`, `Play` on a stream (its ring), the first frame that grows the staging buffer, `GetPlaybackDevices`, `SelectDevice`, the `Update` that handles a device change, and failure messages.

## 10. Failure modes

| Failure | Result |
|---------|--------|
| Bad options, out-of-range or NaN arguments, a stale bus or scope, a wrong thread, `Play` with a disposed clip | exceptions: `ArgumentException` family, `StaleHandleException`, `WrongThreadException`, `ObjectDisposedException` |
| A finished, rejected or unknown voice handle | `false` from the call, `Finished` or `None` from `GetState` |
| No audio driver, no device, a device that won't open | `Create` still succeeds, `Silent`, `DeviceLost` with the error; the Runtime logs "continuing without audio" |
| `MIX_Init` fails | `SdlAudioBackend.Create` returns `Native` |
| Corrupt or unsupported clip payload | `AudioClip.Load` returns `InvalidData` or `Unsupported` naming the field |
| Corrupt or unsupported stream payload, a codec the backend lacks | the voice ends `Failed`, `StreamFailed` with the error |
| A stream truncated or broken mid-file, in any pass, looping or not | the pass check fails it: `StreamFailed` with `InvalidData` "stream pass N ended at frame X of Y" (section 5) |
| A stream source that throws or fails | `StreamFailed`; the voice ends `Failed` |
| A stream the worker can't keep fed | silence for the gap, `StreamUnderrun`, `StreamUnderruns` |
| Too many voices | stealing by priority, or `Rejected` |
| Too many streams | `Rejected`, whatever the priority; the source is disposed |
| Invalid mixer setup from data | `ApplySetup` and `FromJson` return `InvalidData`; the current setup stays |
| An unknown custom effect name | `Warning` once; the slot passes audio through |
| A custom effect that throws | bypassed from then on, `EffectFailed` |
| Any other exception on the audio thread | silence, then `InvalidOperationException` from the next `Update` (a crash in a host) |
| An engine call from the audio thread (development builds) | `InvalidOperationException` from the next `Update` naming the API |
| Device format change, removal, all devices gone | section 7's table |
| `DrainRetired` times out | `false`; the host reports the game load context as likely held |

## 11. Testing

| Area | Tests (`tests/BrutalEngine.Audio.Tests` unless noted) |
|------|------|
| Values and clips (AU1-AU3) | Every range and rule of section 1; `ACLP`: every field's failure, a payload one byte short and one long, version 0 and 2, non-finite floats, nothing allocated for a bad header; clip disposal while a voice plays frees the PCM at the right `Update` and never on the audio thread (a counting allocator records the thread) |
| Setup (AU6-AU9) | Each validation rule; `ToJson` then `FromJson` round-trips (CsCheck over random valid setups); the fixed layout: an unchanged setup writes identical bytes; built-ins added when missing |
| Mixer reference buffers (AU15-AU25) | Rendered through `OfflineAudioBackend` into memory and compared per feature (below) |
| Properties (CsCheck) | Random command sequences: every output sample finite and within [-1, 1]; voice gains and pans within their ranges; `left^2 + right^2 = 1` for mono pans; live voices never above `MaxVoices`; a stolen voice's priority never above the thief's; the same sequence renders the same bytes twice |
| Scheduling | A DC clip started at frame *t* has its first non-zero output at exactly *t*, also mid-block and across render calls of odd sizes; stops at a frame; late starts skip; loops have no gap |
| Threads and queues (AU12, AU30) | Ring property tests against a queue model; a full ring keeps commands staged and none is lost; the guard fires for an effect that calls `Play`; an effect that throws is bypassed; an engine exception surfaces at `Update`; `HaltOutput` (AU30): silence from the next block, idempotent, nothing retired disposed, no throw on a faulted engine, `WrongThreadException` off the owner thread |
| Allocation | 1,000 `Update`s with clip plays, setters and spatial voices allocate 0 managed bytes on the owner thread; 1,000 renders allocate 0 on the render thread after a warm-up |
| Stress (AU30) | 256 voices (`MaxVoices` 256), every frame 64 random plays, stops and parameter changes, a render thread pulling 10,000 blocks at once: `CallbackAllocatedBytes` 0, no guard hit, no non-finite sample, every voice accounted for at the end, leak-free |
| Streams (AU27, AU28) | A test source: start threshold, underrun counting and silence, the end, a failing and a throwing source, `MaxStreams`; `ASTM` header rules; a fake decoder that ends its last pass early fails with `InvalidData`, one that runs long is cut; loop arithmetic for 0, n and -1 |
| Devices in the engine (AU29) | A fake backend: `FormatChanged`, `Lost` on a named device falling back to the default, a failing open running silent and retrying every 2 s on a manual `TimeProvider`, silent mode advancing voices on time, the 100 ms cap; `DeviceOpenAttempts` counting each attempt (at `Create`, on a reopen and on each failed retry) with `DeviceChanges` unchanged by a failed retry, read from `Statistics` with no allocation |
| Reload (AU30) | A test game assembly in a collectible load context adds a custom effect and plays a custom source; stop the scope, re-apply the setup without it, `DrainRetired`, unload: the context is collected, repeatedly ([ADR-0021](../adr/0021-reload-game-code.md)) |
| Native boundary (`tests/BrutalEngine.Audio.Sdl3.Tests`, AS1-AS4, CI on Windows and Linux with `SDL_AUDIO_DRIVER=dummy`) | Create and dispose 10 times in one process, with and without a running platform, in both orders, `SDL_WasInit(0)` 0 at the end; open the default device and see `Render` called (`HintAudioDummyTimescale`, `Brutal.Sdl/Generated/Sdl.Constants.gen.cs:134`, speeds the dummy driver up); the `disk` driver captures a rendered clip to a file (`HintAudioDiskOutputFile`, `Brutal.Sdl/Generated/Sdl.Constants.gen.cs:131`) that matches the offline render; Vorbis: a looped stream equals the one-shot decode then the loop section, a start frame; the pass check: a file with zeroed bytes inside its loop section (its last pages intact) fails with `InvalidData` on the call that ends its first short pass, with `Loops` *n* (3) and with `Loops` -1, and through the end-total check with `Loops` 0; a loop section shorter than one call (`LoopStart` 0, `FrameCount` 1,024, the data broken at frame 512) fails on its first short pass, with `StartFrame` 100 and with no start frame; files truncated after their headers fail through the end-total check (the seek back fails, or creation refuses them) with `Loops` 0, `Loops` *n* and `Loops` -1; intact files with `Loops` 0, *n* and -1 and a start frame play 10 passes with no failure, every call that ends exactly on a pass end included, and with a pass of exactly 4,096 frames, so a split and a full call coincide (which pins the position identity and the lazy wrap); a loop section that decodes nothing ends the stream instead of hanging; a file carrying SDL_mixer's loop tags fails when it loops and is cut at `FrameCount` with `Loops` 0; `Decode` with a destination that isn't whole frames throws; a flipped-byte file's behaviour recorded, the counting-stream ownership test |
| NativeAOT (AS5) | The `audio-stream` smoke scenario, JIT and NativeAOT, on Linux and Windows CI, with its allocation checks |

**Reference buffers and tolerances.** Gain, pan, mixing, scheduling, fades and loops are checked exactly, against expected values computed in the test (a DC or ramp clip makes every expected sample a closed-form number). The resampler and filters are compared with a double-precision implementation in the test, within 1e-6 absolute, and the compressor and the limiter within 1e-5; the limiter also asserts the ceiling exactly. The reverb is compared with committed reference buffers (raw f32 files under the test project, generated once from the reviewed implementation), within 1e-5 absolute, because its coefficients use `MathF` functions whose last bit may differ between the Windows and Linux runtimes. A test needing a wider tolerance says why in a comment, as for golden images ([testing strategy](../05-testing-strategy.md#gpu-testing-without-gpus)).

**The real-device checklist** (manual, on the reference machine under Linux and under Windows 11; CI's `dummy` driver plays nothing): a clip and a stream are heard on the default device; plugging and unplugging headphones moves sound without a restart, and `DeviceChanged` appears when the format differs; removing every device keeps the game running and sound returns with a device; a named device removed falls back to the default; `BufferFrames` 256 and 2,048 both play cleanly; sleep and resume. It joins docs/05's release-candidate item "audio device switch".

The CI tier: `src/BrutalEngine.Audio*` already selects the full tier (`.github/scripts/ci-tier.sh:16`), but `tests/BrutalEngine.Audio.Sdl3.Tests/` isn't in its test-path list; AS1 adds it there with a case in `ci-tier-test.sh`, as for the other backends' test projects.

## 12. Issue split

Every row is counted the same way, in units measured on `main` at this note's base: source with every XML doc section, `PublicAPI.Unshipped.txt` lines (one per type and member, two for a get-and-init property, eight for a record struct's generated members plus two per positional field), and tests at 1x the source, or 1.3x and 1.6x for mixer and DSP rows, whose reference buffers and property tests run longer.

| Unit | Lines | Measured |
|------|------:|----------|
| E*n*: an enum of *n* members | 11 + 4*n* | `src/BrutalEngine.Platform/MouseButton.cs`: 35 lines for 6 members |
| V: a record struct of up to 4 fields | 35 | `src/BrutalEngine.Platform/MouseWheelData.cs`: 35 |
| D: a data member (property, factory, small method) | 13 | `src/BrutalEngine.Platform/Vfs/VfsPath.cs`: 188 for 14 members |
| L: a member with an algorithm or I/O behind it | 24 | `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`: 291 for 12 members |
| R: one validation, format or behaviour rule | 24 | `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs`: 307 for 13 rules; `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`: 565 for 29 checks (19.5 each) |
| T: an internal DTO property | 5 | `src/BrutalEngine.Core/Logging/LogCategoryState.cs`: 21 for 4 members |
| Project scaffolding | 35 | `src/BrutalEngine.Platform/BrutalEngine.Platform.csproj`: 11 and `tests/BrutalEngine.Platform.Tests/BrutalEngine.Platform.Tests.csproj`: 17, plus the solution, the Architecture.Tests reference and CHANGELOG, about 7 |

Each project's issues share its `PublicAPI.Unshipped.txt`, so they run one at a time in this order; Audio.Sdl3's run beside Audio's once their blockers land. Counted is Src + API + Tests.

| Issue | Blocked by | Scope: lines (unit) | Src | API | Tests | Counted |
|-------|------------|---------------------|----:|----:|------:|--------:|
| AU1 feat(audio): add the Audio project and its value types | this note | project scaffolding 35; `AudioFormat` 35 (V); `AudioSampleFormat` 19 (E2); `AudioTime` 35 (V); `AddSeconds`, `ToSeconds`, `Immediate` 39 (3 D); `AudioCodec` 15 (E1); `AudioCodecs` 19 (E2); rules 48 (2 R: `AudioTime`'s sample-rate range, its rounding and result range) | 245 | 33 | 245 | 523 |
| AU2 feat(audio): add audio clips from samples | AU1 | `AudioClip` properties 104 (8 D); `Create` 24 (L); `Dispose` and the voice reference count 48 (2 L); rules 48 (2 R: format ranges, finite samples) | 224 | 10 | 224 | 458 |
| AU3 feat(audio): load cooked clips | AU2 | `Load` 24 (L); `ACLP` rules 168 (7 R: version, sample format, channels, rate, frame count and exact length, loop start, finite samples) | 192 | 1 | 192 | 385 |
| AU4 feat(audio): add voice, bus and scope handles | AU1 | `AudioVoice`, `AudioBus`, `AudioScope` 105 (3 V); `AudioVoiceState` 35 (E6); `AudioFinishReason` 39 (E7) | 179 | 45 | 179 | 403 |
| AU5 feat(audio): add play options | AU4 | `AudioPlayOptions` 169 (13 D); rules 72 (3 R: volume, pitch and pan ranges; loops and frames; fades) | 241 | 26 | 241 | 508 |
| AU6 feat(audio): add effect settings | AU1 | `FilterSettings`, `LimiterSettings` 70 (2 V); `ReverbSettings`, `CompressorSettings` 96 (2 V, 2 D); rules 96 (4 R: the four kinds' ranges) | 262 | 52 | 262 | 576 |
| AU7 feat(audio): add the effect settings union | AU6 | `AudioEffectKind` 35 (E6); `AudioEffectSettings` factories and payloads 156 (12 D); rules 48 (2 R: the wrong payload, the custom name grammar) | 239 | 21 | 239 | 499 |
| AU8 feat(audio): add the mixer setup | AU7 | `AudioBusSetup` 91 (7 D); `AudioMixerSetup` 39 (3 D); rules 144 (6 R: name grammar, unique names, built-ins kept, parents and cycles, 64 buses, 4 effects) | 274 | 37 | 274 | 585 |
| AU9 feat(audio): read and write mixer setup JSON | AU8 | `FromJson`, `ToJson` 48 (2 L); DTO properties 60 (12 T); the source-generated context 35 (V); rules 96 (4 R: versions, unknown properties, fixed layout, number format) | 239 | 2 | 239 | 480 |
| AU10 feat(audio): add the backend contract | AU1 | `IAudioBackend`, `IAudioDevice`, `IAudioRenderer` 143 (11 D); `AudioDeviceRequest`, `AudioDeviceInfo` 70 (2 V); `AudioDevicePoll` 23 (E3) | 236 | 41 | 236 | 513 |
| AU11 feat(audio): add the offline backend and the decoder contract | AU10 | `OfflineAudioBackend` 39 (3 D); `Render` 24 (L); `IAudioDecoder` 13 (D); `AudioDecoderRequest` 61 (V, 2 D: six fields); rules 48 (2 R: one device at a time, whole frames) | 185 | 21 | 185 | 391 |
| AU12 feat(audio): add the command and event rings | AU1 | the internal single-producer rings 144 (6 L); rules 96 (4 R: power-of-two capacity, full behaviour (commands stay staged, events are dropped and counted by their producer), publication order, one producer per ring: the command, audio-event and worker-to-owner rings each under a two-thread stress test) | 240 | 0 | 312 (1.3x) | 552 |
| AU13 feat(audio): create and dispose the engine | AU4, AU10, AU12 | `AudioEngineOptions` 130 (10 D); `IAudioEngine` shell, `AudioEngine.Create`, `Dispose` 48 (2 L); rules 96 (4 R: option ranges, thread checks, owned versus borrowed objects, disposal order) | 274 | 24 | 274 | 572 |
| AU14 feat(audio): play and control clip voices | AU13, AU5, AU3 | `Play`, two `Stop`s, `SetPaused`, `SetVolume`, `SetPitch`, `SetPan`, `SetPosition` 192 (8 L); `IsPlaying`, `GetState` 26 (2 D); rules 48 (2 R: finished handles, staging growth) | 266 | 10 | 266 | 542 |
| AU15 feat(audio): mix voices with sample-accurate scheduling | AU14 | the block renderer and fade slots 96 (4 L); rules 144 (6 R: start at a frame, late starts, stop at a frame, the declick, parameter ramps, clip loops) | 240 | 0 | 312 (1.3x) | 552 |
| AU16 feat(audio): resample voices and steal by priority | AU15 | the Hermite resampler 48 (2 L); resampler rules 96 (4 R: fixed-point step, edges and loops, the copy path, pitch range); stealing rules 96 (4 R: priority, oldest on ties, rejection, the fade slot) | 240 | 0 | 312 (1.3x) | 552 |
| AU17 feat(audio): route voices through buses | AU16, AU8 | `GetBus`, `TryGetBus`, `Master` 39 (3 D); the bus graph 24 (L); rules 120 (5 R: evaluation order, solo, mono constant power, stereo balance, bus balance) | 183 | 3 | 238 (1.3x) | 424 |
| AU18 feat(audio): control buses and read their levels | AU17 | `SetBusVolume`, `SetBusPan`, `SetBusMute`, `SetBusSolo`, `GetLevels` 120 (5 L); `AudioLevels` 35 (V); rules 48 (2 R: mute ramp, level publication) | 203 | 19 | 264 (1.3x) | 486 |
| AU19 feat(audio): attenuate and pan voices by position | AU18 | `AudioSpatial` 35 (V); `AudioRolloff` 23 (E3); `ListenerPosition` 13 (D); the spatial update 24 (L); rules 96 (4 R: linear, inverse, none, pan from the listener) | 191 | 18 | 248 (1.3x) | 457 |
| AU20 feat(audio): report voice events | AU15 | `AudioEvent` 48 (V, D: five fields); `AudioEventKind` 39 (E7); `Events` 13 (D); rules 72 (3 R: the voice-done array, dropped audio events, draining the worker-to-owner ring and its dropped count) | 172 | 23 | 172 | 367 |
| AU21 feat(audio): publish statistics | AU20 | `AudioStatistics` 182 (14 D); `Statistics` 13 (D); rules 24 (R: the sequence lock) | 219 | 16 | 219 | 454 |
| AU22 feat(audio): group voices in scopes | AU17 | `DefaultScope` 13 (D); `CreateScope`, `DestroyScope`, `SetScopePaused`, `SetScopeVolume`, `StopScope` 120 (5 L); rules 72 (3 R: paused positions, volume ramps, `MaxScopes`) | 205 | 6 | 205 | 416 |
| AU23 feat(audio): add low-pass and high-pass filters | AU17, AU7 | the biquad 48 (2 L); rules 96 (4 R: cookbook coefficients, cutoff clamp, denormals, parameter changes) | 144 | 0 | 230 (1.6x) | 374 |
| AU24 feat(audio): add the reverb | AU23 | the comb, all-pass and processing 72 (3 L); rules 72 (3 R: tunings scaled to the rate, parameter mapping, width) | 144 | 0 | 230 (1.6x) | 374 |
| AU25 feat(audio): add the compressor and limiter | AU23 | detector, gain computer, smoothing, lookahead 96 (4 L); rules 96 (4 R: linked detector, attack and release, ceiling guarantee, the default master limiter) | 192 | 0 | 307 (1.6x) | 499 |
| AU26 feat(audio): apply setups and custom effects | AU25, AU9 | `IAudioEffect` 39 (3 D); `SetBusEffect`, `ApplySetup`, `Setup`, the retire path 72 (3 L); rules 120 (5 R: bypass on a throw, kept voices and bus identity, custom names, preparation, slots) | 231 | 7 | 231 | 469 |
| AU27 feat(audio): stream sources through a worker | AU26 | `IAudioStreamSource` 39 (3 D); `AudioStreamStart` 35 (V); the stream ring and worker 96 (4 L); rules 72 (3 R: start threshold, underruns, the end and failures) | 242 | 16 | 315 (1.3x) | 573 |
| AU28 feat(audio): play cooked streams | AU27, AU11 | `Play(IAudioStreamSource)`, `OpenStream` 48 (2 L); `ASTM` rules 120 (5 R: version, codec, channels and rate, lengths, the stream limit); length accounting 48 (2 R: truncation, the expected end) | 216 | 2 | 281 (1.3x) | 499 |
| AU29 feat(audio): run without a device and follow device changes | AU28 | `AudioDeviceStatus` 23 (E3); `DeviceStatus`, `GetPlaybackDevices`, `AudioStatistics.DeviceOpenAttempts` 39 (3 D); the silent clock, device open and fallback, polling, `SelectDevice` 96 (4 L); rules 96 (4 R: the 100 ms cap, retry every 2 s, the events, the kept rate) | 254 | 9 | 254 | 517 |
| AU30 feat(audio): enforce the audio-thread rules | AU29 | the guard, the allocation counter, exception capture 72 (3 L); `DrainRetired`, `HaltOutput` 48 (2 L); rules 72 (3 R: guarded entry points, the fault path, retired objects) | 192 | 2 | 307 (1.6x) | 501 |
| AS1 feat(audio-sdl3): add the backend and its SDL lifetime | AU10 | project scaffolding and the CI tier case 35; `SdlAudioBackend.Create`, `Dispose` 48 (2 L); `SdlAudioBackendOptions` 26 (2 D); the status helper 72 (3 L); rules 96 (4 R: the driver hint, subsystem reference and `SDL_Quit`, `MIX_Init` and quit, undo on failure) | 277 | 14 | 277 | 568 |
| AS2 feat(audio-sdl3): open the default device and pull the mixer | AS1, AU10 | `OpenDevice`, the callback, its handle, `Start` 96 (4 L); rules 120 (5 R: the preferred rate, the buffer hint, block rounding and chunks, failed puts, the exception path) | 216 | 0 | 216 | 432 |
| AS3 feat(audio-sdl3): follow device changes | AS2 | `Poll`, `GetPlaybackDevices` 48 (2 L); rules 96 (4 R: format change, removed device, no device, names) | 144 | 0 | 144 | 288 |
| AS4 feat(audio-sdl3): decode Ogg Vorbis streams | AS1, AU11 | `CreateDecoder`, `Decode`, `Dispose` 72 (3 L); rules 216 (9 R: stream ownership, loop properties, start frame, negative statuses, bytes to frames, the end-total check (a truncated stream fails with `Loops` 0, `Loops` *n* and `Loops` -1), requests split at pass ends, one loop at a time, the lazy pass check (a stream with zeroed bytes in its loop section, and a loop section shorter than one call broken inside it, fail on their first short pass; an intact one never does, a call that ends exactly on a pass end included; intact `Loops` 1 and `Loops` 3 reach their exact expected totals)) | 288 | 0 | 288 | 576 |
| AS5 test(aot): smoke-test audio streaming | AS4, AS2, AU28 | the `audio-stream` scenario in `tests/BrutalEngine.Aot.Smoke` and its CI lines (tests only, about 220) | 0 | 0 | 220 | 220 |

The rows come to about 16,600 counted lines: Audio about 14,500, Audio.Sdl3 about 2,100. Rows below 400 are kept where merging two would pass 650: AU3 (with AU2, 843), AU11 (with AU10, 904), AU20 (with AU21, 821), the three DSP rows (each its own reference buffers) and AS3 (the only part a real device must verify); AS5 is tests only. Outside this split: the Runtime's step 80, its default Audio module and options (the runtime note's revision, blocked by AU29 and AS2), the asset loaders (#282's A33, blocked by AU3 and AU28), the audio importer and its one-shot decode smoke entries (#283), the mixer setup importer (the pipeline note's P51, blocked by AU9), and a debug-overlay audio panel (reads `Statistics`, `GetLevels` and voice states).

## Levels of control

What each level of control ([ADR-0019](../adr/0019-levels-of-control.md)) offers for audio.

| Level | Offers | Through |
|-------|--------|---------|
| Use | Sound with no setup: the Runtime starts the engine and the default module; scripts and systems call `Play` with a clip from an `AssetRef<AudioClip>`, music streams on the `music` bus | `EngineContext.Audio`, `Play`, `OpenStream` (sections 1 and 8) |
| Configure | The bus graph, bus volumes and effects as the project's mixer setup file or `ApplySetup`; voice and stream limits, the sample rate, the buffer size; the output device by name, changed at run time from a settings menu | `AudioMixerSetup`, `AudioEngineOptions`, `GetPlaybackDevices`, `SelectDevice` |
| Extend | Custom DSP effects on any bus; custom streaming sources (procedural music, a network voice stream, another codec decoded in managed code) | `IAudioEffect`, `IAudioStreamSource` |
| Replace | Another device backend (a different audio API, an offline renderer); another `IAudioEngine` altogether (ADR-0004's FMOD path); no Runtime at all (section 8's calls) | `IAudioBackend`, `IAudioEngine`, `HostBackends` (section 8) |

**Stable extension points** (ADR-0019, decision 3): `IAudioEffect`, `IAudioStreamSource`, `IAudioBackend` with `IAudioDevice`, `IAudioRenderer` and `IAudioDecoder`, and `IAudioEngine`. Each is public API with the contract in sections 1, 2, 4 and 5, tests (section 11) and the example below. `AudioEngine`, `AudioClip` and the setup records are sealed: used, not subclassed.

- **`IAudioEffect`** is called on the audio thread with an interleaved stereo block of at most 256 frames; it must not allocate, lock, block, call the engine or throw (decision 6: an extension called on the hot path keeps the hot-path rules), and must allocate everything in `Prepare`. A setup names it as `Custom(name)` and `ApplySetup`'s `customEffects` maps the name to a factory; the factories aren't kept after the call. While a factory or `Prepare` runs, every member of the engine throws `InvalidOperationException`: the swap has already decided what it keeps. An unknown name is a `Warning` and a pass-through slot, so an edited setup never stops play.
- **`IAudioStreamSource`** runs on the stream worker and may allocate and block; it must produce looped sequences as section 5 says, and report its end with a short count.

```csharp
sealed class Bitcrush : IAudioEffect             // game code; in the setup: { "kind": "custom", "name": "game.bitcrush" }
{
    private float _step = 1f / 16f;
    public void Prepare(AudioFormat format, int maxBlockFrames) { }
    public void Process(Span<float> block) { for (int i = 0; i < block.Length; i++) block[i] = MathF.Round(block[i] / _step) * _step; }
    public void Reset() { }
    public void Dispose() { }
}
```

## Editor needs

What the editor needs from audio ([ADR-0020](../adr/0020-editor-before-1-0.md)): data it saves, inspects or edits live, and how audio behaves inside a host it doesn't own.

- **One engine, several worlds.** The editor owns one `AudioEngine` (one device) for its whole session and gives each world a scope: the play world's voices go to a play scope, the editor's previews to a preview scope, and the edit world plays nothing, because no game systems run in edit mode. Pausing play, or the Game view losing focus, calls `SetScopePaused(play, true)`: voices hold their sample position, streams stay buffered, and resume continues sample-accurately. Stop calls `StopScope(play)` then `DestroyScope(play)`. Scopes are independent of buses, so a preview isn't affected by the game's bus mutes.
- **Clip preview outside play mode.** The Assets panel plays a clip, or the first seconds of a stream, in the preview scope with `Play` and stops it with `Stop`; the clip comes from the editor's own asset database. `GetLevels(Master)` drives a meter. A waveform view renders a clip through `OfflineAudioBackend` with a separate engine, never touching the device.
- **The mixer setup as text data.** The project keeps its bus graph in a `*.audiomixer.json` file under ADR-0022's rules ([ADR-0022](../adr/0022-text-scenes.md)): `ToJson` writes a fixed layout (a format version, buses in declaration order, one object per bus with fields in declaration order, effects in chain order, numbers in invariant shortest round-trip form, fixed indentation, no timestamps or editor state), so saving an unchanged setup changes no bytes. Buses are identified by their unique names, never by position. The editor's mixer panel (a later editor version) edits it live: `ApplySetup` swaps the graph at a block boundary, keeps every voice and every bus handle whose name survives, and moves voices on a removed bus to `master`.
- **A host the engine doesn't own.** The engine has no loop and no window; it needs only `Update` once per frame on its owner thread, which the editor's host calls from its own loop. A host that stops calling it (a paused editor loop) loses nothing: commands stay staged, voices keep playing on the audio thread, finished voices keep their slots and events wait for the next `Update`; only the device polls pause. Engines can be created and disposed several times in one process (tests do it), and the backend's SDL lifetime doesn't depend on the platform's (section 6).
- **Game-code reload** ([ADR-0021](../adr/0021-reload-game-code.md)). The engine holds no game-assembly types except the custom effects and stream sources a game hands it, and no delegates or callbacks into game code: events are polled, and `ApplySetup` drops its factories at once. Before the game's load context unloads, the editor stops the play scope (its sources retire), re-applies the project's setup without the game's custom effects (they retire), and calls `DrainRetired`; a `false` names the audio engine as the likely holder in the editor's unload report. AU30's test loads, plays and unloads a game assembly repeatedly and fails if the context isn't collected.
- **Inspection.** The editor's later audio panel and the debug overlay's voice list read `Statistics`, `GetLevels`, `GetState` and `Events`: owner-thread reads that allocate nothing.

## Consistency with ADR-0004, ADR-0017 and Architecture 3.11

| They say | This note | Why |
|----------|-----------|-----|
| "reopening the default device on change" (3.11) | SDL3 migrates a default logical device itself; the engine reopens only a named device that disappeared | Section 7: SDL's own mechanism, cited from its source |
| State back "the same way", through a lock-free queue (3.11) | Voice completion through per-slot words; other events through a ring | Completion must not be lost when a ring is full |
| Stale handles throw (3.5) | Voice handles return false; bus and scope handles throw | Voices end asynchronously, by the sound's own length |
| Thread checks "asserted in debug builds" (3.2) | Owner-thread checks in every build; the audio-thread guard in development builds | As Platform, Graphics, World and Runtime |
| "debug builds instrument it" (docs/05) | The callback's allocation counter in every build, the guard in development builds | The counter costs two thread-local reads per callback |
| ADR-0017 leaves to this note: sample format, short/long threshold, long non-Vorbis sources, CI re-cooks, stream ownership on failure, mid-stream truncation | `Int16` by default; 10 s; cooked to PCM with a warning; no re-cook comparison; the caller never closes after `closeio`; every pass checked against the cooked frame count through the track's position, so looping stays SDL_mixer's and gapless | Sections 1 and 5 |

Nothing here deviates from an ADR. ADR-0004's `IAudioEngine` is the engine abstraction, SDL3 audio streams are the device layer, and the mixer is ours; ADR-0017's decoder-only use of SDL3_mixer, its track path and its lifetime rules are followed as written.

## Not verified

- The note is design only; no audio code exists yet. ADR-0017's prototype measured the decode and stream paths on Linux and Windows with the `dummy` driver.
- SDL behaviour cited from SDL's source or documentation, not observed: default-device migration and the zombie device (section 7), that `SDL_GetAudioDeviceFormat` on a logical id reports the migrated device's format, the `SDL_AUDIO_DRIVER` hint taking effect when the audio subsystem starts after video, the dummy and disk drivers' timescale hints, and the callback running with the stream lock held. AS2 and AS3 verify what the `dummy` and `disk` drivers can show; migration and removal need a real device (section 11's checklist), and the reference machine's audio output hasn't been confirmed yet.
- SDL_mixer behaviour from its `release-3.2.4` source: stream closing on `MIX_SetTrackIOStream` failures, the refcounted `MIX_Init`, decode errors ending a pass like the end of the data and then looping, the lazy wrap, and the track's position matching the frames generated exactly (section 5's pass check). The note's review observed the lazy wrap, the position identity and the failed seek of a cut file with a probe against the pinned native library on linux-x64 only; AS4's tests pin each one on Windows and Linux.
- What a flipped byte inside a Vorbis audio packet does (silence, an early end or noise) wasn't run; AS4 records it.
- The cost of 256 voices with Hermite resampling and the DSP set on the reference machine, garbage-collection pauses on the audio thread, and real-device latency: measured by AU30's stress test and later benchmarks, not here.
- Windows and Linux are the tested targets; macOS keeps its code paths but nothing ran there ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)).
- The asset loaders (#282) and the importer (#283) aren't merged; this note fixes only what they call and read.
