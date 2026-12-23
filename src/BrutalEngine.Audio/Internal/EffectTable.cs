using System;
using System.Diagnostics;
using System.Threading;
using BrutalEngine.Audio.Mixing;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The effects on their way into the buses' slots and out of them, and the graphs of buses on their way into the mixer and out
/// of it: one place per change the owner thread doesn't know to be carried out (docs/design/audio.md section 4, "Command queue" and "Retired objects").
/// </summary>
/// <remarks>
/// <para>
/// The owner thread puts a new effect in a place, or nothing to clear a slot, and the command carries the place. The mixer
/// exchanges it with what is in the slot, so the replaced effect is then in the place, and the owner thread disposes it: never
/// the audio thread. A graph changes hands in the same way, with the effects in it. An effect is in one place or one slot at
/// any time.
/// </para>
/// <para>
/// The changes are numbered in the order they are queued, which is the order the mixer carries them out in, and a change's
/// place follows from its number. So the number of the last one done tells the owner thread which places it can read.
/// </para>
/// <para>
/// Owner thread only, except the indexer and <see cref="Finish"/>. Only the constructor allocates.
/// </para>
/// </remarks>
internal sealed class EffectTable : IDisposable
{
    /// <summary>The most changes that can wait for the mixer.</summary>
    internal const int Places = 512;

    // A place has an effect, a graph, or nothing when it clears a slot.
    private readonly BusEffect?[] _effects = new BusEffect?[Places];
    private readonly BusGraph?[] _graphs = new BusGraph?[Places];

    // Each is the number of a change, counted from 1: the last one added, the last one whose place is free again, and the
    // last one the mixer has done.
    private long _added;
    private long _collected;
    private long _done;

    /// <summary>Gets whether <see cref="Add"/> has a place left.</summary>
    internal bool HasFreePlace => _added - _collected < Places;

    /// <summary>
    /// Gets what is in a place, for the mixer to exchange. The audio side touches a place only after it has taken the command
    /// that names it, and not after <see cref="Finish"/>.
    /// </summary>
    /// <param name="place">The place the command carries.</param>
    internal ref BusEffect? this[int place] => ref _effects[place];

    /// <summary>The same for a place that has a graph.</summary>
    /// <param name="place">The place the command carries.</param>
    internal ref BusGraph? GraphAt(int place) => ref _graphs[place];

    /// <summary>Takes a place. Never throws while <see cref="HasFreePlace"/> is true.</summary>
    /// <param name="effect">The configured effect, which the table owns from here on; <see langword="null"/> clears the slot.</param>
    /// <returns>The place, for the command. Its command is queued before the next change is added.</returns>
    internal int Add(BusEffect? effect)
    {
        int place = Take();
        _effects[place] = effect;
        return place;
    }

    /// <summary>The same for a whole graph.</summary>
    /// <param name="graph">The graph, which the table owns from here on.</param>
    /// <returns>The place, for the command.</returns>
    internal int AddGraph(BusGraph graph)
    {
        int place = Take();
        _graphs[place] = graph;
        return place;
    }

    /// <summary>
    /// Marks the next change done with one release write, so the owner thread that reads its number sees what was replaced in
    /// its place. Audio side only.
    /// </summary>
    /// <param name="place">The place of the change.</param>
    internal void Finish(int place)
    {
        Debug.Assert(place == _done % Places, "The mixer carries the changes out in the order they were queued.");
        Volatile.Write(ref _done, _done + 1);
    }

    /// <summary>Disposes what every change that is done has replaced, and frees its place.</summary>
    internal void CollectDone()
    {
        long done = Volatile.Read(ref _done);
        while (_collected < done)
        {
            Dispose((int)(_collected++ % Places));
        }
    }

    /// <summary>
    /// Disposes what is in every place, replaced or never taken. Call it once the audio side has stopped; the table isn't
    /// used after it. Later calls do nothing.
    /// </summary>
    public void Dispose()
    {
        for (int place = 0; place < Places; place++)
        {
            Dispose(place);
        }
    }

    private int Take()
    {
        Debug.Assert(HasFreePlace, "The caller checks HasFreePlace before it makes what goes in.");
        return (int)(_added++ % Places);
    }

    // Clears the place first, so that no failure disposes anything twice.
    private void Dispose(int place)
    {
        (BusEffect? effect, BusGraph? graph) = (_effects[place], _graphs[place]);
        (_effects[place], _graphs[place]) = (null, null);
        effect?.Dispose();
        graph?.Dispose();
    }
}
