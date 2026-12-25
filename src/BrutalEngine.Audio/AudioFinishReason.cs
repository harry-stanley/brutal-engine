namespace BrutalEngine.Audio;

/// <summary>Why a voice finished.</summary>
/// <remarks>The values are fixed: new members are only ever added, never renumbered (docs/design/audio.md section 1).</remarks>
public enum AudioFinishReason
{
    /// <summary>No reason (value 0, the default): nothing finished.</summary>
    None = 0,

    /// <summary>
    /// The voice played to the end of its clip or stream, after every loop pass it was asked for; or its start came so
    /// late that nothing was left to play.
    /// </summary>
    Ended = 1,

    /// <summary>A stop request ended the voice, after its declick or fade-out, or at once if it made no sound.</summary>
    Stopped = 2,

    /// <summary>
    /// The voice limit was reached and this voice, the lowest-priority live voice (the earliest-started among equals),
    /// gave its slot to a new voice of the same or a higher priority. It fades out over 5 ms, or is cut when no fade
    /// slot is free.
    /// </summary>
    Stolen = 3,

    /// <summary>
    /// The voice never played: the voice limit was reached and every live voice had a higher priority, the mixer wasn't
    /// done with too many stolen voices, or, for a stream, <see cref="AudioEngineOptions.MaxStreams"/> others were in use.
    /// Its handle was finished from the start.
    /// </summary>
    Rejected = 4,

    /// <summary>The voice's scope was stopped or destroyed, which stops every voice in it.</summary>
    ScopeStopped = 5,

    /// <summary>The clip the voice played was disposed, which stops the voice with a 5 ms declick.</summary>
    ClipDisposed = 6,

    /// <summary>
    /// The voice's stream failed: its source or decoder reported a failure or threw, its data was corrupt, truncated or
    /// in a codec the backend lacks, or its start or loop frame was out of range.
    /// </summary>
    Failed = 7,
}
