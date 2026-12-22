using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// The sprite planner's unmanaged working memory: room for sort keys and packet indices and for sorting them, the frame's
/// texture and material slot tables, and the latest plan's batches (docs/design/rendering2d.md, sections 3, 4 and 11).
/// </summary>
/// <remarks>
/// <para>
/// All of it comes from the allocator given to the constructor, which the scratch doesn't own; <see cref="Dispose"/>
/// frees it. The scratch never shrinks, and a growth that fails leaves it as it was.
/// </para>
/// <para>
/// Not thread-safe: the planner's owner thread is its only caller. After <see cref="Dispose"/> every member but
/// <see cref="Capacity"/>, <see cref="BatchCapacity"/> and <see cref="Dispose"/> throws
/// <see cref="ObjectDisposedException"/>. Only the constructor allocates managed memory (the object itself), apart from the
/// exception when a member throws; growth is unmanaged.
/// </para>
/// </remarks>
internal sealed unsafe class SpritePlanScratch : IDisposable
{
    /// <summary>The number of counters: one per 16-bit digit.</summary>
    internal const int CounterCount = 1 << 16;

    /// <summary>The alignment of every block: a cache line.</summary>
    internal const nuint BlockAlignment = 64;

    /// <summary>The batches a new scratch has room for.</summary>
    internal const int InitialBatchCapacity = 64;

    // One entry: a key, its copy, an index and its copy.
    private const int EntryBytes = 2 * (sizeof(ulong) + sizeof(uint));

    private readonly INativeAllocator _allocator;

    // One block: Capacity keys, Capacity key copies, Capacity indices, Capacity index copies.
    private byte* _entries;
    private uint* _counters;
    private SlotMap _textures;
    private SlotMap _materials;

    // BatchCapacity batches, the first _batchCount of them written.
    private SpriteBatch* _batches;
    private int _batchCount;

    /// <summary>Allocates the scratch.</summary>
    /// <param name="allocator">Source of the memory. Not owned; must outlive the scratch.</param>
    /// <param name="capacity">The entries to make room for. At least 1.</param>
    /// <exception cref="ArgumentNullException"><paramref name="allocator"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is less than 1.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the memory. Nothing stays allocated.</exception>
    public SpritePlanScratch(INativeAllocator allocator, int capacity)
    {
        ArgumentNullException.ThrowIfNull(allocator);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);

        _allocator = allocator;
        try
        {
            _counters = (uint*)allocator.Allocate(CounterCount * sizeof(uint), BlockAlignment);
            _textures = SlotTable.Create(allocator);
            _materials = SlotTable.Create(allocator);
            _batches = AllocateBatches(InitialBatchCapacity);
            BatchCapacity = InitialBatchCapacity;
            _entries = AllocateEntries(capacity);
            Capacity = capacity;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>The number of entries there is room for; 0 once disposed.</summary>
    public int Capacity { get; private set; }

    /// <summary>The number of batches there is room for, apart from the entries; 0 once disposed.</summary>
    public int BatchCapacity { get; private set; }

    /// <summary>
    /// The batches added since the last <see cref="ClearBatches"/>, in the order they were added. Valid until the next
    /// <see cref="ClearBatches"/>, <see cref="AddBatch"/> or <see cref="Dispose"/>.
    /// </summary>
    public ReadOnlySpan<SpriteBatch> Batches
    {
        get
        {
            ThrowIfDisposed();

            // Sound: until Dispose, _batches is a live block of BatchCapacity batches and the first _batchCount are written.
            return new ReadOnlySpan<SpriteBatch>(_batches, _batchCount);
        }
    }

    /// <summary>
    /// Room for <see cref="Capacity"/> sort keys. This and the three spans below are undefined until written, and valid
    /// until the next growth or <see cref="Dispose"/>.
    /// </summary>
    public Span<ulong> Keys => Entries<ulong>(0);

    /// <summary>A second buffer as large as <see cref="Keys"/>, for a sort that moves the keys between the two.</summary>
    public Span<ulong> KeysCopy => Entries<ulong>(8);

    /// <summary>Room for <see cref="Capacity"/> packet indices, one per key.</summary>
    public Span<uint> Indices => Entries<uint>(16);

    /// <summary>A second buffer as large as <see cref="Indices"/>, as <see cref="KeysCopy"/> is for the keys.</summary>
    public Span<uint> IndicesCopy => Entries<uint>(20);

    /// <summary>
    /// <see cref="CounterCount"/> counters, one per value of a 16-bit digit. Undefined until written, and valid until
    /// <see cref="Dispose"/>.
    /// </summary>
    public Span<uint> Counters
    {
        get
        {
            ThrowIfDisposed();

            // Sound: until Dispose, _counters is a live block of CounterCount uints.
            return new Span<uint>(_counters, CounterCount);
        }
    }

    /// <summary>
    /// Makes room for a number of entries by doubling the capacity until they fit, up to <see cref="int.MaxValue"/>.
    /// Growth doesn't keep the entries: the four entry spans' contents are undefined afterwards.
    /// </summary>
    /// <param name="entries">The entries to make room for. Up to <see cref="Capacity"/>, nothing changes.</param>
    /// <exception cref="ObjectDisposedException">The scratch is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="entries"/> is negative.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the larger block; the scratch is unchanged.</exception>
    public void EnsureCapacity(int entries)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(entries);
        long capacity = Capacity;
        while (capacity < entries)
        {
            capacity = Math.Min(capacity * 2, int.MaxValue);
        }

        if (capacity > Capacity)
        {
            // The new block first, so a throwing allocator leaves the old one in place.
            byte* larger = AllocateEntries((int)capacity);
            _allocator.Free(_entries);
            _entries = larger;
            Capacity = (int)capacity;
        }
    }

    /// <summary>Removes every batch. Keeps the room for them.</summary>
    /// <exception cref="ObjectDisposedException">The scratch is disposed.</exception>
    public void ClearBatches()
    {
        ThrowIfDisposed();
        _batchCount = 0;
    }

    /// <summary>Adds a batch after the others. The room for them doubles when it's full, and growth keeps them.</summary>
    /// <param name="batch">The batch.</param>
    /// <exception cref="ObjectDisposedException">The scratch is disposed.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the larger block; the scratch is unchanged.</exception>
    public void AddBatch(SpriteBatch batch)
    {
        ThrowIfDisposed();
        if (_batchCount == BatchCapacity)
        {
            // A plan has at most one batch per entry, so never more than int.MaxValue. The new block comes first, so a
            // throwing allocator leaves the old one in place.
            int capacity = (int)Math.Min(BatchCapacity * 2L, int.MaxValue);
            SpriteBatch* larger = AllocateBatches(capacity);

            // Sound: both blocks are live and separate, the old one full of batches and the new one larger.
            Batches.CopyTo(new Span<SpriteBatch>(larger, capacity));
            _allocator.Free(_batches);
            _batches = larger;
            BatchCapacity = capacity;
        }

        // Sound: the check above leaves room for one more batch in the live block.
        _batches[_batchCount] = batch;
        _batchCount++;
    }

    /// <summary>Starts a frame: both slot tables forget their values, so slots start at 0 again.</summary>
    /// <exception cref="ObjectDisposedException">The scratch is disposed.</exception>
    public void BeginFrame()
    {
        ThrowIfDisposed();
        SlotTable.Clear(ref _textures);
        SlotTable.Clear(ref _materials);
    }

    /// <summary>Returns a texture's slot in this frame (<see cref="SlotTable"/>'s rule).</summary>
    /// <param name="texture">The texture view; the null handle is a value like any other.</param>
    /// <returns>The slot, from 0 to 65,535.</returns>
    /// <exception cref="ObjectDisposedException">The scratch is disposed.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide a larger table; the scratch is unchanged.</exception>
    public ushort AssignTextureSlot(TextureViewHandle texture)
    {
        ThrowIfDisposed();
        return SlotTable.Assign(ref _textures, _allocator, Unsafe.BitCast<TextureViewHandle, ulong>(texture));
    }

    /// <summary>Returns a material's slot in this frame (<see cref="SlotTable"/>'s rule), apart from the texture slots.</summary>
    /// <param name="material">The material; the built-in one, <c>default</c>, is a value like any other.</param>
    /// <returns>The slot, from 0 to 65,535.</returns>
    /// <exception cref="ObjectDisposedException">The scratch is disposed.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide a larger table; the scratch is unchanged.</exception>
    public ushort AssignMaterialSlot(MaterialHandle material)
    {
        ThrowIfDisposed();
        return SlotTable.Assign(ref _materials, _allocator, Unsafe.BitCast<MaterialHandle, uint>(material));
    }

    /// <summary>Frees the memory. Later calls do nothing.</summary>
    public void Dispose()
    {
        // The allocator ignores the null pointers of a failed constructor or an earlier call.
        SlotTable.Free(ref _textures, _allocator);
        SlotTable.Free(ref _materials, _allocator);
        _allocator.Free(_counters);
        _allocator.Free(_batches);
        _allocator.Free(_entries);
        _counters = null;
        _batches = null;
        _entries = null;
        BatchCapacity = 0;
        Capacity = 0;
    }

    // One of the entry block's four arrays, by the bytes per entry of the arrays before it.
    private Span<T> Entries<T>(long offsetPerEntry)
        where T : unmanaged
    {
        ThrowIfDisposed();

        // Sound: _entries is a live block of Capacity * EntryBytes bytes, laid out as its comment says, and the 8-byte
        // arrays come first, so each array is aligned.
        return new Span<T>(_entries + (offsetPerEntry * Capacity), Capacity);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_entries == null, this);

    // The byte count fits in 64 bits for every int capacity; only 64-bit targets are built.
    private byte* AllocateEntries(int capacity) =>
        (byte*)_allocator.Allocate(checked((nuint)capacity * EntryBytes), BlockAlignment);

    private SpriteBatch* AllocateBatches(int capacity) =>
        (SpriteBatch*)_allocator.Allocate(checked((nuint)capacity * (nuint)sizeof(SpriteBatch)), BlockAlignment);
}
