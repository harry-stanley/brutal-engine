using System;
using System.Diagnostics;
using System.Threading;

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
/// Owner thread only, except the indexer and <see cref="Finish"/>. Only the constructor allocates.
/// </para>
/// </remarks>
internal sealed class SourceTable : IDisposable
{
    private readonly VoiceSource[] _sources;

    // The free places, the next one to take last.
    private readonly int[] _free;
    private int _freeCount;

    /// <summary>Creates a table with every place free.</summary>
    /// <param name="places">The number of places, at least 1.</param>
    internal SourceTable(int places)
    {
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

    /// <summary>Takes a place. Never throws while <see cref="HasFreePlace"/> is true.</summary>
    /// <param name="source">What it holds. The caller has taken the reference on the clip; the table releases it.</param>
    /// <returns>The place, for the play command.</returns>
    internal int Add(in VoiceSource source)
    {
        Debug.Assert(HasFreePlace, "The caller checks HasFreePlace before it takes the clip's reference.");
        int place = _free[--_freeCount];
        _sources[place] = source;
        return place;
    }

    /// <summary>
    /// Marks a place done with one release write, so the owner thread that reads it frees the clip only behind the audio
    /// side's last read. Audio side only.
    /// </summary>
    /// <param name="place">The place of a play command the audio side has taken and hasn't marked done.</param>
    internal void Finish(int place) => Volatile.Write(ref _sources[place].IsDone, true);

    /// <summary>Releases the reference of every place that is marked done, and frees the place.</summary>
    internal void CollectDone()
    {
        for (int place = 0; place < _sources.Length; place++)
        {
            if (Volatile.Read(ref _sources[place].IsDone))
            {
                ReleaseClip(place);
                _free[_freeCount++] = place;
            }
        }
    }

    /// <summary>
    /// Releases the reference of every place, done or not. Call it once the audio side has stopped; the table isn't used
    /// after it. Later calls do nothing.
    /// </summary>
    public void Dispose()
    {
        for (int place = 0; place < _sources.Length; place++)
        {
            ReleaseClip(place);
        }
    }

    // Clears the place, its done word too, before it releases the clip, so no failure releases a reference twice.
    private void ReleaseClip(int place)
    {
        AudioClip? clip = _sources[place].Clip;
        _sources[place] = default;
        clip?.ReleaseVoiceReference();
    }
}
