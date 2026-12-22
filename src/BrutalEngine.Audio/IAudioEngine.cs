using System;

namespace BrutalEngine.Audio;

/// <summary>
/// The game's audio engine: what the game and the Runtime hold to play sound (docs/design/audio.md section 1, "The
/// engine"). <see cref="AudioEngine"/> is the engine's own mixer behind it.
/// </summary>
/// <remarks>
/// <para>
/// Threading: every member, <see cref="IDisposable.Dispose"/> included, may be called only on the owner thread, the
/// thread that created the engine; a call from any other thread throws <see cref="Core.WrongThreadException"/> naming
/// the member, before any other check.
/// </para>
/// <para>
/// Voices: a voice ends on the mixer's side whenever its sound does, which a game can't predict, so a call on a voice that
/// has finished isn't an error. The calls that change a voice return <see langword="false"/> and do nothing when
/// <see cref="IsPlaying"/> is false for it: it has finished, or is <c>default(AudioVoice)</c>. A value out of range is an
/// error whatever the voice's state: it throws <see cref="ArgumentOutOfRangeException"/> and changes nothing. A handle
/// carries no engine: one that another engine issued is a finished voice here or, if a live voice of this engine has the
/// same slot and generation, that voice.
/// </para>
/// <para>
/// Nothing a call asks for reaches the mixer before the next <see cref="Update"/>.
/// </para>
/// </remarks>
public interface IAudioEngine : IDisposable
{
    /// <summary>Gets the mixer's output format: 32-bit float samples, 2 channels, at the engine's rate.</summary>
    /// <value>The output format; its <see cref="AudioFormat.SampleRate"/> is in frames per second.</value>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public AudioFormat OutputFormat { get; }

    /// <summary>
    /// Hands the calls made since the last update to the mixer, together and in the order they were made, then lets go of
    /// the voices that have finished: their slots are free for new voices, and their clips are no longer referenced.
    /// </summary>
    /// <remarks>
    /// Call it once per frame. Calls that don't fit the mixer's queue wait, in order, for a later update; none is lost.
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public void Update();

    /// <summary>Plays <paramref name="clip"/> on a new voice, from the next <see cref="Update"/> on.</summary>
    /// <param name="clip">
    /// The clip, which any number of voices can play at once. The caller still owns it. Each voice holds its own reference
    /// on the clip's samples until the <see cref="Update"/> that sees the voice finish, or the engine's disposal, so
    /// disposing the clip while it plays is safe: its samples are freed with the last reference.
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

    /// <summary>Gets whether a voice is still in play: pending, playing, paused or fading out.</summary>
    /// <param name="voice">The voice.</param>
    /// <returns><see langword="false"/> when the voice has finished or is <c>default</c>.</returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public bool IsPlaying(AudioVoice voice);

    /// <summary>Gets where a voice is in its life, as the mixer last reported it.</summary>
    /// <param name="voice">The voice.</param>
    /// <returns>
    /// <see cref="AudioVoiceState.Pending"/> from <see cref="Play"/> until the mixer reports another state;
    /// <see cref="AudioVoiceState.Finished"/> for good once it has finished; <see cref="AudioVoiceState.None"/> only for
    /// <c>default(AudioVoice)</c>.
    /// </returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public AudioVoiceState GetState(AudioVoice voice);
}
