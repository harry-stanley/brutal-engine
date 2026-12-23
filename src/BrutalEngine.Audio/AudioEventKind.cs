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
}
