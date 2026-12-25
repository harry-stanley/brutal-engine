namespace BrutalEngine.Audio;

/// <summary>Where a voice is in its life, as the audio engine reports it for an <see cref="AudioVoice"/>.</summary>
/// <remarks>The values are fixed: new members are only ever added, never renumbered (docs/design/audio.md section 1).</remarks>
public enum AudioVoiceState
{
    /// <summary>No voice (value 0, the default): the state of <c>default(AudioVoice)</c> and of nothing else.</summary>
    None = 0,

    /// <summary>
    /// The voice hasn't started: the mixer hasn't taken its play command, hasn't reached the block with its start frame
    /// or, for a streamed voice, waits for its first 4,096 frames, or for all of them when there are fewer. A voice that is
    /// resumed before its start is pending again.
    /// </summary>
    Pending = 1,

    /// <summary>The mixer is playing the voice.</summary>
    Playing = 2,

    /// <summary>The voice is paused and silent, after a ramp of 5 ms if it was playing, and keeps its position until it's resumed.</summary>
    Paused = 3,

    /// <summary>The voice is fading out after a stop, and finishes when the fade ends.</summary>
    Stopping = 4,

    /// <summary>
    /// The voice has finished and never plays again; an <see cref="AudioFinishReason"/> says why. A rejected voice is
    /// finished from the start. A voice keeps this state for good: its slot goes to new voices, but its handle never
    /// refers to one of them. It's also the state of a handle the engine never issued.
    /// </summary>
    Finished = 5,
}
