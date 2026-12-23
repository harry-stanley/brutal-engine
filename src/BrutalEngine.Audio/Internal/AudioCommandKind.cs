namespace BrutalEngine.Audio.Internal;

/// <summary>What an <see cref="AudioCommand"/> does. A kind arrives with the engine call that queues it.</summary>
internal enum AudioCommandKind
{
    /// <summary>No command (value 0): a zeroed slot is never taken for a command.</summary>
    None = 0,

    /// <summary>
    /// Starts the voice at the command's frame: what it plays is the <see cref="VoiceSource"/> the source word names, and how
    /// is in the volume, pitch, pan, fade (a fade-in) and paused words.
    /// </summary>
    Play = 1,

    /// <summary>
    /// Fades the voice out over the fade word's seconds, from the command's frame, then finishes it for the reason word's
    /// reason.
    /// </summary>
    Stop = 2,

    /// <summary>Pauses or resumes the voice: the paused word.</summary>
    SetPaused = 3,

    /// <summary>Sets the voice's volume: the volume word.</summary>
    SetVolume = 4,

    /// <summary>Sets the voice's pitch: the pitch word.</summary>
    SetPitch = 5,

    /// <summary>Sets the voice's pan: the pan word.</summary>
    SetPan = 6,

    /// <summary>Gives the effect in a bus's slot other settings of its kind: the settings, effect kind, bus and slot words.</summary>
    ConfigureEffect = 7,

    /// <summary>
    /// Exchanges what is in a bus's slot with what is in a place of the <see cref="EffectTable"/>: the effect, bus and slot
    /// words.
    /// </summary>
    ReplaceEffect = 8,

    /// <summary>Exchanges all buses with those in a place of the <see cref="EffectTable"/>: the effect word.</summary>
    ReplaceGraph = 9,
}
