using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// What the owner thread notes of the voice in a slot of the <see cref="VoiceTable"/>. The audio side never reads it: what a
/// voice plays is in its <see cref="VoiceSource"/>.
/// </summary>
internal struct VoiceEntry
{
    /// <summary>The voice that has the slot, or had it last.</summary>
    internal Handle Voice;

    /// <summary>Whether a voice has the slot: from its play until the owner thread has seen that it finished, or it was stolen.</summary>
    internal bool IsLive;

    /// <summary>
    /// The clip, whose disposal stops the voice; <see langword="null"/> for a stream, and while no voice has the slot. The
    /// reference on it belongs to the voice's <see cref="VoiceSource"/>.
    /// </summary>
    internal AudioClip? Clip;

    /// <summary>How strongly the voice holds its slot against a new one: <see cref="AudioPlayOptions.Priority"/>.</summary>
    internal byte Priority;

    /// <summary>The number of voices the table had issued before this one, so the lower of two was played first.</summary>
    internal long Order;

    /// <summary>Whether the stop of a disposed clip's voice was queued.</summary>
    internal bool IsDisposalQueued;

    /// <summary>
    /// Why the voice finished, from the update that saw it finish until a new voice takes the slot; otherwise
    /// <see cref="AudioFinishReason.None"/>.
    /// </summary>
    internal AudioFinishReason FinishReason;
}
