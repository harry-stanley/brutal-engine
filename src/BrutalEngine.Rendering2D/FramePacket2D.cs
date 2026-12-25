using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Rendering2D.Internal.Planning;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// The growable list of sprites and retained draws a game or the extractor fills each frame for the 2D renderer to draw
/// (docs/design/rendering2d.md, section 7).
/// </summary>
/// <remarks>
/// <para>
/// The sprites live in unmanaged memory from <see cref="FramePacket2DOptions.Allocator"/>, or, when that is
/// <see langword="null"/>, from a <see cref="HeapAllocator"/> of the packet's own; <see cref="Dispose"/> frees them.
/// The packet starts with room for <see cref="FramePacket2DOptions.InitialCapacity"/> sprites and doubles that room
/// when an <see cref="Add"/> or <see cref="Append"/> needs more. Growth takes new unmanaged memory, copies the sprites and
/// frees the old memory, so it allocates no managed bytes. The packet never shrinks.
/// </para>
/// <para>
/// A retained draw refers to its <see cref="RetainedBatch2D"/>, so these are kept in managed memory: room for 16 with the
/// first <see cref="AddRetained"/>, doubled when it's full. The packet keeps the batches alive until <see cref="Clear"/> or
/// <see cref="Dispose"/>, but doesn't own them. Sprites and retained draws are drawn as if they were one list, in the order
/// they were added wherever their layer, order and the layer's sort mode leave it open. Together they number at most
/// <see cref="FramePacket2DOptions.MaxCapacity"/>.
/// </para>
/// <para>
/// Nothing resets a packet for you, the renderer included: whoever fills it calls <see cref="Clear"/>, so a packet
/// can also be kept and drawn unchanged for many frames.
/// </para>
/// <para>
/// Thread-safety: the packet belongs to the thread that created it. Every member, <see cref="Dispose"/> included,
/// checks that thread first in every build and throws <see cref="WrongThreadException"/> naming the member; then
/// every member but <see cref="Dispose"/> throws <see cref="ObjectDisposedException"/> once the packet is disposed;
/// argument and capacity checks come last.
/// </para>
/// <para>
/// Allocation: the constructor allocates the packet and its first unmanaged block. <see cref="Name"/>,
/// <see cref="Count"/>, <see cref="RetainedCount"/>, <see cref="Capacity"/>, <see cref="Sprites"/>, <see cref="Clear"/>,
/// <see cref="Add"/>, <see cref="Append"/> (growth included) and <see cref="Dispose"/> allocate no managed bytes, except the
/// exception when one throws. <see cref="AddRetained"/> allocates only when the packet has never held as many retained draws.
/// </para>
/// </remarks>
public sealed unsafe class FramePacket2D : IDisposable
{
    // Sprite2D holds 4- and 8-byte fields; 16 also keeps each block's start cache-friendly.
    private const nuint EntryAlignment = 16;

    // The retained draws there is room for after the first.
    private const int InitialRetainedCapacity = 16;

    private readonly INativeAllocator _allocator;
    private readonly ThreadAffinity _owner;
    private readonly int _maxCapacity;
    private readonly string _name;
    private Sprite2D* _entries;
    private int _count;
    private int _capacity;

    // The first _retainedCount are used; the others hold no batch.
    private RetainedEntry[] _retained = [];
    private int _retainedCount;
    private bool _disposed;

    /// <summary>Creates an empty packet with room for <see cref="FramePacket2DOptions.InitialCapacity"/> sprites.</summary>
    /// <param name="options">The packet's settings. They are copied: later changes to another record don't reach it.</param>
    /// <remarks>
    /// The calling thread becomes the packet's owner thread. Checks the options before allocating anything, so a
    /// refused packet takes no unmanaged memory. Allocates the packet and its first block of
    /// <see cref="FramePacket2DOptions.InitialCapacity"/> sprites (88 bytes each).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="FramePacket2DOptions.MaxCapacity"/> or <see cref="FramePacket2DOptions.InitialCapacity"/> is outside
    /// its range; the message names the option.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="FramePacket2DOptions.Name"/> is <see langword="null"/>, empty or longer than 64 characters.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the first block.</exception>
    public FramePacket2D(FramePacket2DOptions options)
        : this(options, null)
    {
    }

    // The tests' seam: defaultAllocator stands in for the packet's own HeapAllocator when the options name none.
    internal FramePacket2D(FramePacket2DOptions options, INativeAllocator? defaultAllocator)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _owner = ThreadAffinity.CurrentThread();

        // HeapAllocator is stateless and holds nothing to release, so the packet's own one needs no disposal: Dispose
        // frees the packet's memory through it.
        _allocator = options.Allocator ?? defaultAllocator ?? new HeapAllocator();
        _maxCapacity = options.MaxCapacity;
        _name = options.Name;
        _entries = AllocateEntries(options.InitialCapacity);
        _capacity = options.InitialCapacity;
    }

    /// <summary>The packet's name, from <see cref="FramePacket2DOptions.Name"/>, used in messages.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The packet is disposed.</exception>
    public string Name
    {
        get
        {
            ThrowIfUnusable("FramePacket2D.Name");
            return _name;
        }
    }

    /// <summary>The number of sprites in the packet. <see cref="RetainedCount"/> counts the retained draws.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The packet is disposed.</exception>
    public int Count
    {
        get
        {
            ThrowIfUnusable("FramePacket2D.Count");
            return _count;
        }
    }

    /// <summary>The number of retained draws in the packet.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The packet is disposed.</exception>
    public int RetainedCount
    {
        get
        {
            ThrowIfUnusable("FramePacket2D.RetainedCount");
            return _retainedCount;
        }
    }

    /// <summary>
    /// The number of sprites the packet has room for before it grows: from
    /// <see cref="FramePacket2DOptions.InitialCapacity"/> up to <see cref="FramePacket2DOptions.MaxCapacity"/>. Retained draws
    /// don't use this room, but each takes one of the <see cref="FramePacket2DOptions.MaxCapacity"/> entries.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The packet is disposed.</exception>
    public int Capacity
    {
        get
        {
            ThrowIfUnusable("FramePacket2D.Capacity");
            return _capacity;
        }
    }

    /// <summary>The packet's sprites, in the order they were added.</summary>
    /// <value>
    /// A view of the packet's memory, valid until the next <see cref="Clear"/>, <see cref="Add"/>,
    /// <see cref="Append"/> or <see cref="Dispose"/>: growth moves the sprites, so don't keep the span across them.
    /// </value>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The packet is disposed.</exception>
    public ReadOnlySpan<Sprite2D> Sprites
    {
        get
        {
            ThrowIfUnusable("FramePacket2D.Sprites");

            // Sound: _entries points to a live block of _capacity entries and the first _count are written.
            return new ReadOnlySpan<Sprite2D>(_entries, _count);
        }
    }

    /// <summary>
    /// Removes every sprite and every retained draw, and lets go of their batches. <see cref="Capacity"/> stays as it is: the
    /// packet never shrinks.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The packet is disposed.</exception>
    public void Clear()
    {
        ThrowIfUnusable("FramePacket2D.Clear");
        _count = 0;

        // So that the packet doesn't keep a batch alive.
        Array.Clear(_retained, 0, _retainedCount);
        _retainedCount = 0;
        Version++;
    }

    /// <summary>Adds a copy of <paramref name="sprite"/> after the existing entries, growing the packet if it's full.</summary>
    /// <param name="sprite">The sprite to add. It may be one of this packet's own, read from <see cref="Sprites"/>.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The packet is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The packet already holds <see cref="FramePacket2DOptions.MaxCapacity"/> entries, retained draws included. The message
    /// names the packet and the option; the packet is unchanged.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide a larger block; the packet is unchanged.</exception>
    public void Add(in Sprite2D sprite)
    {
        ThrowIfUnusable("FramePacket2D.Add");

        // Copied first: sprite may refer into this packet's own entries (an entry of Sprites), which growth frees.
        Sprite2D entry = sprite;
        MakeRoom(1);

        // Sound: there is room for one more sprite in the live block.
        _entries[_count] = entry;
        _count++;
        Version++;
    }

    /// <summary>
    /// Adds <paramref name="count"/> sprites after the existing entries, each <c>default(Sprite2D)</c>, and returns them
    /// for the caller to fill, growing the packet if needed.
    /// </summary>
    /// <param name="count">The number of sprites to add, 0 or more. 0 adds nothing and returns an empty span.</param>
    /// <returns>
    /// The added sprites, valid until the next <see cref="Clear"/>, <see cref="Add"/>, <see cref="Append"/> or
    /// <see cref="Dispose"/>.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The packet is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative; the packet is unchanged.</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="Count"/> plus <see cref="RetainedCount"/> plus <paramref name="count"/> is more than
    /// <see cref="FramePacket2DOptions.MaxCapacity"/>. The message names the packet and the option; the packet is unchanged.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide a larger block; the packet is unchanged.</exception>
    public Span<Sprite2D> Append(int count)
    {
        ThrowIfUnusable("FramePacket2D.Append");
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        MakeRoom(count);

        // Sound: there is room for count more sprites in the live block.
        Span<Sprite2D> added = new(_entries + _count, count);
        added.Clear();
        _count += count;
        Version++;
        return added;
    }

    /// <summary>Adds a draw of a whole batch after the existing entries.</summary>
    /// <param name="batch">
    /// The batch, of the renderer that draws the packet. It is drawn as it is at <see cref="Renderer2D.Record"/>, not
    /// copied, and it can be added more than once. It must not be disposed while the packet that holds it is still
    /// drawn.
    /// </param>
    /// <param name="draw">How to draw it. It is copied, and nothing in it is checked.</param>
    /// <remarks>
    /// Spans from <see cref="Sprites"/> and <see cref="Append"/> stay valid: the sprites don't move. Allocates managed memory
    /// when the packet has no room for one more retained draw, as the class remarks describe.
    /// </remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the packet's creating thread, or the batch belongs to another thread.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The packet or <paramref name="batch"/> is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="batch"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The packet already holds <see cref="FramePacket2DOptions.MaxCapacity"/> entries, sprites included. The message names the
    /// packet and the option.
    /// </exception>
    public void AddRetained(RetainedBatch2D batch, in RetainedDraw2D draw)
    {
        ThrowIfUnusable("FramePacket2D.AddRetained");
        ArgumentNullException.ThrowIfNull(batch);
        batch.ThrowIfUnusable("FramePacket2D.AddRetained");
        ThrowIfFull(1);
        if (_retainedCount == _retained.Length)
        {
            Array.Resize(ref _retained, Math.Max(InitialRetainedCapacity, _retainedCount * 2));
        }

        _retained[_retainedCount] = new RetainedEntry(batch, draw, _count);
        _retainedCount++;
        Version++;
    }

    /// <summary>
    /// Frees the packet's memory and lets go of its batches. Later calls do nothing; every other member then throws.
    /// </summary>
    /// <remarks>
    /// Doesn't dispose <see cref="FramePacket2DOptions.Allocator"/> or a batch, which the caller owns.
    /// </remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the creating thread, even when the packet is already disposed.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("FramePacket2D.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _allocator.Free(_entries);
        _entries = null;
        _count = 0;
        _capacity = 0;
        _retained = [];
        _retainedCount = 0;
    }

    /// <summary>
    /// A number that rises with every <see cref="Clear"/>, <see cref="Add"/>, <see cref="Append"/> and
    /// <see cref="AddRetained"/> that returns, whether it changed an entry or not, and with nothing else.
    /// </summary>
    /// <remarks>
    /// Whoever keeps indices into the packet compares it to see whether they still name the same entries. The spans
    /// <see cref="Append"/> gave can be written without raising it, and so can a retained draw's batch: that changes what an
    /// entry holds, never which entries there are. <see cref="Dispose"/> leaves it alone too: <see cref="Sprites"/> throws then. It has 64 bits, so it doesn't
    /// wrap in practice. Checks neither the thread nor disposal.
    /// </remarks>
    internal ulong Version { get; private set; }

    /// <summary>The retained draws in the order they were added, valid until the next change. Checks nothing.</summary>
    internal ReadOnlySpan<RetainedEntry> Retained => new(_retained, 0, _retainedCount);

    /// <summary>The allocator the packet's memory comes from, for tests.</summary>
    internal INativeAllocator Allocator => _allocator;

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    // Throws unless the packet may hold added more entries.
    private void ThrowIfFull(int added)
    {
        long needed = (long)_count + _retainedCount + added;
        if (needed > _maxCapacity)
        {
            ThrowFull(needed);
        }
    }

    // Makes room for added more sprites by doubling, up to the maximum, or throws with the packet unchanged.
    private void MakeRoom(int added)
    {
        ThrowIfFull(added);
        if (added <= _capacity - _count)
        {
            return;
        }

        long capacity = _capacity;
        while (capacity < _count + added)
        {
            capacity = Math.Min(capacity * 2, _maxCapacity);
        }

        // The new block comes first, so an allocation failure leaves the old one in place.
        Sprite2D* entries = AllocateEntries((int)capacity);

        // Sound: both blocks are live, the old one holds _count written entries and the new one has room for them.
        new ReadOnlySpan<Sprite2D>(_entries, _count).CopyTo(new Span<Sprite2D>(entries, (int)capacity));
        _allocator.Free(_entries);
        _entries = entries;
        _capacity = (int)capacity;
    }

    private Sprite2D* AllocateEntries(int capacity)
        => (Sprite2D*)_allocator.Allocate((nuint)capacity * (nuint)sizeof(Sprite2D), EntryAlignment);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowFull(long needed)
        => throw new InvalidOperationException(string.Create(
            CultureInfo.InvariantCulture,
            $"Frame packet '{_name}' can't hold {needed} entries: FramePacket2DOptions.MaxCapacity is {_maxCapacity}."));
}
