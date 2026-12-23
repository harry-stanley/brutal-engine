using System;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The events the game reads, and those that wait for the end of the next update (docs/design/audio.md section 4, "Back to
/// the game").
/// </summary>
/// <remarks>
/// Two arrays of the same length, whose parts <see cref="Swap"/> exchanges: what is added is never seen before that. Owner
/// thread only. Only the constructor allocates.
/// </remarks>
internal sealed class EventList
{
    private AudioEvent[] _current;
    private AudioEvent[] _waiting;
    private int _currentCount;
    private int _waitingCount;

    /// <summary>Creates a list with no events.</summary>
    /// <param name="room">The number of events that fit between two swaps, at least 1.</param>
    internal EventList(int room)
    {
        _current = new AudioEvent[room];
        _waiting = new AudioEvent[room];
    }

    /// <summary>Gets the number of events that fit between two swaps.</summary>
    internal int Room => _waiting.Length;

    /// <summary>Gets the number of events that found no room.</summary>
    internal long DroppedCount { get; private set; }

    /// <summary>Gets the events the game reads. The span stays readable, and holds the same events until the next swap.</summary>
    internal ReadOnlySpan<AudioEvent> Current => _current.AsSpan(0, _currentCount);

    /// <summary>Adds an event behind the others that wait, or counts it as dropped when there is no room left.</summary>
    /// <param name="e">The event.</param>
    internal void Add(in AudioEvent e)
    {
        if (_waitingCount == _waiting.Length)
        {
            DroppedCount++;
            return;
        }

        _waiting[_waitingCount++] = e;
    }

    /// <summary>Takes away the events the game has read. Those that wait go on waiting.</summary>
    internal void ClearCurrent() => _currentCount = 0;

    /// <summary>Gives the game the events that waited, in the order they were added, and makes room for others.</summary>
    internal void Swap()
    {
        (_current, _waiting) = (_waiting, _current);
        (_currentCount, _waitingCount) = (_waitingCount, 0);
    }
}
