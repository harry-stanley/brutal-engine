namespace BrutalEngine.Audio.Internal;

/// <summary>What an <see cref="AudioCommand"/> does. A kind arrives with the engine call that queues it.</summary>
internal enum AudioCommandKind
{
    /// <summary>No command (value 0): a zeroed slot is never taken for a command.</summary>
    None = 0,

    /// <summary>
    /// Starts the voice at the command's frame: what it plays is its slot's <see cref="VoiceEntry"/>, and how is in the
    /// volume, pitch, pan, fade (a fade-in) and paused words.
    /// </summary>
    Play = 1,
}
