using System;
using System.Numerics;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.World.Hierarchy;

/// <summary>
/// The world's children lists, kept outside the chunks because their length varies (docs/design/world.md, section 8,
/// "Storage"): one unmanaged block of <see cref="Entity"/> slots, carved into ranges of power-of-two capacity classes,
/// with a free list per class.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ranges.</b> A range of class <c>c</c> holds <c>2^c</c> entities and is named by the index of its first slot,
/// which never changes while the range is rented. <see cref="Rent"/> takes the most recently returned range of the
/// class, and carves a new one from the unused end of the block only when the class has none; <see cref="Return"/>
/// keeps the range for reuse by its class. A hierarchy whose lists stay within the capacities they reached therefore
/// makes no allocator call.
/// </para>
/// <para>
/// <b>Memory.</b> The block and the walk stack come from the world's allocator, which the slab doesn't own. The
/// constructor allocates the managed free-list heads only; the block is allocated by the first <see cref="Rent"/> that
/// needs room, and grows by doubling, all or nothing: a failed allocation leaves the slab unchanged. Growth moves the
/// block, so spans from <see cref="Range"/> are invalidated by any <see cref="Rent"/>; range indices stay valid.
/// <see cref="Dispose"/> frees both blocks. No member allocates managed memory, except to throw.
/// </para>
/// <para>Not thread-safe: the owning world's owner thread is its only caller.</para>
/// </remarks>
internal sealed unsafe class ChildrenSlab : IDisposable
{
    /// <summary>The number of capacity classes: class <c>c</c> holds <c>2^c</c> entities, for <c>c</c> from 0 to 31.</summary>
    public const int ClassCount = 32;

    /// <summary>The block's capacity after its first growth, in entities.</summary>
    public const int InitialCapacity = 16;

    /// <summary>The walk stack's capacity after its first growth, in ints.</summary>
    public const int InitialWalkCapacity = 48;

    // What a class's free-list head, and a free range's link, hold when no range follows.
    private const int EndOfFreeList = -1;

    private const nuint SlotAlignment = 8;

    private readonly INativeAllocator _allocator;
    private readonly int _maxCapacity;
    private readonly int[] _freeHeads = new int[ClassCount];
    private Entity* _block;
    private int _capacity;
    private int _used;
    private int* _walk;
    private int _walkCapacity;
    private bool _disposed;

    /// <summary>Creates an empty slab. Allocates no native memory.</summary>
    /// <param name="allocator">Source of the block and the walk stack: the world's allocator. Not owned; must outlive the slab.</param>
    /// <param name="maxCapacity">
    /// The most entities the block may hold, from 1: <see cref="int.MaxValue"/> for a world; tests pass less to reach
    /// the limit.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="allocator"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxCapacity"/> is less than 1.</exception>
    public ChildrenSlab(INativeAllocator allocator, int maxCapacity = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(allocator);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCapacity, 1);
        _allocator = allocator;
        _maxCapacity = maxCapacity;
        _freeHeads.AsSpan().Fill(EndOfFreeList);
    }

    /// <summary>The number of entity slots the block holds before it grows. <c>0</c> before the first growth and once disposed.</summary>
    public int Capacity => _capacity;

    /// <summary>The number of slots carved into ranges so far, rented or free. <c>0</c> once disposed.</summary>
    public int Used => _used;

    /// <summary>The walk stack's capacity, in ints. <c>0</c> before its first growth and once disposed.</summary>
    public int WalkCapacity => _walkCapacity;

    /// <summary>Returns the smallest class whose capacity holds <paramref name="count"/> entities.</summary>
    /// <param name="count">The number of entities, from 1.</param>
    /// <returns>The class, from 0 to 31: the base-2 logarithm of <paramref name="count"/> rounded up to a power of two.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than 1.</exception>
    public static int ClassFor(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        return BitOperations.Log2(BitOperations.RoundUpToPowerOf2((uint)count));
    }

    /// <summary>Rents a range of class <paramref name="sizeClass"/>, whose slots hold unspecified values.</summary>
    /// <param name="sizeClass">The class, from 0 to <see cref="ClassCount"/> - 1.</param>
    /// <returns>The index of the range's first slot.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeClass"/> isn't a class. Nothing changes.</exception>
    /// <exception cref="ObjectDisposedException">The slab is disposed.</exception>
    /// <exception cref="OutOfMemoryException">
    /// The class has no free range, and the block would grow past the slab's maximum capacity or the allocator can't
    /// provide the grown block. The slab is unchanged.
    /// </exception>
    public int Rent(int sizeClass)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(sizeClass);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sizeClass, ClassCount);
        int start = _freeHeads[sizeClass];
        if (start != EndOfFreeList)
        {
            // Sound: a free range lies inside the carved part of the block, and its first slot holds the link.
            _freeHeads[sizeClass] = *(int*)(_block + start);
            return start;
        }

        long end = _used + (1L << sizeClass);
        if (end > _capacity)
        {
            Grow(end);
        }

        start = _used;
        _used = (int)end;
        return start;
    }

    /// <summary>Returns a rented range to its class's free list, for the next <see cref="Rent"/> of the class. Makes no allocator call.</summary>
    /// <remarks>
    /// Only the class and the bounds are checked: a range returned twice, or with another class than it was rented
    /// with, isn't detected. It corrupts the class's free list, and later rents hand out the same slots twice.
    /// </remarks>
    /// <param name="start">The range's first slot, from <see cref="Rent"/>, not returned since.</param>
    /// <param name="sizeClass">The class it was rented with.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="sizeClass"/> isn't a class, or the range isn't inside the carved part of the block. Nothing changes.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The slab is disposed.</exception>
    public void Return(int start, int sizeClass)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(sizeClass);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sizeClass, ClassCount);
        ThrowIfOutside(start, 1L << sizeClass);

        // Sound: the range lies inside the carved part of the block (checked above), so its first slot can hold the link.
        *(int*)(_block + start) = _freeHeads[sizeClass];
        _freeHeads[sizeClass] = start;
    }

    /// <summary>Returns a span over <paramref name="length"/> slots of a range, valid until the next <see cref="Rent"/>.</summary>
    /// <remarks>Only the bounds are checked: a range that was returned isn't detected, and its first slot holds a free-list link.</remarks>
    /// <param name="start">The range's first slot.</param>
    /// <param name="length">The number of slots, from 0 to the range's capacity.</param>
    /// <returns>The slots.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is negative, or the slots aren't inside the carved part of the block.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The slab is disposed.</exception>
    public Span<Entity> Range(int start, int length)
    {
        ThrowIfDisposed();
        ThrowIfOutside(start, length);

        // Sound: the slots lie inside the carved part of the block (checked above).
        return new Span<Entity>(_block + start, length);
    }

    /// <summary>
    /// Returns the walk stack, scratch for the world's depth-first walks, holding at least <paramref name="ints"/> ints.
    /// Its contents survive growth; the span is valid until the next call.
    /// </summary>
    /// <param name="ints">The number of ints needed, from 1.</param>
    /// <returns>The whole stack: <see cref="WalkCapacity"/> ints.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ints"/> is less than 1.</exception>
    /// <exception cref="ObjectDisposedException">The slab is disposed.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the grown stack. The stack is unchanged.</exception>
    public Span<int> EnsureWalk(int ints)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfLessThan(ints, 1);
        if (ints > _walkCapacity)
        {
            int capacity = Math.Max(InitialWalkCapacity, _walkCapacity);
            while (capacity < ints)
            {
                capacity = (int)Math.Min(2L * capacity, int.MaxValue);
            }

            // Swap first: if freeing the old stack throws, the slab is already consistent on the new one.
            int* old = _walk;
            _walk = Allocate(old, _walkCapacity, capacity);
            _walkCapacity = capacity;
            FreeIfAllocated(old);
        }

        // Sound: the stack holds _walkCapacity ints.
        return new Span<int>(_walk, _walkCapacity);
    }

    /// <summary>Frees the block and the walk stack. Idempotent; afterwards other members throw <see cref="ObjectDisposedException"/>.</summary>
    /// <remarks>If the allocator's free throws, the exception propagates and the slab is still disposed.</remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // Detach first, so a freed block is never reachable from the slab.
        _disposed = true;
        Entity* block = _block;
        int* walk = _walk;
        _block = null;
        _walk = null;
        _capacity = 0;
        _used = 0;
        _walkCapacity = 0;
        try
        {
            FreeIfAllocated(block);
        }
        finally
        {
            FreeIfAllocated(walk);
        }
    }

    private void Grow(long needed)
    {
        if (needed > _maxCapacity)
        {
            throw new InsufficientMemoryException(
                $"The children slab can't hold {needed} entities; it holds at most {_maxCapacity}.");
        }

        long capacity = Math.Max(InitialCapacity, _capacity);
        while (capacity < needed)
        {
            capacity *= 2;
        }

        // Swap first: if freeing the old block throws, the slab is already consistent on the new one.
        int grown = (int)Math.Min(capacity, _maxCapacity);
        Entity* old = _block;
        _block = Allocate(old, _used, grown);
        _capacity = grown;
        FreeIfAllocated(old);
    }

    // Allocates count elements and copies the first kept ones of old into them; throws before any change if the
    // allocation fails.
    private T* Allocate<T>(T* old, int kept, int count)
        where T : unmanaged
    {
        var grown = (T*)_allocator.Allocate((nuint)(uint)count * (nuint)sizeof(T), SlotAlignment);
        if (kept > 0)
        {
            // Sound: the old array holds at least kept elements, the new one count >= kept, and they are separate.
            new ReadOnlySpan<T>(old, kept).CopyTo(new Span<T>(grown, kept));
        }

        return grown;
    }

    private void FreeIfAllocated(void* memory)
    {
        if (memory != null)
        {
            _allocator.Free(memory);
        }
    }

    private void ThrowIfOutside(int start, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (start < 0 || start + length > _used)
        {
            throw new ArgumentOutOfRangeException(
                nameof(start), start, $"The slots [{start}, {start} + {length}) aren't inside the slab's carved {_used} slots.");
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
