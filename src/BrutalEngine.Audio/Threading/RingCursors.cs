using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace BrutalEngine.Audio.Threading;

/// <summary>
/// The indices and drop counter of one single-producer single-consumer ring (docs/design/audio.md section 4): the
/// part of <see cref="NativeRing{T}"/> that the two threads share.
/// </summary>
/// <remarks>
/// <para>
/// Positions are free-running <see langword="long"/>s; a ring masks them by its capacity minus one to find a slot, so
/// they never wrap in practice (2^63 entries). The producer stages entries at <c>_staged</c>, which only it reads, and
/// makes them visible with one release write of <c>_write</c>; the consumer reads up to <c>_write</c> and frees each
/// slot with a release write of <c>_read</c>. The producer's fields and the consumer's field sit 64 bytes apart, with
/// 64 bytes of padding before the first and after the last, so the two threads never write the same cache line.
/// </para>
/// <para>
/// Held as a mutable field of its ring and called through that field, never copied. Each member names the thread that
/// may call it. Allocates nothing.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Explicit, Size = 3 * CacheLine)]
internal struct RingCursors
{
    /// <summary>The smallest capacity a ring accepts.</summary>
    internal const int MinCapacity = 2;

    /// <summary>The largest capacity a ring accepts.</summary>
    internal const int MaxCapacity = 65_536;

    private const int CacheLine = 64;

    // The producer's cache line: the published write index, the next staged position and the drop counter.
    [FieldOffset(CacheLine)]
    private long _write;

    [FieldOffset(CacheLine + 8)]
    private long _staged;

    [FieldOffset(CacheLine + 16)]
    private long _dropped;

    // The consumer's cache line: the read index.
    [FieldOffset(2 * CacheLine)]
    private long _read;

    /// <summary>Checks a ring capacity: a power of two from <see cref="MinCapacity"/> to <see cref="MaxCapacity"/>.</summary>
    /// <param name="capacity">The capacity to check.</param>
    /// <exception cref="ArgumentOutOfRangeException">The capacity is not such a power of two.</exception>
    internal static void ThrowIfCapacityInvalid(int capacity)
    {
        if (capacity < MinCapacity || capacity > MaxCapacity || !BitOperations.IsPow2(capacity))
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "The ring capacity must be a power of two from 2 to 65,536.");
        }
    }

    /// <summary>Gets the number of drops the producer recorded, read with acquire semantics. Any thread.</summary>
    /// <value>The count; it only grows.</value>
    internal long DroppedCount => Volatile.Read(ref _dropped);

    /// <summary>Returns the published entries not yet read. Exact on the producer or the consumer thread.</summary>
    /// <returns>A count from 0 to the capacity.</returns>
    internal int Count()
    {
        // The read index first: it never passes the write index, so the difference can't be negative.
        long read = Volatile.Read(ref _read);
        return (int)(Volatile.Read(ref _write) - read);
    }

    /// <summary>Returns the slots a write can still take: staged and unread entries hold theirs. Producer only.</summary>
    /// <param name="capacity">The ring's capacity.</param>
    /// <returns>A count from 0 to <paramref name="capacity"/>.</returns>
    internal int FreeSlots(int capacity) => capacity - (int)(_staged - Volatile.Read(ref _read));

    /// <summary>Finds the position of the next staged entry when the ring has room. Producer only.</summary>
    /// <param name="capacity">The ring's capacity.</param>
    /// <param name="position">The position to store the entry at, when the ring has room; otherwise 0.</param>
    /// <returns><see langword="true"/> when the ring has a free slot; nothing changes either way.</returns>
    internal bool TryBeginWrite(int capacity, out long position)
    {
        position = _staged;
        if (position - Volatile.Read(ref _read) < capacity)
        {
            return true;
        }

        position = 0;
        return false;
    }

    /// <summary>Stages the entry stored at the position <see cref="TryBeginWrite"/> returned. Producer only.</summary>
    internal void EndWrite() => _staged++;

    /// <summary>Makes every staged entry visible with one release write of the write index. Producer only.</summary>
    internal void Publish() => Volatile.Write(ref _write, _staged);

    /// <summary>Records one dropped entry. Producer only; the consumer reads it with <see cref="DroppedCount"/>.</summary>
    internal void RecordDrop() => Volatile.Write(ref _dropped, _dropped + 1);

    /// <summary>Finds the position of the oldest published entry. Consumer only.</summary>
    /// <param name="position">The position to copy the entry from, when one is published; otherwise 0.</param>
    /// <returns><see langword="true"/> when a published entry is unread; nothing changes either way.</returns>
    internal bool TryBeginRead(out long position)
    {
        position = _read;
        if (position != Volatile.Read(ref _write))
        {
            return true;
        }

        position = 0;
        return false;
    }

    /// <summary>Frees the slot <see cref="TryBeginRead"/> returned, after its entry was copied. Consumer only.</summary>
    internal void EndRead() => Volatile.Write(ref _read, _read + 1);
}
