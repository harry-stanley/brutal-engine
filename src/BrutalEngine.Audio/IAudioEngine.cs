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

    /// <summary>Hands the calls made since the last update to the mixer, together and in the order they were made.</summary>
    /// <remarks>
    /// Call it once per frame. Calls that don't fit the mixer's queue wait, in order, for a later update; none is lost.
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public void Update();

    /// <summary>Plays <paramref name="clip"/> on a new voice, from the next <see cref="Update"/> on.</summary>
    /// <param name="clip">
    /// The clip, which any number of voices can play at once. The caller still owns it. Each voice holds its own reference
    /// on the clip's samples, so disposing the clip while it plays is safe: they're freed once the last voice lets go.
    /// </param>
    /// <param name="options">
    /// How to play it; start from <c>new AudioPlayOptions()</c>. <see cref="AudioPlayOptions.Bus"/>,
    /// <see cref="AudioPlayOptions.Scope"/> and <see cref="AudioPlayOptions.Priority"/> are neither checked nor used yet.
    /// </param>
    /// <returns>
    /// The voice; or <c>default(AudioVoice)</c> when <see cref="AudioEngineOptions.MaxVoices"/> voices are live already,
    /// and then nothing was queued and the clip isn't referenced.
    /// </returns>
    /// <remarks>
    /// The checks run in the order the exceptions are listed, before anything changes: a call that throws leaves no voice,
    /// no reference on the clip and nothing queued.
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="clip"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="clip"/> is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An option is outside the range its docs give, or is NaN; or <see cref="AudioPlayOptions.LoopStartFrame"/>, then
    /// <see cref="AudioPlayOptions.StartFrame"/>, isn't less than <see cref="AudioClip.FrameCount"/>. The message names the
    /// option.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The call was one more than the queue holds, and it couldn't grow.</exception>
    public AudioVoice Play(AudioClip clip, in AudioPlayOptions options);
}
