using System;
using System.Diagnostics;
using System.Threading;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The engine's voices as the owner thread sees them: the handles of a fixed number of slots, and for each slot what the
/// owner thread notes of its voice, its completion word and the frame its voice finished at (docs/design/audio.md section 4).
/// </summary>
/// <remarks>
/// <para>
/// Owner thread only, except <see cref="Report"/>. Only the constructor allocates.
/// </para>
/// <para>
/// A completion word is 64 bits: the voice's generation in the high 32, the finish reason in bits 8 to 15 and the state in
/// bits 0 to 7. Only the audio side writes it, whole, so a report can't be lost or read by halves. The word outlives its
/// voice: until the audio side first reports the next voice of the slot, the generation tells that the word isn't that
/// voice's.
/// </para>
/// <para>
/// The word has no room for the frame, which has a 64-bit value of its own. The audio side writes it before the word, whose
/// release write publishes both.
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
    private long* _frames;
    private long _issued;

    /// <summary>Creates a table with no live voice.</summary>
    /// <param name="slots">The number of voices that can be live at once, at least 1.</param>
    /// <param name="allocator">Where the completion words and the frames come from; it must outlive the table.</param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal VoiceTable(int slots, INativeAllocator allocator)
    {
        _allocator = allocator;
        _handles = new HandleAllocator(slots, slots);
        _entries = new VoiceEntry[slots];

        // Sound: the block holds exactly slots words and behind them as many frames, all of 8 bytes and the first one 64-byte
        // aligned (more than either needs). Clear sets them all: generation 0 is no voice's.
        _words = (ulong*)allocator.Allocate((nuint)slots * (sizeof(ulong) + sizeof(long)), BlockAlignment);
        _frames = (long*)(_words + slots);
        new Span<ulong>(_words, 2 * slots).Clear();
    }

    /// <summary>Gets the number of voices that can be live at once.</summary>
    internal int Slots => _handles.MaxSlots;

    /// <summary>Gets the number of live voices: those whose slot isn't free again yet.</summary>
    internal int LiveCount => _handles.Count;

    /// <summary>Gets whether <see cref="Add"/> can add a voice: some slot is neither live nor retired.</summary>
    internal bool HasFreeSlot => _handles.Count + _handles.RetiredCount < _handles.MaxSlots;

    /// <summary>Gets the number of voices that lost their slot to a new one.</summary>
    internal long StolenCount { get; private set; }

    /// <summary>Gets the number of voices that never got a slot.</summary>
    internal long RejectedCount { get; private set; }

    /// <summary>Gets the entry of the slot <paramref name="voice"/> names, whether or not the voice is still live.</summary>
    /// <param name="voice">A voice this table issued.</param>
    internal ref readonly VoiceEntry this[Handle voice] => ref _entries[voice.Index];

    /// <summary>Makes a voice live. Never throws while <see cref="HasFreeSlot"/> is true.</summary>
    /// <param name="entry">What to note of it; the table fills in the voice and its order.</param>
    /// <returns>The voice's handle.</returns>
    internal Handle Add(in VoiceEntry entry)
    {
        Debug.Assert(HasFreeSlot, "The caller checks HasFreeSlot first.");
        Handle voice = _handles.Allocate();
        _entries[voice.Index] = entry;
        _entries[voice.Index].IsLive = true;
        _entries[voice.Index].Voice = voice;
        _entries[voice.Index].Order = _issued++;
        return voice;
    }

    /// <summary>
    /// Finds the live voice that gives way to a new one: that of the lowest priority, the one played first among equals.
    /// </summary>
    /// <param name="priority">The new voice's priority, which the other's must not be above.</param>
    /// <returns>The voice; the null handle when every voice's priority is higher.</returns>
    internal Handle FindCandidate(byte priority)
    {
        Handle candidate = default;
        long order = long.MaxValue;
        foreach (ref readonly VoiceEntry entry in _entries.AsSpan())
        {
            // A voice of its slot's last generation keeps the slot, which has no handle left.
            if (!entry.IsLive || entry.Voice.Generation == uint.MaxValue)
            {
                continue;
            }

            if (entry.Priority < priority || (entry.Priority == priority && entry.Order < order))
            {
                (candidate, priority, order) = (entry.Voice, entry.Priority, entry.Order);
            }
        }

        return candidate;
    }

    /// <summary>
    /// Gives a live voice's slot to a new one, when no slot is free. The stolen voice reads finished from now on, whatever
    /// the audio side still does with it, and only the new one's reports count.
    /// </summary>
    /// <param name="stolen">The voice from <see cref="FindCandidate"/>.</param>
    /// <param name="entry">What to note of the new voice, as in <see cref="Add"/>.</param>
    /// <returns>The new voice's handle.</returns>
    internal Handle Steal(Handle stolen, in VoiceEntry entry)
    {
        _handles.Free(stolen);
        StolenCount++;
        return Add(in entry);
    }

    /// <summary>Makes a handle for a voice that never gets a slot.</summary>
    /// <returns>
    /// A handle of a slot past the last one, which no voice can have: it reads finished for good. Each has another
    /// generation.
    /// </returns>
    internal Handle Reject() => new((uint)Slots, (uint)(RejectedCount++ % uint.MaxValue) + 1);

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
    /// Ends every live voice the audio side has reported finished: notes the reason, frees the handle and adds the event. The
    /// reference on the clip, and a stream's ring, go with <see cref="SourceTable.CollectDone"/>. Also adds an event for each
    /// underrun and failure of a live voice's stream, before the end of the voice.
    /// </summary>
    /// <param name="events">Where the events go, those of finished voices in the order of the slots.</param>
    /// <param name="underruns">What the audio side reports besides; the calling thread is its consumer.</param>
    /// <param name="failures">What the stream worker reports; the calling thread is its consumer.</param>
    /// <param name="now">The time that a failure's event gets.</param>
    internal void CollectFinished(
        EventList events, NativeRing<AudioEventEntry> underruns, ManagedRing<StreamEventEntry> failures, AudioTime now)
    {
        foreach (ref VoiceEntry entry in _entries.AsSpan())
        {
            if (!entry.IsLive)
            {
                continue;
            }

            ulong word = ReadWord(entry.Voice);
            if (IsReportOn(entry.Voice, word) && StateOf(word) == AudioVoiceState.Finished)
            {
                // The audio side reports an underrun before the end of its voice, and the worker a failure before the audio side
                // can see it, so those of a finished voice are there by now, and its handle isn't free yet.
                CollectOthers(events, underruns, failures, now);

                // Sound: as for the word, whose read came first. The audio side writes the frame again only for the slot's next
                // voice.
                AudioTime time = new(_frames[entry.Voice.Index]);
                entry.FinishReason = (AudioFinishReason)(byte)(word >> ReasonShift);
                entry.Clip = null;
                entry.IsLive = false;
                _handles.Free(entry.Voice);
                AudioEvent finished = new(AudioEventKind.VoiceFinished, new AudioVoice(entry.Voice), entry.FinishReason, time, null);
                events.Add(in finished);
            }
        }

        CollectOthers(events, underruns, failures, now);
    }

    /// <summary>
    /// Writes a voice's completion word with one release write, so the owner thread that reads it also sees everything the
    /// audio side did before, the frame included. Audio side only.
    /// </summary>
    /// <param name="voice">A voice whose play command the audio side has taken, and hasn't reported finished.</param>
    /// <param name="state">The voice's state.</param>
    /// <param name="reason">Why it finished; <see cref="AudioFinishReason.None"/> with any other state.</param>
    /// <param name="frame">The first frame without it, when it has finished; not read with any other state.</param>
    internal void Report(Handle voice, AudioVoiceState state, AudioFinishReason reason, long frame = 0)
    {
        // Sound: this table issued the voice, so its index is below the number of words and of frames; an aligned 64-bit write
        // is whole.
        _frames[voice.Index] = frame;
        Volatile.Write(
            ref _words[voice.Index], ((ulong)voice.Generation << GenerationShift) | ((ulong)reason << ReasonShift) | (ulong)state);
    }

    /// <summary>
    /// Frees the words and frames and forgets the voices, whose clips the table would keep reachable otherwise. Call it once
    /// the audio side has stopped; the table isn't used after it.
    /// </summary>
    public void Dispose()
    {
        Array.Clear(_entries);

        // Sound: the block came from this allocator; Free ignores the null left by an earlier Dispose.
        _allocator.Free(_words);
        _words = null;
        _frames = null;
    }

    // A voice can be stolen behind its underrun, and stopped or stolen while the worker is in the read that fails. No event tells
    // of one that is gone.
    private void CollectOthers(
        EventList events, NativeRing<AudioEventEntry> underruns, ManagedRing<StreamEventEntry> failures, AudioTime now)
    {
        while (underruns.TryRead(out AudioEventEntry entry))
        {
            if (_handles.IsValid(entry.Voice))
            {
                AudioEvent underrun = new(
                    (AudioEventKind)entry.Kind, new AudioVoice(entry.Voice), AudioFinishReason.None, new AudioTime(entry.Frame), null);
                events.Add(in underrun);
            }
        }

        while (failures.TryRead(out StreamEventEntry failure))
        {
            if (_handles.IsValid(failure.Voice.Value))
            {
                AudioEvent failed = new(AudioEventKind.StreamFailed, failure.Voice, AudioFinishReason.None, now, failure.Error);
                events.Add(in failed);
            }
        }
    }

    private static bool IsReportOn(Handle voice, ulong word) => (uint)(word >> GenerationShift) == voice.Generation;

    private static AudioVoiceState StateOf(ulong word) => (AudioVoiceState)(byte)word;

    // Sound: this table issued the voice, so its index is below the number of words.
    private ulong ReadWord(Handle voice) => Volatile.Read(ref _words[voice.Index]);
}
