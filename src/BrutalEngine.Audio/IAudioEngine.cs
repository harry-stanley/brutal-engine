using System;

namespace BrutalEngine.Audio;

/// <summary>
/// The game's audio engine: what the game and the Runtime hold to play sound (docs/design/audio.md section 1, "The
/// engine"). <see cref="AudioEngine"/> is the engine's own mixer behind it.
/// </summary>
/// <remarks>
/// Threading: every member, <see cref="IDisposable.Dispose"/> included, may be called only on the owner thread, the
/// thread that created the engine; a call from any other thread throws <see cref="Core.WrongThreadException"/> naming
/// the member, before any other check.
/// </remarks>
public interface IAudioEngine : IDisposable
{
    /// <summary>Gets the mixer's output format: 32-bit float samples, 2 channels, at the engine's rate.</summary>
    /// <value>The output format; its <see cref="AudioFormat.SampleRate"/> is in frames per second.</value>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public AudioFormat OutputFormat { get; }
}
