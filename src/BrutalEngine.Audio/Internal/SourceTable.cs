using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using BrutalEngine.Audio.Streaming;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The owner thread's object table: what the voices play, one place per play command the audio side isn't done with
/// (docs/design/audio.md section 4, "Command queue"). The command carries the index of its place.
/// </summary>
/// <remarks>
/// <para>
/// A place holds the voice's reference on its clip, so the samples stay for as long as the audio side can read them,
/// however soon the voice's handle and slot are free again. The audio side marks the place done, and the owner thread then
/// releases the reference, which can free the samples: never the audio thread.
/// </para>
/// <para>
/// A stream's place holds its ring and its slot at the <see cref="StreamWorker"/>. Two threads use the ring, so two have to be
/// done with it: behind the audio side's mark the worker disposes the source, and only then the ring is freed, and the place
/// and the slot are free.
/// </para>
/// <para>
/// Owner thread only, except the indexer and <see cref="Finish"/>. Only the constructor allocates.
/// </para>
/// </remarks>
internal sealed class SourceTable : IDisposable
{
    private readonly VoiceSource[] _sources;
    private readonly StreamWorker _streams;

    // The free places, the next one to take last.
    private readonly int[] _free;
    private int _freeCount;

    // A bit for each slot of the worker that a place has.
    private ulong _takenSlots;

    /// <summary>Creates a table with every place free.</summary>
    /// <param name="places">The number of places, at least 1.</param>
    /// <param name="streams">The worker that reads the streams, which has at most 64 slots; borrowed.</param>
    internal SourceTable(int places, StreamWorker streams)
    {
        _streams = streams;
        _sources = new VoiceSource[places];
        _free = new int[places];
        for (int place = places - 1; place >= 0; place--)
        {
            _free[_freeCount++] = place;
        }
    }

    /// <summary>Gets the number of places.</summary>
    internal int Places => _sources.Length;

    /// <summary>Gets whether <see cref="Add"/> has a place left.</summary>
    internal bool HasFreePlace => _freeCount > 0;

    /// <summary>
    /// Gets what a play command plays. The audio side reads a place only after it has taken the command that names it, and
    /// not after <see cref="Finish"/>.
    /// </summary>
    /// <param name="place">The place the command carries.</param>
    internal ref readonly VoiceSource this[int place] => ref _sources[place];

    /// <summary>Finds a slot of the worker that no place has.</summary>
    /// <returns>The slot, for <see cref="VoiceSource.StreamSlot"/>; -1 when there is none.</returns>
    internal int FindStreamSlot()
    {
        int slot = BitOperations.TrailingZeroCount(~_takenSlots);
        return slot < _streams.Slots ? slot : -1;
    }

    /// <summary>Takes a place. Never throws while <see cref="HasFreePlace"/> is true.</summary>
    /// <param name="source">
    /// What it holds. The caller has taken the reference on the clip, or made the ring; the table releases either.
    /// </param>
    /// <returns>The place, for the play command.</returns>
    internal int Add(in VoiceSource source)
    {
        Debug.Assert(HasFreePlace, "The caller checks HasFreePlace before it takes the clip's reference.");
        int place = _free[--_freeCount];
        _sources[place] = source;
        if (source.Ring is not null)
        {
            _takenSlots |= 1ul << source.StreamSlot;
        }

        return place;
    }

    /// <summary>
    /// Marks a place done with one release write, so the owner thread that reads it frees the clip or the ring only behind the
    /// audio side's last read. Audio side only.
    /// </summary>
    /// <param name="place">The place of a play command the audio side has taken and hasn't marked done.</param>
    internal void Finish(int place) => Volatile.Write(ref _sources[place].IsDone, true);

    /// <summary>
    /// Frees every place that is marked done, with its reference on the clip. A stream's source is let go of first, and its
    /// place is freed by the first call that finds it disposed.
    /// </summary>
    internal void CollectDone()
    {
        for (int place = 0; place < _sources.Length; place++)
        {
            if (Volatile.Read(ref _sources[place].IsDone) && (_sources[place].Ring is null || IsSourceGone(ref _sources[place])))
            {
                Clear(place);
                _free[_freeCount++] = place;
            }
        }
    }

    /// <summary>
    /// Releases the reference and frees the ring of every place, done or not. Call it once the audio side has stopped and the
    /// worker is disposed; the table isn't used after it. Later calls do nothing.
    /// </summary>
    public void Dispose()
    {
        for (int place = 0; place < _sources.Length; place++)
        {
            Clear(place);
        }
    }

    // Lets go of the source once, and then only looks.
    private bool IsSourceGone(ref VoiceSource source)
    {
        if (!source.IsLetGo)
        {
            source.IsLetGo = true;
            _streams.Release(source.StreamSlot);
        }

        return _streams.IsReleased(source.StreamSlot);
    }

    // Clears the place, its done word too, before it releases what it held, so no failure releases a reference twice.
    private void Clear(int place)
    {
        VoiceSource source = _sources[place];
        _sources[place] = default;
        source.Clip?.ReleaseVoiceReference();
        if (source.Ring is not null)
        {
            source.Ring.Dispose();
            _takenSlots &= ~(1ul << source.StreamSlot);
        }
    }
}
