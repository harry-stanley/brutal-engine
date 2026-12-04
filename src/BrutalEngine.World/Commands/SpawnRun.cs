using System;
using System.Runtime.CompilerServices;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World.Commands;

/// <summary>
/// Plays back a run of consecutive spawn records with the same component set as one batch (docs/design/world.md,
/// section 6, "Playback order"): the archetype is looked up once for the run, each chunk the run fills has its ticks
/// stamped once, and a batch record's columns are copied as one contiguous run per chunk.
/// </summary>
/// <remarks>
/// <para>
/// A run is a spawn or batch record followed by every spawn or batch record after it with the same components, in any
/// order. Its result is the one record-by-record playback gives: the same rows in the same order, with the same values
/// and ticks. Rows are appended one at a time through <see cref="Archetype.AppendRow"/>, which takes a new chunk only
/// when the last one is full.
/// </para>
/// <para>
/// One per command buffer, used on the world's owner thread only. It holds no memory of its own. Allocates no managed
/// memory once the run's archetype exists, except to throw. The counters are a test seam: one increment each where
/// they are counted, never read by the engine.
/// </para>
/// </remarks>
internal sealed unsafe class SpawnRun
{
    // The most components one spawn or batch record holds: Spawn<T1, T2, T3, T4> and SpawnBatch<T1, T2, T3, T4>.
    private const int MaxComponents = 4;

    private EntityTable? _entities;
    private Archetype? _archetype;
    private uint _tick;
    private int _stampedChunk;

    /// <summary>Test seam: the runs played back, each with one archetype lookup.</summary>
    internal int RunCount { get; private set; }

    /// <summary>Test seam: the records that joined a run after its first, reusing the run's archetype.</summary>
    internal int CachedRecordCount { get; private set; }

    /// <summary>Test seam: the chunks the runs placed rows in, each with its ticks stamped once per run.</summary>
    internal int ChunkCount { get; private set; }

    /// <summary>Plays back the run that starts at <paramref name="offset"/> and returns the offset after it.</summary>
    /// <param name="world">The world, checked by the caller and with its change tick advanced for this playback.</param>
    /// <param name="stream">The buffer's stream.</param>
    /// <param name="offset">The start of a committed spawn or batch record.</param>
    /// <returns>The offset of the first record after the run: the stream's length, or a record that isn't in it.</returns>
    /// <exception cref="InvalidOperationException">
    /// The run's archetype is new and its row is too wide for a chunk. Nothing of the run is applied.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// A new chunk failed. The entities placed before it stay placed with their values; the one being placed stays
    /// pending, and the caller's discard releases it with the rest.
    /// </exception>
    public int Apply(EcsWorld world, CommandStream stream, int offset)
    {
        // Sound: offset is the start of a committed spawn or batch record (the caller checked its operation).
        var first = (CommandRecord*)stream.At(offset);
        int count = first->ComponentCount;
        Span<int> ids = stackalloc int[MaxComponents];
        Span<ComponentId> set = stackalloc ComponentId[MaxComponents];
        CommandComponent* entry = FirstEntry(first);
        int rows = RowsOf(first);
        for (int i = 0; i < count; i++)
        {
            ids[i] = entry->Id;
            set[i] = new ComponentId(entry->Id);
            entry = NextEntry(entry, rows);
        }

        Archetype archetype = world.Archetypes.GetOrCreate(set[..count]);
        RunCount++;
        Span<int> columns = stackalloc int[MaxComponents];
        for (int i = 0; i < count; i++)
        {
            columns[i] = archetype.Layout.ColumnOf(archetype.Signature.Ids.BinarySearch(ids[i]));
        }

        _entities = world.Entities;
        _archetype = archetype;
        _tick = world.ChangeTick;
        _stampedChunk = -1;
        try
        {
            return PlaceRun(stream, offset, ids[..count], columns);
        }
        finally
        {
            // The run holds no references between playbacks.
            _entities = null;
            _archetype = null;
        }
    }

    /// <summary>The first component entry of a spawn or batch record.</summary>
    private static CommandComponent* FirstEntry(CommandRecord* record)
    {
        // Sound: a spawn's entries start its payload; a batch's follow its count, padding and entities.
        byte* payload = (byte*)(record + 1);
        return record->Op == CommandOp.Spawn
            ? (CommandComponent*)payload
            : (CommandComponent*)(payload + CommandRecord.BatchHeaderSize + ((nint)(*(int*)payload) * sizeof(Entity)));
    }

    /// <summary>The entities a spawn (one) or batch record places.</summary>
    private static int RowsOf(CommandRecord* record)
    {
        // Sound: a batch payload starts with its entity count.
        return record->Op == CommandOp.Spawn ? 1 : *(int*)(record + 1);
    }

    /// <summary>The entry after <paramref name="entry"/>, whose values for <paramref name="rows"/> entities follow it.</summary>
    private static CommandComponent* NextEntry(CommandComponent* entry, int rows) =>
        (CommandComponent*)((byte*)(entry + 1) + CommandRecord.Align((long)rows * entry->ValueBytes));

    /// <summary>Whether <paramref name="record"/> spawns with exactly the components <paramref name="ids"/>, in any order.</summary>
    private static bool SameSet(CommandRecord* record, ReadOnlySpan<int> ids)
    {
        if (record->Op is not (CommandOp.Spawn or CommandOp.SpawnBatch) || record->ComponentCount != ids.Length)
        {
            return false;
        }

        // A record never repeats a component, so the same count and every id found means the same set.
        CommandComponent* entry = FirstEntry(record);
        int rows = RowsOf(record);
        for (int i = 0; i < ids.Length; i++)
        {
            if (!ids.Contains(entry->Id))
            {
                return false;
            }

            entry = NextEntry(entry, rows);
        }

        return true;
    }

    /// <summary>Places every record of the run from <paramref name="offset"/> and returns the offset after it.</summary>
    private int PlaceRun(CommandStream stream, int offset, ReadOnlySpan<int> ids, ReadOnlySpan<int> columns)
    {
        while (true)
        {
            // Sound: offset is the start of a committed record of the run.
            var record = (CommandRecord*)stream.At(offset);
            if (record->Op == CommandOp.Spawn)
            {
                PlaceSpawn(record, ids, columns);
            }
            else
            {
                PlaceBatch(record, ids, columns);
            }

            offset += CommandRecord.Size + record->PayloadBytes;
            if (offset >= stream.Length || !SameSet((CommandRecord*)stream.At(offset), ids))
            {
                return offset;
            }

            CachedRecordCount++;
        }
    }

    /// <summary>Places a spawn record's entity and copies each of its values into its column.</summary>
    private void PlaceSpawn(CommandRecord* record, ReadOnlySpan<int> ids, ReadOnlySpan<int> columns)
    {
        (int chunk, int row) = Append(record->Target);
        CommandComponent* entry = FirstEntry(record);
        for (int i = 0; i < ids.Length; i++)
        {
            CopyColumn(chunk, row, columns[ids.IndexOf(entry->Id)], (byte*)(entry + 1), 1);
            entry = NextEntry(entry, 1);
        }
    }

    /// <summary>
    /// Places a batch record's entities in order, a chunk at a time: the rows that fit in the chunk the first of them
    /// lands in, then each column's values for those rows copied as one block.
    /// </summary>
    private void PlaceBatch(CommandRecord* record, ReadOnlySpan<int> ids, ReadOnlySpan<int> columns)
    {
        // Sound: a batch payload holds its count, its padding, that many entities, then its columns.
        byte* payload = (byte*)(record + 1);
        int count = *(int*)payload;
        var entities = (Entity*)(payload + CommandRecord.BatchHeaderSize);
        CommandComponent* first = FirstEntry(record);
        int capacity = _archetype!.Layout.Capacity;
        int done = 0;

        // Every pass places at least one row (a chunk always has room for the row it is given), so count passes are
        // enough; the bound keeps a broken invariant from looping forever.
        for (int pass = 0; pass < count && done < count; pass++)
        {
            // Only the first row of a chunk can take a new chunk, and so fail: the rows before it have their values.
            (int chunk, int row) = Append(entities[done]);
            int rows = Math.Min(count - done, capacity - row);
            for (int r = 1; r < rows; r++)
            {
                _ = Append(entities[done + r]);
            }

            CommandComponent* entry = first;
            for (int i = 0; i < ids.Length; i++)
            {
                byte* values = (byte*)(entry + 1) + ((nint)done * entry->ValueBytes);
                CopyColumn(chunk, row, columns[ids.IndexOf(entry->Id)], values, rows);
                entry = NextEntry(entry, count);
            }

            done += rows;
        }
    }

    /// <summary>
    /// Appends a pending entity's row to the run's archetype and places it, stamping the chunk's <c>Changed</c> and
    /// <c>Added</c> ticks the first time the run reaches it: the steps of the world's own spawn placement.
    /// </summary>
    private (int Chunk, int Row) Append(Entity entity)
    {
        // Leaves the archetype unchanged when it throws, and the entity pending: the caller's discard releases it with
        // the rest of the buffer, in the order record-by-record playback would.
        (int chunk, int row) = _archetype!.AppendRow(entity, _tick);
        _entities!.Place((int)entity.Index, _archetype.Index, chunk, row);
        if (chunk != _stampedChunk)
        {
            // Rows join a run's chunks in order, so a chunk the run has left is never reached again.
            _archetype.Chunks.GetChanged(chunk).Fill(_tick);
            _archetype.Chunks.GetAdded(chunk).Fill(_tick);
            _stampedChunk = chunk;
            ChunkCount++;
        }

        return (chunk, row);
    }

    /// <summary>
    /// Copies <paramref name="rows"/> values into <paramref name="column"/> from row <paramref name="row"/> of a chunk;
    /// a tag (column -1) stores nothing.
    /// </summary>
    private void CopyColumn(int chunk, int row, int column, byte* values, int rows)
    {
        if (column < 0)
        {
            return;
        }

        ChunkLayout layout = _archetype!.Layout;
        int size = layout.Columns[column].Size;

        // Sound: rows row to row + rows - 1 are live rows of the chunk, so their values lie inside its block. The source
        // is a record's copy of rows values of the same type, possibly unaligned, in the separate stream block.
        byte* destination = _archetype.Chunks.GetData(chunk) + layout.ColumnOffsets[column] + ((nint)row * size);
        Unsafe.CopyBlockUnaligned(destination, values, (uint)(rows * size));
    }
}
