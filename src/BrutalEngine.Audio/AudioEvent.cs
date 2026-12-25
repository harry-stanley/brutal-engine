using BrutalEngine.Core;

namespace BrutalEngine.Audio;

/// <summary>One thing that happened in the audio engine, as <see cref="IAudioEngine.Events"/> lists it.</summary>
/// <param name="Kind">What happened, which tells which of the other values are set.</param>
/// <param name="Voice">The voice it happened to; <c>default</c> for an event of no voice.</param>
/// <param name="Reason">Why the voice finished; <see cref="AudioFinishReason.None"/> with any other kind.</param>
/// <param name="Time">
/// When it happened, on the mixer's timeline. For a voice that finished it is the first frame without the voice: a clip of
/// 300 frames that starts at frame 1,000 finishes at 1,300, and a fade-out of 240 frames from frame 2,000 on at 2,240. A
/// voice that makes no sound when it is stopped, paused or not started yet, finishes at the stop's frame, and one whose
/// clip is over before it can start at the start of the mixer's block that found that. The mixer works while the game
/// does, so this can be up to one block after <see cref="IAudioEngine.Time"/>. A voice that was rejected or stolen
/// finishes in the play that did it, at the <see cref="IAudioEngine.Time"/> of that moment, although a stolen one still fades
/// out. The failure of a stream has the <see cref="IAudioEngine.Time"/> that the game knew when the engine found it: the
/// voice still plays what it has, and its own end comes later. For a stream that has run dry it is the first silent frame.
/// </param>
/// <param name="Error">
/// What failed, for <see cref="AudioEventKind.StreamFailed"/>; <see langword="null"/> with any other kind, also for the voice
/// that finished because of it.
/// </param>
/// <remarks>
/// <para>
/// <c>default(AudioEvent)</c> is no event: its <paramref name="Kind"/> is <see cref="AudioEventKind.None"/>. Two events are
/// equal when all five values are.
/// </para>
/// <para>
/// Immutable and safe to use from any thread. No member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct AudioEvent(
    AudioEventKind Kind, AudioVoice Voice, AudioFinishReason Reason, AudioTime Time, EngineError? Error);
