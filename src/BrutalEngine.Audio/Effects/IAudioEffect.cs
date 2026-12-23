using System;

namespace BrutalEngine.Audio.Effects;

/// <summary>
/// An effect that a game writes itself, for a slot of any bus (docs/design/audio.md section 1, "Mixer setup and effects"). A
/// mixer setup names it with <see cref="AudioEffectSettings.Custom"/>.
/// </summary>
/// <remarks>
/// <para>
/// The engine doesn't run custom effects yet: <see cref="IAudioEngine.ApplySetup"/> takes their factories, and the slots pass
/// the sound through.
/// </para>
/// <para>
/// Threading: <see cref="Prepare"/> and <see cref="IDisposable.Dispose"/> are for the engine's owner thread,
/// <see cref="Process"/> and <see cref="Reset"/> for the audio thread, where an effect must not allocate, lock, wait, call the
/// engine or throw.
/// </para>
/// </remarks>
public interface IAudioEffect : IDisposable
{
    /// <summary>Allocates all the effect needs. Owner thread, once, before any other call.</summary>
    /// <param name="format">The mixer's format: 32-bit float samples, 2 channels, at the engine's rate in frames per second.</param>
    /// <param name="maxBlockFrames">The most frames a block has.</param>
    public void Prepare(AudioFormat format, int maxBlockFrames);

    /// <summary>Changes one block in place. Audio thread.</summary>
    /// <param name="block">Interleaved stereo samples, left before right.</param>
    public void Process(Span<float> block);

    /// <summary>Forgets all past sound, so that the next block is processed as if it were the first. Audio thread.</summary>
    public void Reset();
}
