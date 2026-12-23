using System;

namespace BrutalEngine.Audio.Effects;

/// <summary>
/// An effect that a game writes itself, for a slot of any bus (docs/design/audio.md section 1, "Mixer setup and effects"). A
/// mixer setup names it with <see cref="AudioEffectSettings.Custom"/>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IAudioEngine.ApplySetup"/> takes the factories that make the effects, and the engine owns what they return. It
/// calls <see cref="Prepare"/>, then <see cref="Reset"/> before the first block, <see cref="Process"/> for every block, on
/// silence too, and <see cref="IDisposable.Dispose"/> once the mixer has let go of the effect.
/// </para>
/// <para>
/// Threading: <see cref="Prepare"/> and <see cref="IDisposable.Dispose"/> are for the engine's owner thread,
/// <see cref="Process"/> and <see cref="Reset"/> for the audio thread, where an effect must not allocate, lock, wait, call the
/// engine or throw. One that throws there isn't called again, but for its disposal.
/// <see cref="Prepare"/> can't call the engine either; <see cref="IDisposable.Dispose"/> can.
/// </para>
/// </remarks>
public interface IAudioEffect : IDisposable
{
    /// <summary>Allocates all the effect needs. Owner thread, once, before any other call.</summary>
    /// <param name="format">The mixer's format: 32-bit float samples, 2 channels, at the engine's rate in frames per second.</param>
    /// <param name="maxBlockFrames">The most frames a block has: 256.</param>
    /// <remarks>
    /// It runs in the middle of an <see cref="IAudioEngine.ApplySetup"/>, so every member of the engine throws
    /// <see cref="InvalidOperationException"/>. That, and whatever else this throws, reaches the caller of that method unless it
    /// is caught here, and the old setup stays.
    /// </remarks>
    public void Prepare(AudioFormat format, int maxBlockFrames);

    /// <summary>Changes one block in place. Audio thread.</summary>
    /// <param name="block">Interleaved stereo samples, left before right.</param>
    public void Process(Span<float> block);

    /// <summary>Forgets all past sound, so that the next block is processed as if it were the first. Audio thread.</summary>
    public void Reset();
}
