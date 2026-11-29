using System;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.World.Commands;

/// <summary>
/// A command buffer's record stream: one growable unmanaged block from the world's allocator, filled with 8-byte
/// aligned records (see <see cref="CommandRecord"/>) and emptied by <see cref="Reset"/> with its capacity kept
/// (docs/design/world.md, section 6, "Record format").
/// </summary>
/// <remarks>
/// <para>
/// <b>Writing.</b> A record is written in two steps: <see cref="Reserve"/> makes room at the end and returns its
/// address, and <see cref="Commit"/> adds it to <see cref="Length"/>. A writer whose next step fails between the two
/// leaves the stream as it was.
/// </para>
/// <para>
/// <b>Memory.</b> The block grows by doubling (at least to what a record needs) up to <see cref="MaxBytes"/>; growth
/// copies the committed bytes and frees the old block, and leaves the stream unchanged if the allocation fails.
/// Addresses from <see cref="Reserve"/> and <see cref="At"/> are valid until the next growth or <see cref="Dispose"/>.
/// No member allocates managed memory, except to throw. Not thread-safe: the buffer's owner thread is its only caller.
/// </para>
/// </remarks>
internal sealed unsafe class CommandStream : IDisposable
{
    /// <summary>The largest stream, in bytes: the largest multiple of 8 an <see cref="int"/> holds.</summary>
    public const int MaxBytes = int.MaxValue & ~(CommandRecord.Alignment - 1);

    // A 16-byte aligned block keeps every 8-byte aligned record aligned in memory too.
    private const nuint BlockAlignment = 16;

    private readonly INativeAllocator _allocator;
    private readonly int _maxBytes;
    private byte* _data;
    private int _length;
    private int _capacity;

    /// <summary>Creates an empty stream holding <paramref name="initialCapacity"/> bytes, rounded up to a multiple of 8.</summary>
    /// <param name="allocator">Source of the block. Not owned; must outlive the stream.</param>
    /// <param name="initialCapacity">From 1 to <paramref name="maxBytes"/>.</param>
    /// <param name="maxBytes">
    /// The most bytes the stream may hold, a multiple of 8 from 8 to <see cref="MaxBytes"/>; smaller than
    /// <see cref="MaxBytes"/> only in tests, so the full-stream path can be reached.
    /// </param>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the block.</exception>
    public CommandStream(INativeAllocator allocator, int initialCapacity, int maxBytes = MaxBytes)
    {
        _allocator = allocator;
        _maxBytes = maxBytes;
        _capacity = CommandRecord.Align(initialCapacity);
        _data = (byte*)allocator.Allocate((nuint)_capacity, BlockAlignment);
    }

    /// <summary>The committed bytes: the records written so far.</summary>
    public int Length => _length;

    /// <summary>The bytes the block holds. 0 once disposed.</summary>
    public int Capacity => _capacity;

    /// <summary>
    /// Makes room for <paramref name="bytes"/> more bytes at the end, growing the block if needed, and returns their
    /// address. Nothing is committed.
    /// </summary>
    /// <param name="bytes">A multiple of 8, at least 8.</param>
    /// <returns>The address of the first byte after the committed ones.</returns>
    /// <exception cref="InvalidOperationException">
    /// The stream would grow past its maximum (<see cref="MaxBytes"/>); the message says so. The stream is unchanged.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the grown block. The stream is unchanged.</exception>
    public byte* Reserve(int bytes)
    {
        long required = (long)_length + bytes;
        if (required > _capacity)
        {
            Grow(required);
        }

        // Sound: _length + bytes <= _capacity after the growth above, and the block holds _capacity bytes.
        return _data + _length;
    }

    /// <summary>Adds <paramref name="bytes"/> bytes, written after a <see cref="Reserve"/> of at least as many, to <see cref="Length"/>.</summary>
    /// <param name="bytes">The record's length.</param>
    public void Commit(int bytes) => _length += bytes;

    /// <summary>The address of the committed byte at <paramref name="offset"/>.</summary>
    /// <param name="offset">From 0 to <see cref="Length"/> - 1: the start of a record.</param>
    /// <returns>The address.</returns>
    public byte* At(int offset)
    {
        // Sound: the callers pass the offset of a committed record, below _length <= _capacity.
        return _data + offset;
    }

    /// <summary>Empties the stream; the block and its capacity are kept.</summary>
    public void Reset() => _length = 0;

    /// <summary>Frees the block. Idempotent.</summary>
    public void Dispose()
    {
        if (_data == null)
        {
            return;
        }

        _allocator.Free(_data);
        _data = null;
        _length = 0;
        _capacity = 0;
    }

    private void Grow(long required)
    {
        if (required > _maxBytes)
        {
            throw new InvalidOperationException(
                $"The command buffer is full: a record of {required - _length} bytes doesn't fit in the most a buffer holds, {_maxBytes} bytes. Play it back or clear it first.");
        }

        int capacity = (int)Math.Clamp(2L * _capacity, required, _maxBytes);
        byte* data = (byte*)_allocator.Allocate((nuint)capacity, BlockAlignment);

        // Sound: both blocks hold at least _length bytes (capacity > _capacity >= _length), and they are separate
        // allocations, so they don't overlap.
        new ReadOnlySpan<byte>(_data, _length).CopyTo(new Span<byte>(data, _length));
        _allocator.Free(_data);
        _data = data;
        _capacity = capacity;
    }
}
