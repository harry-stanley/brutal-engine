using System;
using System.Diagnostics;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The engine's voices as the owner thread sees them: the handles of a fixed number of slots, and for each slot what its
/// voice plays (the object table) and its completion word (docs/design/audio.md section 4).
/// </summary>
/// <remarks>
/// <para>
/// A live voice holds one reference on its clip, which this table releases. Owner thread only, except <see cref="Report"/>.
/// Only the constructor allocates.
/// </para>
/// <para>
/// A completion word is 64 bits: the voice's generation in the high 32, the finish reason in bits 8 to 15 and the state in
/// bits 0 to 7. Only the audio side writes it, whole, so a report can't be lost or read by halves. The word outlives its
/// voice: until the audio side first reports the next voice of the slot, the generation tells that the word isn't that
/// voice's.
/// </para>
/// </remarks>
internal sealed unsafe class VoiceTable : IDisposable
{
    private const nuint BlockAlignment = 64;
    private const int GenerationShift = 32;
    private const int ReasonShift = 8;

    private readonly INativeAllocator _allocator;
    private readonly HandleAllocator _handles;
    private readonly VoiceEntry[] _entries;
    private ulong* _words;

    /// <summary>Creates a table with no live voice.</summary>
    /// <param name="slots">The number of voices that can be live at once, at least 1.</param>
    /// <param name="allocator">Where the completion words come from; it must outlive the table.</param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal VoiceTable(int slots, INativeAllocator allocator)
    {
        _allocator = allocator;
        _handles = new HandleAllocator(slots, slots);
        _entries = new VoiceEntry[slots];

        // Sound: the block holds exactly slots words, 64-byte aligned (more than a word needs), and Clear sets them all:
        // generation 0 is no voice's.
        _words = (ulong*)allocator.Allocate((nuint)slots * sizeof(ulong), BlockAlignment);
        new Span<ulong>(_words, slots).Clear();
    }

    /// <summary>Gets the number of voices that can be live at once.</summary>
    internal int Slots => _handles.MaxSlots;

    /// <summary>Gets the number of live voices: those whose slot isn't free again yet.</summary>
    internal int LiveCount => _handles.Count;

    /// <summary>Gets whether <see cref="Add"/> can add a voice: some slot is neither live nor retired.</summary>
    internal bool HasFreeSlot => _handles.Count + _handles.RetiredCount < _handles.MaxSlots;

    /// <summary>Gets the entry of the slot <paramref name="voice"/> names, whether or not the voice is still live.</summary>
    /// <param name="voice">A voice this table issued.</param>
    internal ref readonly VoiceEntry this[Handle voice] => ref _entries[voice.Index];

    /// <summary>Makes a voice live. Never throws while <see cref="HasFreeSlot"/> is true.</summary>
    /// <param name="entry">
    /// What it plays; the table fills in the voice. The caller has taken the voice's reference on the clip; the table
    /// releases it.
    /// </param>
    /// <returns>The voice's handle.</returns>
    internal Handle Add(in VoiceEntry entry)
    {
        Debug.Assert(HasFreeSlot, "The caller checks HasFreeSlot before it takes the clip's reference.");
        Handle voice = _handles.Allocate();
        _entries[voice.Index] = entry;
        _entries[voice.Index].Voice = voice;
        return voice;
    }

    /// <summary>Gets a voice's state.</summary>
    /// <param name="voice">Any handle.</param>
    /// <returns>
    /// For a live voice, what the audio side last reported, or <see cref="AudioVoiceState.Pending"/> before its first
    /// report; <see cref="AudioVoiceState.None"/> for the null handle and <see cref="AudioVoiceState.Finished"/> for every
    /// other one.
    /// </returns>
    internal AudioVoiceState GetState(Handle voice)
    {
        if (!_handles.IsValid(voice))
        {
            return voice.IsNull ? AudioVoiceState.None : AudioVoiceState.Finished;
        }

        ulong word = ReadWord(voice);
        return IsReportOn(voice, word) ? StateOf(word) : AudioVoiceState.Pending;
    }

    /// <summary>Gets whether a voice is neither finished nor the null handle.</summary>
    /// <param name="voice">Any handle.</param>
    internal bool IsPlaying(Handle voice) => GetState(voice) is not (AudioVoiceState.None or AudioVoiceState.Finished);

    /// <summary>Queues one stop for each voice still in play whose clip was disposed.</summary>
    /// <param name="staging">Where the stops go.</param>
    /// <exception cref="OutOfMemoryException">
    /// The buffer was full and couldn't grow; the next call queues the stops that are missing.
    /// </exception>
    internal void StopDisposed(CommandStaging staging)
    {
        foreach (ref VoiceEntry entry in _entries.AsSpan())
        {
            if (entry.Clip is not { IsDisposed: true } || entry.IsDisposalQueued || !IsPlaying(entry.Voice))
            {
                continue;
            }

            AudioCommand stop = new() { Kind = AudioCommandKind.Stop, Voice = entry.Voice };
            stop.Parameters[AudioCommand.ReasonWord] = (uint)AudioFinishReason.ClipDisposed;
            staging.Stage(in stop);
            entry.IsDisposalQueued = true;
        }
    }

    /// <summary>
    /// Ends every live voice the audio side has reported finished: notes the reason, frees the handle and releases the
    /// reference on the clip.
    /// </summary>
    internal void CollectFinished()
    {
        foreach (ref VoiceEntry entry in _entries.AsSpan())
        {
            // Only a live voice has a clip.
            if (entry.Clip is null)
            {
                continue;
            }

            ulong word = ReadWord(entry.Voice);
            if (IsReportOn(entry.Voice, word) && StateOf(word) == AudioVoiceState.Finished)
            {
                entry.FinishReason = (AudioFinishReason)(byte)(word >> ReasonShift);
                _handles.Free(entry.Voice);
                ReleaseClip(ref entry);
            }
        }
    }

    /// <summary>
    /// Writes a voice's completion word with one release write, so the owner thread that reads it also sees everything the
    /// audio side did before. Audio side only.
    /// </summary>
    /// <param name="voice">A voice whose play command the audio side has taken, and hasn't reported finished.</param>
    /// <param name="state">The voice's state.</param>
    /// <param name="reason">Why it finished; <see cref="AudioFinishReason.None"/> with any other state.</param>
    internal void Report(Handle voice, AudioVoiceState state, AudioFinishReason reason)
    {
        // Sound: this table issued the voice, so its index is below the number of words; an aligned 64-bit write is whole.
        Volatile.Write(
            ref _words[voice.Index], ((ulong)voice.Generation << GenerationShift) | ((ulong)reason << ReasonShift) | (ulong)state);
    }

    /// <summary>
    /// Releases every live voice's reference on its clip, then frees the completion words. Call it once the audio side has
    /// stopped; the table isn't used after it.
    /// </summary>
    public void Dispose()
    {
        foreach (ref VoiceEntry entry in _entries.AsSpan())
        {
            ReleaseClip(ref entry);
        }

        // Sound: the block came from this allocator; Free ignores the null left by an earlier Dispose.
        _allocator.Free(_words);
        _words = null;
    }

    // Forgets the clip before releasing it, so no failure releases one voice's reference twice.
    private static void ReleaseClip(ref VoiceEntry entry)
    {
        AudioClip? clip = entry.Clip;
        entry.Clip = null;
        clip?.ReleaseVoiceReference();
    }

    private static bool IsReportOn(Handle voice, ulong word) => (uint)(word >> GenerationShift) == voice.Generation;

    private static AudioVoiceState StateOf(ulong word) => (AudioVoiceState)(byte)word;

    // Sound: this table issued the voice, so its index is below the number of words.
    private ulong ReadWord(Handle voice) => Volatile.Read(ref _words[voice.Index]);
}
