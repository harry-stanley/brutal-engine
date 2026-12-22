using System;
using BrutalEngine.Audio.Effects;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// An effect in a slot of a bus: it changes what the bus has mixed, block by block (docs/design/audio.md section 3, "The DSP
/// set").
/// </summary>
/// <remarks>
/// Threading: the owner thread makes an effect, configures it before its first block, and disposes it once the mixer can't run
/// any more. In between it belongs to the audio thread, where no member may allocate, wait or throw.
/// </remarks>
internal abstract class BusEffect : IDisposable
{
    /// <summary>Takes the effect's settings. Called before the first block, or between two.</summary>
    /// <param name="settings">Checked settings of the kind the effect was made for.</param>
    internal abstract void Configure(in AudioEffectSettings settings);

    /// <summary>Changes one block in place. The blocks come one after the other without a gap, silent ones too.</summary>
    /// <param name="block"><see cref="Mixer.BlockFrames"/> stereo frames, left before right.</param>
    internal abstract void Process(Span<float> block);

    /// <summary>Forgets all past sound, so the next block is processed as if it were the first. Audio thread.</summary>
    internal abstract void Reset();

    /// <summary>Frees the effect's memory. Owner thread; no other member is called after it.</summary>
    public abstract void Dispose();
}
