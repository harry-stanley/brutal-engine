using System;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// An effect in a slot of a bus: it changes what the bus has mixed, block by block (docs/design/audio.md section 3, "The DSP
/// set").
/// </summary>
/// <remarks>
/// Threading: the owner thread makes an effect, configures it before its first block, and disposes it once the mixer has let
/// go of it. In between it belongs to the audio thread, where no member may allocate, wait or throw.
/// </remarks>
internal abstract class BusEffect : IDisposable
{
    /// <summary>Makes the engine's own effect for the settings of a slot. It still has to be configured.</summary>
    /// <param name="settings">Checked settings.</param>
    /// <param name="sampleRate">The mixer's sample rate, in Hz.</param>
    /// <param name="allocator">Where an effect that needs native memory gets it; it must outlive the effect.</param>
    /// <returns>The effect, or <see langword="null"/> for an empty slot and for a kind that doesn't run yet.</returns>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal static BusEffect? Create(AudioEffectSettings settings, int sampleRate, INativeAllocator allocator) => settings.Kind switch
    {
        AudioEffectKind.LowPass or AudioEffectKind.HighPass => new BiquadEffect(sampleRate),
        AudioEffectKind.Compressor => new CompressorEffect(sampleRate),
        AudioEffectKind.Limiter => new LimiterEffect(sampleRate, allocator),
        _ => null,
    };

    /// <summary>
    /// Takes the effect's settings. Before the first block they apply at once. Between two blocks, one that acts on the sound
    /// directly moves to its new value in an even ramp over the next block, and of several calls the last one counts.
    /// </summary>
    /// <param name="settings">Checked settings of the kind the effect was made for.</param>
    internal abstract void Configure(in AudioEffectSettings settings);

    /// <summary>Changes one block in place. The blocks come one after the other without a gap, silent ones too.</summary>
    /// <param name="block"><see cref="Mixer.BlockFrames"/> stereo frames, left before right.</param>
    internal abstract void Process(Span<float> block);

    /// <summary>Forgets all past sound, so the next block is processed as if it were the first. Audio thread.</summary>
    internal abstract void Reset();

    /// <summary>
    /// Frees the effect's memory. Owner thread; no other member is called after it. It must not throw: the effects behind it
    /// wouldn't be disposed, nor would the engine's native memory be freed.
    /// </summary>
    public abstract void Dispose();
}
