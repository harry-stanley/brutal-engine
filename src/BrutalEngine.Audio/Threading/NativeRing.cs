using System;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Threading;

/// <summary>
/// A bounded single-producer single-consumer ring of unmanaged entries in native memory (docs/design/audio.md
/// section 4): the command ring (owner to audio thread) and the audio-event ring (audio to owner thread).
/// </summary>
/// <typeparam name="T">The entry type, copied in and out by value.</typeparam>
/// <remarks>
/// <para>
/// The producer stages entries with <see cref="TryWrite"/>, then makes every staged entry visible at once with
/// <see cref="Publish"/>, one release write of the write index. The consumer reads published entries in write order
/// with <see cref="TryRead"/>, each once, and frees each slot with a release write of the read index. A staged entry
/// holds its slot, so a full ring refuses writes until the consumer reads; the producer decides what happens to an
/// entry that doesn't fit: the command ring keeps it staged for a later retry, the event ring drops it and counts the
/// drop with <see cref="RecordDrop"/>.
/// </para>
/// <para>
/// Threading: exactly one producer thread calls <see cref="TryWrite"/>, <see cref="Publish"/>, <see cref="RecordDrop"/>
/// and <see cref="FreeSlots"/>, and exactly one consumer thread calls <see cref="TryRead"/>; <see cref="Count"/> is exact
/// on either of them, and <see cref="Capacity"/> and <see cref="DroppedCount"/> may be read on any thread. The owner
/// creates and disposes the ring while neither side uses it.
/// </para>
/// <para>
/// Memory: one block of <see cref="Capacity"/> entries, 64-byte aligned, from the allocator passed to the constructor
/// and freed by <see cref="Dispose"/>. No member but the constructor allocates, managed or native, except a member
/// that throws (its exception).
/// </para>
/// </remarks>
internal sealed unsafe class NativeRing<T> : IDisposable
    where T : unmanaged
{
    private const int SlotAlignment = 64;

    private readonly int _capacity;
    private readonly long _mask;
    private readonly INativeAllocator _allocator;
    private T* _slots;
    private RingCursors _cursors;

    /// <summary>Creates an empty ring.</summary>
    /// <param name="capacity">The number of slots: a power of two from 2 to 65,536.</param>
    /// <param name="allocator">Where the slot block comes from; it must outlive the ring.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is not such a power of two (checked first).</exception>
    /// <exception cref="ArgumentNullException"><paramref name="allocator"/> is <see langword="null"/>.</exception>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    public NativeRing(int capacity, INativeAllocator allocator)
    {
        RingCursors.ThrowIfCapacityInvalid(capacity);
        ArgumentNullException.ThrowIfNull(allocator);
        _capacity = capacity;
        _mask = capacity - 1;
        _allocator = allocator;
        // Sound: Allocate returns a block of capacity * sizeof(T) bytes, never null, aligned to 64 bytes (more than any
        // unmanaged T needs), so it holds exactly capacity entries.
        _slots = (T*)allocator.Allocate((nuint)capacity * (nuint)sizeof(T), SlotAlignment);
    }

    /// <summary>Gets the number of slots.</summary>
    /// <value>A power of two from 2 to 65,536.</value>
    public int Capacity => _capacity;

    /// <summary>Gets the published entries the consumer hasn't read, read with acquire semantics.</summary>
    /// <value>From 0 to <see cref="Capacity"/>; exact on the producer or the consumer thread.</value>
    public int Count => _cursors.Count();

    /// <summary>Gets the writes that still fit: staged and unread entries hold their slots. Producer thread only.</summary>
    /// <value>From 0 to <see cref="Capacity"/>.</value>
    public int FreeSlots => _cursors.FreeSlots(_capacity);

    /// <summary>Gets the drops the producer recorded with <see cref="RecordDrop"/>, read with acquire semantics.</summary>
    /// <value>The count; it only grows.</value>
    public long DroppedCount => _cursors.DroppedCount;

    /// <summary>Stages a copy of <paramref name="entry"/>; the consumer sees it after the next <see cref="Publish"/>. Producer thread only.</summary>
    /// <param name="entry">The entry to copy into the next slot.</param>
    /// <returns><see langword="false"/> when the ring is full; nothing changes then.</returns>
    /// <exception cref="ObjectDisposedException">The ring was disposed.</exception>
    public bool TryWrite(in T entry)
    {
        ThrowIfDisposed();
        if (!_cursors.TryBeginWrite(_capacity, out long position))
        {
            return false;
        }

        // Sound: the mask keeps the index inside the block's _capacity slots, and the slot is free: the consumer
        // released it (its read index passed it) before TryBeginWrite saw room, and won't read it before Publish.
        _slots[position & _mask] = entry;
        _cursors.EndWrite();
        return true;
    }

    /// <summary>Makes every staged entry visible to the consumer with one release write. Producer thread only.</summary>
    /// <exception cref="ObjectDisposedException">The ring was disposed.</exception>
    public void Publish()
    {
        ThrowIfDisposed();
        _cursors.Publish();
    }

    /// <summary>Copies out the oldest published entry and frees its slot. Consumer thread only.</summary>
    /// <param name="entry">The entry, when one was read; otherwise <see langword="default"/>.</param>
    /// <returns><see langword="false"/> when no published entry is unread; nothing changes then.</returns>
    /// <exception cref="ObjectDisposedException">The ring was disposed.</exception>
    public bool TryRead(out T entry)
    {
        ThrowIfDisposed();
        if (!_cursors.TryBeginRead(out long position))
        {
            entry = default;
            return false;
        }

        // Sound: the mask keeps the index inside the block, and the producer stored this slot before the release
        // write that published it (acquired by TryBeginRead); it won't reuse the slot before EndRead releases it.
        entry = _slots[position & _mask];
        _cursors.EndRead();
        return true;
    }

    /// <summary>Counts one entry the producer dropped because the ring was full. Producer thread only.</summary>
    /// <exception cref="ObjectDisposedException">The ring was disposed.</exception>
    public void RecordDrop()
    {
        ThrowIfDisposed();
        _cursors.RecordDrop();
    }

    /// <summary>Frees the slot block once; later calls do nothing. Call it when neither thread uses the ring.</summary>
    public void Dispose()
    {
        if (_slots == null)
        {
            return;
        }

        // Sound: _slots came from this allocator and is nulled right after, so the block is freed exactly once.
        _allocator.Free(_slots);
        _slots = null;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_slots == null, this);
}
