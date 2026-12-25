using System;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// A list of changes to the cells of a tile layer, in the order in which they were added: what a brush paints, or what an
/// undo needs (docs/design/tilemaps.md section 4).
/// </summary>
/// <remarks>
/// <para>
/// The list doesn't check a cell or a value, because it can't know which layer it is for. One cell can be in it several
/// times.
/// </para>
/// <para>
/// The changes are kept in unmanaged memory, 12 bytes each. A new list takes none. The first change takes room for 64, and a
/// full list doubles its room, up to 134,217,728 changes (1.5 GiB). The memory is kept until <see cref="Dispose"/>; without
/// that call it is never freed.
/// </para>
/// <para>
/// A list belongs to the thread that made it. Every member throws <see cref="WrongThreadException"/> on any other thread,
/// <see cref="Dispose"/> included, and checks that first. After <see cref="Dispose"/> every other member throws
/// <see cref="ObjectDisposedException"/>. Only the constructor allocates managed memory, and a member that throws.
/// </para>
/// </remarks>
public sealed unsafe class TileChangeList : IDisposable
{
    // 2^27: 64 doubled 21 times.
    private const int MaxChanges = 134_217_728;

    // Room for changes in a list that gets its first one.
    private const int InitialRoom = 64;

    private const nuint BlockAlignment = 64;

    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly INativeAllocator _allocator;
    private readonly int _maxChanges;

    // Room for _room changes, of which the first _count are in the list. Null while _room is 0.
    private TileChange* _changes;
    private int _room;
    private int _count;
    private bool _disposed;

    /// <summary>Makes an empty list that belongs to the calling thread. Takes no unmanaged memory yet.</summary>
    /// <param name="allocator">
    /// Where the memory for the changes comes from, or <see langword="null"/> for a <see cref="HeapAllocator"/> of the list's
    /// own. The list doesn't own it: it has to work until the list is disposed. The list calls it on its own thread only, and
    /// it must not call the list.
    /// </param>
    public TileChangeList(INativeAllocator? allocator = null)
        : this(allocator, MaxChanges)
    {
    }

    /// <summary>Makes a list that holds fewer changes than the others, so that a test can fill it.</summary>
    /// <param name="allocator">As in the public constructor.</param>
    /// <param name="maxChanges">The most changes that the list can hold, from 1 on.</param>
    internal TileChangeList(INativeAllocator? allocator, int maxChanges)
    {
        _allocator = allocator ?? new HeapAllocator();
        _maxChanges = maxChanges;
    }

    /// <summary>Gets how many changes are in the list.</summary>
    /// <value>0, for a new list, to 134,217,728.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the list.</exception>
    /// <exception cref="ObjectDisposedException">The list is disposed.</exception>
    public int Count
    {
        get
        {
            ThrowIfUnusable("TileChangeList.Count");
            return _count;
        }
    }

    /// <summary>Gets the changes, in the order in which they were added.</summary>
    /// <value>
    /// <see cref="Count"/> changes, in the list's own memory. The span is valid until the next change to the list: an
    /// <see cref="Add"/> can move the changes and free the memory that the span points to, and <see cref="Dispose"/> frees it.
    /// Reading an older span then reads freed memory. Take a new one after each change.
    /// </value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the list.</exception>
    /// <exception cref="ObjectDisposedException">The list is disposed.</exception>
    public ReadOnlySpan<TileChange> Changes
    {
        get
        {
            ThrowIfUnusable("TileChangeList.Changes");

            // Sound: the first _count changes of the block are written, and the block lives until the list changes.
            return new ReadOnlySpan<TileChange>(_changes, _count);
        }
    }

    /// <summary>Adds a change at the end of the list.</summary>
    /// <param name="cell">The cell. It isn't checked.</param>
    /// <param name="value">The cell's new value. It isn't checked either.</param>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the list.</exception>
    /// <exception cref="ObjectDisposedException">The list is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The list holds 134,217,728 changes, the most it can. The allocator isn't asked for anything.
    /// </exception>
    /// <remarks>
    /// When this throws, the list is as it was. That includes whatever the allocator throws, which comes out as it is: an
    /// <see cref="OutOfMemoryException"/> when there is no memory for a larger list.
    /// </remarks>
    public void Add(TileCoord cell, TileCell value)
    {
        ThrowIfUnusable("TileChangeList.Add");
        MakeRoom(1);

        // Sound: there is room for one more behind the first _count.
        _changes[_count] = new TileChange(cell, value);
        _count++;
    }

    /// <summary>Empties the list. It keeps its memory for the next changes.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the list.</exception>
    /// <exception cref="ObjectDisposedException">The list is disposed.</exception>
    public void Clear()
    {
        ThrowIfUnusable("TileChangeList.Clear");
        _count = 0;
    }

    /// <summary>
    /// Frees the list's memory; calling it again does nothing. The allocator stays as it is, because the list doesn't own it.
    /// </summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the list.</exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("TileChangeList.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _allocator.Free(_changes);
        _changes = null;
        _room = 0;
        _count = 0;
    }

    /// <summary>
    /// Makes room for more changes, so that adding them can't fail and doesn't ask the allocator for anything.
    /// </summary>
    /// <param name="more">How many changes, on top of <see cref="Count"/>. 0 does nothing.</param>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the list.</exception>
    /// <exception cref="ObjectDisposedException">The list is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="more"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">
    /// The list can't hold that many. The message names the limit. The allocator isn't asked for anything.
    /// </exception>
    /// <remarks>
    /// When this throws, the list is as it was, also when the allocator throws, as in <see cref="Add"/>. A span from
    /// <see cref="Changes"/> ends here, as with an <see cref="Add"/>.
    /// </remarks>
    internal void Reserve(int more)
    {
        ThrowIfUnusable("TileChangeList.Reserve");
        ArgumentOutOfRangeException.ThrowIfNegative(more);
        MakeRoom(more);
    }

    // The limit and the new block come before the first change to the list, and freeing the old block after the last one: the
    // list is whole whichever of them throws.
    private void MakeRoom(int more)
    {
        // The difference can't overflow, unlike the sum.
        if (more > _maxChanges - _count)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"TileChangeList: the list has {_count} changes and can hold {_maxChanges}: there is no room for {more} more"));
        }

        int needed = _count + more;
        if (needed <= _room)
        {
            return;
        }

        // The first room, doubled as often as it takes, but no more than the list can hold.
        int room = Math.Min(_maxChanges, Math.Max(InitialRoom, (int)BitOperations.RoundUpToPowerOf2((uint)needed)));
        var larger = (TileChange*)_allocator.Allocate((nuint)room * (nuint)sizeof(TileChange), BlockAlignment);

        // Sound: both blocks are live and separate, the old one has _count written changes, and the new one room for more.
        new ReadOnlySpan<TileChange>(_changes, _count).CopyTo(new Span<TileChange>(larger, room));
        TileChange* old = _changes;
        _changes = larger;
        _room = room;
        _allocator.Free(old);
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
