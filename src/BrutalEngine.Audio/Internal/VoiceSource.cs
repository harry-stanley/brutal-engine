using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// What a voice plays and on which bus, for as long as it lives: one place of the <see cref="SourceTable"/>. Its 64-byte play
/// command can't carry that.
/// </summary>
/// <remarks>
/// The owner thread writes a place before it queues the play command that names it, so the release write that publishes the
/// command publishes the place with it. From then on the owner thread leaves it alone until the audio side has marked it
/// done.
/// </remarks>
internal struct VoiceSource
{
    /// <summary>The voice that plays it. Its handle can be stale long before the audio side is done with the place.</summary>
    internal Handle Voice;

    /// <summary>The clip, on which the place holds a reference; <see langword="null"/> while the place is free.</summary>
    internal AudioClip? Clip;

    /// <summary>The frame of the clip the first pass starts from; less than the clip's frame count.</summary>
    internal long StartFrame;

    /// <summary>The frame of the clip a repeat starts from, already resolved: never -1, and less than the frame count.</summary>
    internal long LoopStartFrame;

    /// <summary>How many times the clip repeats after its first pass; -1 for until stopped.</summary>
    internal int Loops;

    /// <summary>The slot of the bus the voice feeds.</summary>
    internal int Bus;

    /// <summary>
    /// The done word: whether the audio side will never read the clip again. Only the audio side sets it, and only the owner
    /// thread clears it, with the whole place.
    /// </summary>
    internal bool IsDone;
}
