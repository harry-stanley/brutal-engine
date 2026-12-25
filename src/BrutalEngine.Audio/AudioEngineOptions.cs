using System;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio;

/// <summary>
/// The settings of an <see cref="AudioEngine"/>: its logger, allocator and clock, the mixer's buses, how many voices,
/// streams and scopes it holds, the output rate, the device it asks for and the size of its command ring
/// (docs/design/audio.md section 1, "The engine").
/// </summary>
/// <remarks>
/// An immutable record, safe to share between threads while none changes the lists in its <see cref="Setup"/>. Setting a
/// property checks nothing: the ranges in the property docs are the ones <see cref="AudioEngine.Create"/> checks, and a
/// value outside one makes it throw before it allocates any native memory.
/// </remarks>
public sealed record AudioEngineOptions
{
    /// <summary>The output rate used while <see cref="SampleRate"/> is <see langword="null"/>: 48,000 Hz.</summary>
    internal const int DefaultSampleRate = 48_000;

    /// <summary>The logger the engine writes its messages to. Borrowed: it must outlive the engine.</summary>
    /// <value>Required; must not be <see langword="null"/>.</value>
    public required Logger Logger { get; init; }

    /// <summary>The allocator the engine's native memory comes from. Borrowed: it must outlive the engine.</summary>
    /// <value>
    /// <see langword="null"/> by default, meaning the engine uses a <see cref="HeapAllocator"/> of its own. A given
    /// allocator is never disposed by the engine.
    /// </value>
    /// <remarks>
    /// The owner thread calls it, and for a cooked stream (<see cref="IAudioEngine.OpenStream"/>) the engine's stream thread too,
    /// maybe at the same time. So a given one has to be safe for calls from several threads once a cooked stream is played, as
    /// <see cref="HeapAllocator"/> and <see cref="TrackingAllocator"/> are.
    /// </remarks>
    public INativeAllocator? Allocator { get; init; }

    /// <summary>The clock for device polls and the silent clock.</summary>
    /// <value><see cref="TimeProvider.System"/> by default; must not be <see langword="null"/>.</value>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>The mixer's buses: which there are, which bus each one feeds, and what is heard of each one.</summary>
    /// <value>
    /// <see cref="AudioMixerSetup.Default"/> by default, a new object for every options object, so two of these are equal only
    /// when they share a setup. Must not be <see langword="null"/>, and must keep the rules of a valid
    /// <see cref="AudioMixerSetup"/>. <see cref="AudioEngine.Create"/> copies what it needs, so later changes of the setup's
    /// lists don't reach the engine.
    /// </value>
    /// <remarks>
    /// The mixer applies <see cref="AudioBusSetup.Volume"/>, <see cref="AudioBusSetup.Pan"/>, <see cref="AudioBusSetup.Mute"/>
    /// and <see cref="AudioBusSetup.Solo"/>, and runs the filters, compressors and limiters of
    /// <see cref="AudioBusSetup.Effects"/>. The sound passes through a reverb unchanged for now, and through a custom effect,
    /// which logs a <c>Warning</c>: only <see cref="IAudioEngine.ApplySetup"/> takes factories for those. The limiter of the
    /// default setup keeps the output at or below -1 dBFS and delays it by 1 ms. An output that is too loud all the same,
    /// because <c>master</c> has no limiter or a volume above 1, is clamped, which distorts it.
    /// </remarks>
    public AudioMixerSetup Setup { get; init; } = AudioMixerSetup.Default;

    /// <summary>The number of voices that can play at once, streams included.</summary>
    /// <value>64 by default; from 1 to 1,024.</value>
    public int MaxVoices { get; init; } = 64;

    /// <summary>
    /// The number of streamed voices that can play at once, counted inside <see cref="MaxVoices"/>. One more is rejected whatever
    /// its priority. A stream counts until its source is disposed, a little after its voice has finished.
    /// </summary>
    /// <value>8 by default; from 1 to 64, and at most <see cref="MaxVoices"/>.</value>
    public int MaxStreams { get; init; } = 8;

    /// <summary>The number of scopes that can exist at once.</summary>
    /// <value>32 by default; from 1 to 256.</value>
    public int MaxScopes { get; init; } = 32;

    /// <summary>The mixer's output rate, in frames per second.</summary>
    /// <value>
    /// <see langword="null"/> by default, meaning 48,000 Hz; otherwise from 22,050 to 192,000.
    /// </value>
    public int? SampleRate { get; init; }

    /// <summary>The name of the playback device to open.</summary>
    /// <value><see langword="null"/> by default, meaning the system default. Recorded as given.</value>
    public string? DeviceName { get; init; }

    /// <summary>The device buffer size to ask the backend for, in frames.</summary>
    /// <value><see langword="null"/> by default, meaning the backend's choice; otherwise from 64 to 8,192.</value>
    public int? DeviceBufferFrames { get; init; }

    /// <summary>
    /// The number of slots in the command ring, which carries the engine's calls to the audio thread, and the first size
    /// of the staging buffer, where the calls wait for the next <see cref="AudioEngine.Update"/>.
    /// </summary>
    /// <value>
    /// 4,096 by default; a power of two from 256 to 65,536. A slot costs 64 bytes of native memory in each of the two, so
    /// 128 bytes together. The ring keeps its size; the staging buffer doubles when it's full.
    /// </value>
    public int CommandCapacity { get; init; } = 4096;

    /// <summary>
    /// Throws if an option is missing or outside its documented range. The checks run in the order <see cref="Logger"/>,
    /// <see cref="TimeProvider"/>, <see cref="Setup"/> for <see langword="null"/>, <see cref="MaxVoices"/>,
    /// <see cref="MaxStreams"/> (its range, then against <see cref="MaxVoices"/>), <see cref="MaxScopes"/>,
    /// <see cref="SampleRate"/>, <see cref="DeviceBufferFrames"/>, <see cref="CommandCapacity"/> and last the rules of
    /// <see cref="Setup"/>, so the first one broken is named.
    /// </summary>
    /// <returns>The buses of <see cref="Setup"/>, from <see cref="AudioMixerSetup.Resolve"/>.</returns>
    /// <remarks>Allocates them. Safe to call from any thread while none changes the setup's lists.</remarks>
    /// <exception cref="ArgumentNullException">
    /// <see cref="Logger"/>, <see cref="TimeProvider"/> or <see cref="Setup"/> is <see langword="null"/>. The message names the
    /// option.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A count, rate or capacity is outside its range. The message names the option and
    /// <see cref="ArgumentOutOfRangeException.ActualValue"/> is its value.
    /// </exception>
    /// <exception cref="ArgumentException"><see cref="Setup"/> breaks a rule, which the message names.</exception>
    internal ResolvedBus[] Validate()
    {
        const string Parameter = "options";
        if (Logger is null)
        {
            throw new ArgumentNullException(Parameter, "AudioEngineOptions.Logger must not be null.");
        }

        if (TimeProvider is null)
        {
            throw new ArgumentNullException(Parameter, "AudioEngineOptions.TimeProvider must not be null.");
        }

        if (Setup is null)
        {
            throw new ArgumentNullException(Parameter, "AudioEngineOptions.Setup must not be null.");
        }

        ThrowIfOutside(MaxVoices, 1, 1024, "AudioEngineOptions.MaxVoices must be from 1 to 1,024.");
        ThrowIfOutside(MaxStreams, 1, 64, "AudioEngineOptions.MaxStreams must be from 1 to 64.");
        if (MaxStreams > MaxVoices)
        {
            throw new ArgumentOutOfRangeException(
                Parameter,
                MaxStreams,
                string.Create(CultureInfo.InvariantCulture, $"AudioEngineOptions.MaxStreams must be at most MaxVoices ({MaxVoices})."));
        }

        ThrowIfOutside(MaxScopes, 1, 256, "AudioEngineOptions.MaxScopes must be from 1 to 256.");
        if (SampleRate is int rate)
        {
            ThrowIfOutside(rate, 22_050, 192_000, "AudioEngineOptions.SampleRate must be from 22,050 to 192,000, or null.");
        }

        if (DeviceBufferFrames is int frames)
        {
            ThrowIfOutside(frames, 64, 8192, "AudioEngineOptions.DeviceBufferFrames must be from 64 to 8,192, or null.");
        }

        if (CommandCapacity is < 256 or > 65_536 || !BitOperations.IsPow2(CommandCapacity))
        {
            throw new ArgumentOutOfRangeException(
                Parameter, CommandCapacity, "AudioEngineOptions.CommandCapacity must be from 256 to 65,536 and a power of two.");
        }

        Result<ResolvedBus[]> buses = Setup.Resolve();
        return buses.TryGetError(out EngineError error) ? throw new ArgumentException(error.Message, Parameter) : buses.Value;

        static void ThrowIfOutside(int value, int min, int max, string message)
        {
            if (value < min || value > max)
            {
                throw new ArgumentOutOfRangeException(Parameter, value, message);
            }
        }
    }
}
