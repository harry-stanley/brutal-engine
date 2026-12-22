using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// One entry of the owner thread's object table: the source of the voice in a slot, which the voice's 64-byte commands
/// can't carry (docs/design/audio.md section 4, "Command queue").
/// </summary>
/// <remarks>
/// The slot's index is the table index. The owner thread writes the entry before it queues the voice's play command, so
/// the release write that publishes the command publishes the entry with it. The audio side reads the entry from then
/// until it reports the voice finished, and never after: the owner thread writes the next voice's entry over it.
/// </remarks>
internal struct VoiceEntry
{
    /// <summary>The voice that has the slot, or had it last.</summary>
    internal Handle Voice;

    /// <summary>The clip, on which the voice holds a reference; <see langword="null"/> while no voice has the slot.</summary>
    internal AudioClip? Clip;

    /// <summary>The frame of the clip the first pass starts from; less than the clip's frame count.</summary>
    internal long StartFrame;

    /// <summary>The frame of the clip a repeat starts from, already resolved: never -1, and less than the frame count.</summary>
    internal long LoopStartFrame;

    /// <summary>How many times the clip repeats after its first pass; -1 for until stopped.</summary>
    internal int Loops;

    /// <summary>Whether the stop of a disposed clip's voice was queued. Owner thread only.</summary>
    internal bool IsDisposalQueued;

    /// <summary>
    /// Why the voice finished, from the update that saw it finish until a new voice takes the slot; otherwise
    /// <see cref="AudioFinishReason.None"/>. Owner thread only.
    /// </summary>
    internal AudioFinishReason FinishReason;
}
