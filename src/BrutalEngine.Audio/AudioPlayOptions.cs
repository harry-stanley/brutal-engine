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
/// Setting a property checks nothing. The ranges in the property docs are the ones <c>Play</c> checks, the engine call
/// these options are for; the engine doesn't have that call yet.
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
    /// bus for a stream.
    /// </value>
    public AudioBus Bus { get; init; }

    /// <summary>The scope the voice belongs to.</summary>
    /// <value>No scope (<see cref="AudioScope.IsNone"/>) by default, meaning the engine's default scope.</value>
    public AudioScope Scope { get; init; }

    /// <summary>The voice's volume, as a linear gain: 0 is silent, 1 leaves the sound as it is.</summary>
    /// <value>1 by default; from 0 to 4 (about +12 dB).</value>
    public float Volume { get; init; } = 1f;

    /// <summary>The playback speed as a factor, which moves the pitch with it: 2 is twice as fast, an octave up.</summary>
    /// <value>1 by default; from 0.25 to 4.</value>
    public float Pitch { get; init; } = 1f;

    /// <summary>The voice's place between the speakers: -1 is left, 0 the centre and 1 right.</summary>
    /// <value>0 by default; from -1 to 1.</value>
    public float Pan { get; init; }

    /// <summary>How strongly the voice holds its slot when every voice is in use: a higher priority keeps it.</summary>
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
    /// <value><see cref="AudioTime.Immediate"/> by default, meaning as soon as the mixer takes the voice; any value.</value>
    public AudioTime StartAt { get; init; }

    /// <summary>The length of the fade-in from silence, in seconds.</summary>
    /// <value>0 by default, meaning no fade-in; from 0 to 60.</value>
    public float FadeInSeconds { get; init; }

    /// <summary>Whether the voice starts paused, ready to be resumed later.</summary>
    /// <value><see langword="false"/> by default.</value>
    public bool StartPaused { get; init; }
}
