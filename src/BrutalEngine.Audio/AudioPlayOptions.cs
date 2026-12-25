using System;

namespace BrutalEngine.Audio;

/// <summary>
/// The settings of one play of a sound: its bus and scope, volume, pitch and pan, priority, loops, start and fade-in
/// (docs/design/audio.md section 1, "Play options").
/// </summary>
/// <remarks>
/// <para>
/// Start from <c>new AudioPlayOptions()</c>, which has the defaults given in the property docs, and set only what the
/// sound needs. <c>default(AudioPlayOptions)</c>, which is also what the elements of a new array hold, is all zero
/// instead, and isn't valid: its <see cref="Pitch"/> of 0 is out of range.
/// </para>
/// <para>
/// Setting a property checks nothing. The ranges in the property docs are the ones
/// <see cref="IAudioEngine.Play(AudioClip, in AudioPlayOptions)"/> checks, and
/// <see cref="IAudioEngine.Play(IAudioStreamSource, in AudioPlayOptions)"/> but for the lengths.
/// </para>
/// <para>
/// Equality compares every property. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct AudioPlayOptions
{
    /// <summary>
    /// Creates the default options: <see cref="Volume"/> 1, <see cref="Pitch"/> 1, <see cref="Priority"/> 128,
    /// <see cref="LoopStartFrame"/> -1, and every other property zero, which is no bus, no scope and
    /// <see cref="AudioTime.Immediate"/>.
    /// </summary>
    public AudioPlayOptions()
    {
    }

    /// <summary>The bus the voice feeds.</summary>
    /// <value>
    /// No bus (<see cref="AudioBus.IsNone"/>) by default, meaning the <c>sfx</c> bus for a clip and the <c>music</c>
    /// bus for a stream; otherwise a bus of the engine the sound plays on (<see cref="IAudioEngine.GetBus"/>).
    /// </value>
    public AudioBus Bus { get; init; }

    /// <summary>The scope the voice belongs to.</summary>
    /// <value>No scope (<see cref="AudioScope.IsNone"/>) by default, meaning the engine's default scope.</value>
    public AudioScope Scope { get; init; }

    /// <summary>The voice's volume, as a linear gain: 0 is silent, 1 leaves the sound as it is.</summary>
    /// <value>1 by default; from 0 to 4 (about +12 dB).</value>
    public float Volume { get; init; } = 1f;

    /// <summary>The playback speed as a factor, which moves the pitch with it: 2 is twice as fast, an octave up.</summary>
    /// <value>1 by default, meaning the clip's own rate, whatever the engine's is; from 0.25 to 4.</value>
    public float Pitch { get; init; } = 1f;

    /// <summary>The voice's place between the speakers: -1 is left, 0 the centre and 1 right.</summary>
    /// <value>0 by default; from -1 to 1.</value>
    public float Pan { get; init; }

    /// <summary>
    /// How strongly the voice holds its slot when all <see cref="AudioEngineOptions.MaxVoices"/> are in use: a new voice takes
    /// the slot of the live voice with the lowest priority, the one played first among equals, unless that priority is higher
    /// than its own. Then the new voice is rejected.
    /// </summary>
    /// <value>128 by default; any value.</value>
    public byte Priority { get; init; } = 128;

    /// <summary>How many times the sound repeats after its first pass.</summary>
    /// <value>0 by default, meaning it plays once; <c>n</c> repeats it <c>n</c> times, and -1 until it's stopped.</value>
    public int Loops { get; init; }

    /// <summary>The frame a repeat starts from, in the source's own frames.</summary>
    /// <value>
    /// -1 by default, meaning the source's own loop start (<see cref="AudioClip.LoopStartFrame"/> for a clip); otherwise
    /// 0 or more.
    /// </value>
    public long LoopStartFrame { get; init; } = -1;

    /// <summary>The frame the first pass starts from, in the source's own frames.</summary>
    /// <value>0 by default; 0 or more.</value>
    public long StartFrame { get; init; }

    /// <summary>When the voice starts, as a frame of the mixer's timeline.</summary>
    /// <value>
    /// <see cref="AudioTime.Immediate"/> by default, meaning as soon as the mixer takes the voice, and so does any frame
    /// below 0. When a later frame has passed by then, the voice skips what it would have played since, repeats included,
    /// so it stays in time with the others; one that would have ended makes no sound. A stream can't skip, so it starts late,
    /// with its first frame. A frame that passes while the voice is
    /// paused isn't late: the voice starts when it's resumed, and skips nothing.
    /// </value>
    public AudioTime StartAt { get; init; }

    /// <summary>
    /// The length of the fade-in from silence, in seconds. It rises evenly from the voice's first frame on; a voice that
    /// starts late skips the part of it that has passed, unless it plays a stream.
    /// </summary>
    /// <value>0 by default, meaning no fade-in; from 0 to 60. A fade-in shorter than 5 ms takes 5 ms.</value>
    public float FadeInSeconds { get; init; }

    /// <summary>
    /// Whether the voice starts paused: it makes no sound and stays at <see cref="StartFrame"/> until it's resumed with
    /// <see cref="IAudioEngine.SetPaused"/>.
    /// </summary>
    /// <value><see langword="false"/> by default.</value>
    public bool StartPaused { get; init; }

    /// <summary>
    /// Throws if an option is outside its documented range; returns normally otherwise. The checks run in the order
    /// <see cref="Volume"/>, <see cref="Pitch"/>, <see cref="Pan"/>, <see cref="Loops"/>, <see cref="LoopStartFrame"/>,
    /// <see cref="StartFrame"/>, <see cref="FadeInSeconds"/>, so the first one broken is named. The other options accept
    /// any value.
    /// </summary>
    /// <remarks>
    /// Checks what the options alone can show; <c>Play</c> also checks the frames against the source's length. Allocates
    /// only when it throws. Safe to call from any thread.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An option is outside its range, or is NaN or infinite. The message names the option and
    /// <see cref="ArgumentOutOfRangeException.ActualValue"/> is its value. For a <see cref="Pitch"/> of 0, which
    /// <c>default(AudioPlayOptions)</c> has, the message also says to start from <c>new AudioPlayOptions()</c>.
    /// </exception>
    internal void Validate()
    {
        const string Parameter = "options";
        ThrowIfOutside(Volume, 0f, 4f, "AudioPlayOptions.Volume must be from 0 to 4.");
        ThrowIfOutside(
            Pitch,
            0.25f,
            4f,
            Pitch == 0f
                ? "AudioPlayOptions.Pitch must be from 0.25 to 4. default(AudioPlayOptions) has a pitch of 0: start from new AudioPlayOptions()."
                : "AudioPlayOptions.Pitch must be from 0.25 to 4.");
        ThrowIfOutside(Pan, -1f, 1f, "AudioPlayOptions.Pan must be from -1 to 1.");
        if (Loops < -1)
        {
            throw new ArgumentOutOfRangeException(Parameter, Loops, "AudioPlayOptions.Loops must be -1 (until stopped) or more.");
        }

        if (LoopStartFrame < -1)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, LoopStartFrame, "AudioPlayOptions.LoopStartFrame must be -1 (the source's own loop start) or more.");
        }

        if (StartFrame < 0)
        {
            throw new ArgumentOutOfRangeException(Parameter, StartFrame, "AudioPlayOptions.StartFrame must be 0 or more.");
        }

        ThrowIfOutside(FadeInSeconds, 0f, 60f, "AudioPlayOptions.FadeInSeconds must be from 0 to 60.");

        static void ThrowIfOutside(float value, float min, float max, string message)
        {
            // Accepts what is inside rather than rejecting what is outside: every comparison with NaN is false.
            if (!(value >= min && value <= max))
            {
                throw new ArgumentOutOfRangeException(Parameter, value, message);
            }
        }
    }
}
