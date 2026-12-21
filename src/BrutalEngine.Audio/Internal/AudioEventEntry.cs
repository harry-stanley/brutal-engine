using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// One slot of the audio-event ring, which carries events from the audio thread to the owner thread
/// (docs/design/audio.md section 4, "Back to the game"): a kind, a voice, a frame and a bus index, with no managed
/// reference.
/// </summary>
/// <remarks>The kinds arrive with the events that use them. A value copied by the rings.</remarks>
internal struct AudioEventEntry
{
    /// <summary>What happened.</summary>
    internal int Kind;

    /// <summary>The bus the event concerns, as an index into the engine's bus table.</summary>
    internal int Bus;

    /// <summary>The voice the event concerns: its slot and generation.</summary>
    internal Handle Voice;

    /// <summary>The output frame the event happened at.</summary>
    internal long Frame;
}
