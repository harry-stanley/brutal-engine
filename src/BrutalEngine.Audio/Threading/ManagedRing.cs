using System;
using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Audio.Threading;

/// <summary>
/// A bounded single-producer single-consumer ring over a managed array (docs/design/audio.md section 4): the
/// worker-to-owner ring, whose entries hold a reference (an <c>EngineError</c>).
/// </summary>
/// <typeparam name="T">The entry type, copied in and out by value.</typeparam>
/// <remarks>
/// <para>
/// The same contract as <see cref="NativeRing{T}"/>: <see cref="TryWrite"/> stages, <see cref="Publish"/> makes every
/// staged entry visible with one release write, <see cref="TryRead"/> reads published entries once each in write
/// order, and a full ring refuses writes until the consumer reads. <see cref="TryRead"/> clears the slot it read, so
/// the ring keeps no reference to an entry the consumer has taken.
/// </para>
/// <para>
/// Threading: exactly one producer thread calls <see cref="TryWrite"/>, <see cref="Publish"/>, <see cref="RecordDrop"/>
/// and <see cref="FreeSlots"/>, and exactly one consumer thread calls <see cref="TryRead"/>; <see cref="Count"/> is exact
/// on either of them, and <see cref="Capacity"/> and <see cref="DroppedCount"/> may be read on any thread.
/// </para>
/// <para>
/// Memory: the slot array is allocated by the constructor; no other member allocates.
/// </para>
/// </remarks>
internal sealed class ManagedRing<T>
{
    private readonly T[] _slots;
    private readonly long _mask;
    private RingCursors _cursors;

    /// <summary>Creates an empty ring.</summary>
    /// <param name="capacity">The number of slots: a power of two from 2 to 65,536.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is not such a power of two.</exception>
    public ManagedRing(int capacity)
    {
        RingCursors.ThrowIfCapacityInvalid(capacity);
        _slots = new T[capacity];
        _mask = capacity - 1;
    }

    /// <summary>Gets the number of slots.</summary>
    /// <value>A power of two from 2 to 65,536.</value>
    public int Capacity => _slots.Length;

    /// <summary>Gets the published entries the consumer hasn't read, read with acquire semantics.</summary>
    /// <value>From 0 to <see cref="Capacity"/>; exact on the producer or the consumer thread.</value>
    public int Count => _cursors.Count();

    /// <summary>Gets the writes that still fit: staged and unread entries hold their slots. Producer thread only.</summary>
    /// <value>From 0 to <see cref="Capacity"/>.</value>
    public int FreeSlots => _cursors.FreeSlots(_slots.Length);

    /// <summary>Gets the drops the producer recorded with <see cref="RecordDrop"/>, read with acquire semantics.</summary>
    /// <value>The count; it only grows.</value>
    public long DroppedCount => _cursors.DroppedCount;

    /// <summary>Stages a copy of <paramref name="entry"/>; the consumer sees it after the next <see cref="Publish"/>. Producer thread only.</summary>
    /// <param name="entry">The entry to copy into the next slot.</param>
    /// <returns><see langword="false"/> when the ring is full; nothing changes then.</returns>
    public bool TryWrite(in T entry)
    {
        if (!_cursors.TryBeginWrite(_slots.Length, out long position))
        {
            return false;
        }

        _slots[position & _mask] = entry;
        _cursors.EndWrite();
        return true;
    }

    /// <summary>Makes every staged entry visible to the consumer with one release write. Producer thread only.</summary>
    public void Publish() => _cursors.Publish();

    /// <summary>Copies out the oldest published entry and clears and frees its slot. Consumer thread only.</summary>
    /// <param name="entry">The entry, when one was read; otherwise <see langword="default"/>.</param>
    /// <returns><see langword="false"/> when no published entry is unread; nothing changes then.</returns>
    public bool TryRead([MaybeNullWhen(false)] out T entry)
    {
        if (!_cursors.TryBeginRead(out long position))
        {
            entry = default;
            return false;
        }

        ref T slot = ref _slots[position & _mask];
        entry = slot;
        slot = default!;
        _cursors.EndRead();
        return true;
    }

    /// <summary>Counts one entry the producer dropped because the ring was full. Producer thread only.</summary>
    public void RecordDrop() => _cursors.RecordDrop();
}
