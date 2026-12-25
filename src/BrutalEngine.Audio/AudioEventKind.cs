namespace BrutalEngine.Audio;

/// <summary>What an <see cref="AudioEvent"/> reports.</summary>
/// <remarks>
/// The values are fixed: new members are only ever added, never renumbered (docs/design/audio.md section 1). Each kind is
/// added together with what raises it, so a game should ignore the kinds it doesn't know.
/// </remarks>
public enum AudioEventKind
{
    /// <summary>No event (value 0, the default).</summary>
    None = 0,

    /// <summary>
    /// A voice has finished: <see cref="AudioEvent.Voice"/> is the voice, <see cref="AudioEvent.Reason"/> says why, and
    /// <see cref="AudioEvent.Time"/> when.
    /// </summary>
    VoiceFinished = 1,

    /// <summary>
    /// A voice's stream has failed: <see cref="AudioEvent.Voice"/> is the voice and <see cref="AudioEvent.Error"/> says what went
    /// wrong. The voice still plays the frames its source gave before, and finishes with <see cref="AudioFinishReason.Failed"/>.
    /// </summary>
    StreamFailed = 2,

    /// <summary>
    /// A stream has run dry: its source was too slow, so its voice is silent until more frames come, and then goes on where it
    /// was. <see cref="AudioEvent.Voice"/> is the voice, and <see cref="AudioEvent.Time"/> the first silent frame. A gap gives
    /// one event, however long it is.
    /// </summary>
    StreamUnderrun = 3,
}
