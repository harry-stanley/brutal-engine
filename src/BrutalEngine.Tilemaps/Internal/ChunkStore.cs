using System;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Tilemaps.Internal;

/// <summary>
/// The cells of one tile layer, in square chunks that take memory only where a cell was written
/// (docs/design/tilemaps.md section 3, "Chunks" and "Sparse storage").
/// </summary>
/// <remarks>
/// <para>
/// A chunk is stored from the first cell in it that isn't empty until <see cref="Dispose"/>, also when all its cells are
/// empty again. Its slot, the number of chunks stored before it, never changes.
/// </para>
/// <para>
/// The store takes any cell and any value: the range of cells, the layer's bounds and what a value means are the layer's
/// business. Not thread-safe. All memory comes from the allocator, and no member allocates managed memory, except for an
/// exception that it throws.
/// </para>
/// </remarks>
internal sealed unsafe class ChunkStore : IDisposable
{
    /// <summary>The most chunks a store holds: as many as a cooked map can have.</summary>
    internal const int MaxChunks = 262_144;

    // Room for chunks in a store that gets its first one. It doubles, and is MaxChunks after 14 times.
    private const int InitialRoom = 16;

    private const nuint BlockAlignment = 64;

    // 2^64 divided by the golden ratio, odd: the product's top bits spread coordinates that differ in few bits.
    private const ulong HashMultiplier = 0x9E37_79B9_7F4A_7C15;

    private readonly INativeAllocator _allocator;
    private readonly string _layer;
    private readonly int _shift;

    // Room for _room chunks, of which the first Count are stored, by slot. Null while _room is 0.
    private Chunk* _chunks;

    // Finds a chunk's slot by its coordinate: open addressing with linear probing. 2 * _room entries, a power of two that is at
    // most half full, each a slot plus 1, or 0 for a free entry. Null while _room is 0.
    private uint* _table;
    private int _room;

    // The lowest and the highest column and row of the stored chunks. Only valid while there is one.
    private TileCoord _first;
    private TileCoord _last;

    /// <summary>Makes an empty store. Takes no memory from the allocator yet.</summary>
    /// <param name="allocator">Where the memory comes from. Not owned: it has to work until the store is disposed.</param>
    /// <param name="chunkSize">How many cells a chunk has on each side: 8, 16, 32 or 64.</param>
    /// <param name="layer">The layer's name, for messages.</param>
    internal ChunkStore(INativeAllocator allocator, int chunkSize, string layer)
    {
        Debug.Assert(chunkSize is 8 or 16 or 32 or 64, "The map checks its options.");
        _allocator = allocator;
        _shift = BitOperations.Log2((uint)chunkSize);
        _layer = layer;
    }

    /// <summary>Gets how many chunks are stored.</summary>
    /// <value>0 to <see cref="MaxChunks"/>.</value>
    internal int Count { get; private set; }

    /// <summary>Gets the smallest rectangle around the stored chunks.</summary>
    /// <value>
    /// In cells, for chunks of cells in <see cref="CellRange"/>; <c>default</c> without a chunk. It never reaches out of the
    /// range, because both ends of that are borders of chunks of every size.
    /// </value>
    internal TileRect Extent => Count == 0
        ? default
        : new(_first.X << _shift, _first.Y << _shift, (_last.X - _first.X + 1) << _shift, (_last.Y - _first.Y + 1) << _shift);

    private int CellsPerChunk => 1 << (2 * _shift);

    /// <summary>Gets where a stored chunk lies.</summary>
    /// <param name="slot">The chunk's slot, from 0 and below <see cref="Count"/>.</param>
    /// <returns>The chunk's column and row, counted in chunks.</returns>
    internal TileCoord GetChunk(int slot)
    {
        Debug.Assert((uint)slot < (uint)Count, "A slot is below Count.");
        return _chunks[slot].Coord;
    }

    /// <summary>Reads a cell.</summary>
    /// <param name="cell">The cell.</param>
    /// <returns>The value that was written to it last, or 0, an empty cell.</returns>
    internal uint Get(TileCoord cell)
    {
        // Sound: a slot is below Count, and the index of a cell is below CellsPerChunk, the size of every block.
        int slot = FindSlot(ToChunk(cell));
        return slot < 0 ? 0 : _chunks[slot].Cells[ToIndex(cell)];
    }

    /// <summary>
    /// Writes a cell. The first value other than 0 in a chunk stores the chunk, with 0 in its other cells; writing 0 where
    /// no chunk is stored does nothing.
    /// </summary>
    /// <param name="cell">The cell.</param>
    /// <param name="value">The value. 0 empties the cell.</param>
    /// <exception cref="InvalidOperationException">
    /// The cell needs another chunk, and <see cref="MaxChunks"/> are stored. The message names the layer. The allocator isn't
    /// asked for anything.
    /// </exception>
    /// <remarks>
    /// When this throws, the store is as it was. That includes whatever the allocator throws, which comes out as it is: an
    /// <see cref="OutOfMemoryException"/> when there is no memory for the chunk.
    /// </remarks>
    internal void Set(TileCoord cell, uint value)
    {
        int slot = FindSlot(ToChunk(cell));
        if (slot < 0)
        {
            if (value == 0)
            {
                return;
            }

            slot = Add(cell);
        }

        // Sound: as in Get.
        _chunks[slot].Cells[ToIndex(cell)] = value;
    }

    /// <summary>Frees every chunk. The store is then as a new one, so calling this again does nothing.</summary>
    public void Dispose()
    {
        // Sound: the first Count chunks have a block each.
        for (int slot = 0; slot < Count; slot++)
        {
            _allocator.Free(_chunks[slot].Cells);
        }

        _allocator.Free(_chunks);
        _allocator.Free(_table);
        _chunks = null;
        _table = null;
        _room = 0;
        Count = 0;
    }

    // The chunk that holds a cell. The shift rounds down, so the chunk of cell -1 is -1.
    private TileCoord ToChunk(TileCoord cell) => new(cell.X >> _shift, cell.Y >> _shift);

    // The place of a cell in its chunk's block, row by row. The mask gives cell -1 the last column.
    private int ToIndex(TileCoord cell)
    {
        int mask = (1 << _shift) - 1;
        return ((cell.Y & mask) << _shift) | (cell.X & mask);
    }

    private int FindSlot(TileCoord chunk) => Count == 0 ? -1 : (int)_table[Probe(chunk)] - 1;

    // Stores the chunk of a cell and returns its slot. All that can fail comes before the first change.
    private int Add(TileCoord cell)
    {
        if (Count == MaxChunks)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"layer '{TileLayerOptions.Shown(_layer)}': the cell ({cell.X}, {cell.Y}) needs another chunk, and the layer has {MaxChunks}, the most it can have"));
        }

        // The sizes can't overflow: a block has at most 16 KiB, a full list 4 MiB and its table 2 MiB.
        int room = Count < _room ? _room : Math.Max(InitialRoom, _room * 2);
        uint* cells = null;
        Chunk* chunks = null;
        uint* table = null;
        try
        {
            cells = (uint*)_allocator.Allocate((nuint)CellsPerChunk * sizeof(uint), BlockAlignment);
            if (room != _room)
            {
                chunks = (Chunk*)_allocator.Allocate((nuint)room * (nuint)sizeof(Chunk), BlockAlignment);
                table = (uint*)_allocator.Allocate((nuint)room * 2 * sizeof(uint), BlockAlignment);
            }
        }
        catch
        {
            _allocator.Free(chunks);
            _allocator.Free(cells);
            throw;
        }

        if (room != _room)
        {
            Move(chunks, table, room);
        }

        // Sound: there is room for one more, and the new block has CellsPerChunk cells.
        new Span<uint>(cells, CellsPerChunk).Clear();
        TileCoord chunk = ToChunk(cell);
        _first = Count == 0 ? chunk : new(Math.Min(_first.X, chunk.X), Math.Min(_first.Y, chunk.Y));
        _last = Count == 0 ? chunk : new(Math.Max(_last.X, chunk.X), Math.Max(_last.Y, chunk.Y));
        _chunks[Count] = new Chunk { Coord = chunk, Cells = cells };
        Link(Count);
        return Count++;
    }

    // Moves the stored chunks to a larger list, gives them their entries in a larger table, and frees the old ones.
    private void Move(Chunk* chunks, uint* table, int room)
    {
        // Sound: the new list has room for more than Count chunks, the new table has 2 * room entries, and both are new blocks.
        new Span<Chunk>(_chunks, Count).CopyTo(new Span<Chunk>(chunks, room));
        new Span<uint>(table, room * 2).Clear();
        _allocator.Free(_chunks);
        _allocator.Free(_table);
        _chunks = chunks;
        _table = table;
        _room = room;
        for (int slot = 0; slot < Count; slot++)
        {
            Link(slot);
        }
    }

    // Sound: a slot is below _room, and Probe returns an index in the table.
    private void Link(int slot) => _table[Probe(_chunks[slot].Coord)] = (uint)slot + 1;

    // The index of the entry of a chunk, or of the free entry where it belongs.
    private int Probe(TileCoord chunk)
    {
        ulong key = ((ulong)(uint)chunk.X << 32) | (uint)chunk.Y;
        int last = (_room * 2) - 1;
        int at = (int)(unchecked(key * HashMultiplier) >> (64 - BitOperations.PopCount((uint)last)));
        for (int probe = 0; probe <= last; probe++)
        {
            // Sound: the shift leaves as many bits as last has, and the mask keeps at in the table. An entry's slot is in the list.
            uint entry = _table[at];
            if (entry == 0 || _chunks[entry - 1].Coord == chunk)
            {
                return at;
            }

            at = (at + 1) & last;
        }

        throw new UnreachableException("The table of chunks is at most half full.");
    }

    // One stored chunk: its column and row, counted in chunks, and its block of cells.
    private struct Chunk
    {
        public TileCoord Coord;
        public uint* Cells;
    }
}
