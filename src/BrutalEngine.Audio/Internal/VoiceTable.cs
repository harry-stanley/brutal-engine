using System.Diagnostics;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The engine's voices as the owner thread sees them: the handles of a fixed number of slots, and for each slot what its
/// voice plays (the object table of docs/design/audio.md section 4).
/// </summary>
/// <remarks>
/// A live voice holds one reference on its clip, which this table releases. Owner thread only. Only the constructor
/// allocates.
/// </remarks>
internal sealed class VoiceTable
{
    private readonly HandleAllocator _handles;
    private readonly VoiceEntry[] _entries;

    /// <summary>Creates a table with no live voice.</summary>
    /// <param name="slots">The number of voices that can be live at once, at least 1.</param>
    internal VoiceTable(int slots)
    {
        _handles = new HandleAllocator(slots, slots);
        _entries = new VoiceEntry[slots];
    }

    /// <summary>Gets the number of voices that can be live at once.</summary>
    internal int Slots => _handles.MaxSlots;

    /// <summary>Gets the number of live voices.</summary>
    internal int LiveCount => _handles.Count;

    /// <summary>Gets whether <see cref="Add"/> can add a voice: some slot is neither live nor retired.</summary>
    internal bool HasFreeSlot => _handles.Count + _handles.RetiredCount < _handles.MaxSlots;

    /// <summary>Gets the entry of the slot <paramref name="voice"/> names, whether or not the voice is still live.</summary>
    /// <param name="voice">A voice this table issued.</param>
    internal ref readonly VoiceEntry this[Handle voice] => ref _entries[voice.Index];

    /// <summary>Makes a voice live. Never throws while <see cref="HasFreeSlot"/> is true.</summary>
    /// <param name="entry">What it plays. The caller has taken the voice's reference on the clip; the table releases it.</param>
    /// <returns>The voice's handle.</returns>
    internal Handle Add(in VoiceEntry entry)
    {
        Debug.Assert(HasFreeSlot, "The caller checks HasFreeSlot before it takes the clip's reference.");
        Handle voice = _handles.Allocate();
        _entries[voice.Index] = entry;
        return voice;
    }

    /// <summary>Releases every live voice's reference on its clip. The table isn't used after it.</summary>
    internal void ReleaseClips()
    {
        for (int slot = 0; slot < _entries.Length; slot++)
        {
            ReleaseClip(ref _entries[slot]);
        }
    }

    // Forgets the clip before releasing it, so no failure releases one voice's reference twice.
    private static void ReleaseClip(ref VoiceEntry entry)
    {
        AudioClip? clip = entry.Clip;
        entry.Clip = null;
        clip?.ReleaseVoiceReference();
    }
}
