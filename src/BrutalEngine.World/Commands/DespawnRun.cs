using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World.Commands;

/// <summary>
/// Plays back a run of consecutive despawn records as one batch (docs/design/world.md, section 6, "Playback order"):
/// the targets are resolved once into unmanaged scratch, with dead and duplicate targets dropped, then their rows are
/// removed sorted by archetype, then chunk and row descending.
/// </summary>
/// <remarks>
/// <para>
/// Each target is checked and freed in recording order as it is gathered, so a later duplicate finds it dead and is
/// skipped, and the freed slots are reused in the order record-by-record playback would reuse them. The rows go
/// afterwards, from the last row down: a swap-remove moves an archetype's last row, which is then never a row still to
/// be removed, so every gathered location stays valid and a removal moves a row only to keep a survivor. Only the rows
/// of survivors differ from record-by-record playback, the same way for a given buffer and world. The hierarchy's
/// descendants (docs/design/world.md, section 8) will be gathered with their ancestor.
/// </para>
/// <para>
/// One per command buffer, used on the world's owner thread only. The scratch comes from the world's allocator, grows
/// to the longest run and keeps its capacity across playbacks, so steady playback makes no allocator call; the buffer
/// frees it. Allocates no managed memory, except to throw. The counters are a test seam: one increment each where they
/// are counted, never read by the engine.
/// </para>
/// </remarks>
internal sealed unsafe class DespawnRun : IDisposable
{
    private readonly INativeAllocator _allocator;
    private Target* _targets;
    private int _capacity;

    /// <summary>Creates a run with no scratch; the first run allocates it.</summary>
    /// <param name="allocator">The world's allocator. Not owned; must outlive the run.</param>
    public DespawnRun(INativeAllocator allocator) => _allocator = allocator;

    /// <summary>Test seam: the runs played back.</summary>
    internal int RunCount { get; private set; }

    /// <summary>Test seam: the removals that moved a surviving row into the hole they left.</summary>
    internal int MovedRowCount { get; private set; }

    /// <summary>
    /// Plays back the run of despawn records that starts at <paramref name="offset"/> and returns the offset after it.
    /// </summary>
    /// <param name="world">The world, checked by the caller and with its change tick advanced for this playback.</param>
    /// <param name="stream">The buffer's stream.</param>
    /// <param name="offset">The start of a committed despawn record.</param>
    /// <param name="skipped">Incremented once per record skipped for a dead or duplicate target.</param>
    /// <returns>The offset of the first record after the run.</returns>
    /// <exception cref="InvalidOperationException">
    /// A target is pending: reserved by another buffer that hasn't been played back. The targets before it are removed
    /// first; it and the rest of the run are not applied.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The scratch couldn't grow to the run's length. Nothing of the run is applied.</exception>
    public int Apply(EcsWorld world, CommandStream stream, int offset, ref int skipped)
    {
        // Measure the run first, so the scratch grows before anything changes.
        int end = offset;
        int records = 0;
        while (end < stream.Length && ((CommandRecord*)stream.At(end))->Op == CommandOp.Despawn)
        {
            // Sound: end is the start of a committed record: offset, or the previous record's start plus its length.
            end += CommandRecord.Size + ((CommandRecord*)stream.At(end))->PayloadBytes;
            records++;
        }

        Reserve(records);
        RunCount++;
        EntityTable entities = world.Entities;
        int count = 0;
        while (offset < end)
        {
            // Sound: offset is the start of a committed despawn record of the run, measured above.
            var record = (CommandRecord*)stream.At(offset);
            Entity target = record->Target;
            offset += CommandRecord.Size + record->PayloadBytes;
            if (!entities.TryGetLocation(target, out EntityRecord location))
            {
                if (entities.IsPending(target))
                {
                    Remove(world, count);
                    throw Playback.PendingTarget(target);
                }

                skipped++;
                continue;
            }

            // Sound: count < records <= _capacity, one entry per despawn record at most.
            _targets[count++] = new Target(location.Archetype, location.Chunk, location.Row);
            entities.Free((int)target.Index);
        }

        Remove(world, count);
        return end;
    }

    /// <summary>Frees the scratch. Idempotent.</summary>
    public void Dispose()
    {
        if (_targets != null)
        {
            _allocator.Free(_targets);
            _targets = null;
            _capacity = 0;
        }
    }

    /// <summary>Removes the first <paramref name="count"/> gathered rows, sorted so the last rows go first.</summary>
    private void Remove(EcsWorld world, int count)
    {
        // Sound: Apply wrote count <= _capacity targets at the start of the scratch, which holds _capacity of them.
        var targets = new Span<Target>(_targets, count);
        targets.Sort();
        EntityTable entities = world.Entities;
        uint tick = world.ChangeTick;
        foreach (Target target in targets)
        {
            Archetype archetype = world.Archetypes[target.Archetype];
            Entity moved = archetype.SwapRemove(target.Chunk, target.Row);
            if (!moved.IsNull)
            {
                // As the world's despawn does: the moved row's entity is recorded where it is now, and data arrived in
                // that chunk, so every column's Changed tick moves to the current tick.
                entities.Move((int)moved.Index, target.Chunk, target.Row);
                archetype.Chunks.GetChanged(target.Chunk).Fill(tick);
                MovedRowCount++;
            }
        }
    }

    /// <summary>Grows the scratch to hold at least <paramref name="count"/> targets; its contents aren't kept.</summary>
    private void Reserve(int count)
    {
        if (count <= _capacity)
        {
            return;
        }

        int capacity = Math.Max(count, 2 * _capacity);
        // Sound: the block holds capacity targets, aligned to 4 bytes, the alignment of Target's int fields.
        var targets = (Target*)_allocator.Allocate((nuint)capacity * (nuint)sizeof(Target), sizeof(int));
        Dispose();
        _targets = targets;
        _capacity = capacity;
    }

    /// <summary>A gathered row, ordered by archetype ascending, then chunk and row descending.</summary>
    private readonly struct Target(int archetype, int chunk, int row) : IComparable<Target>
    {
        public readonly int Archetype = archetype;
        public readonly int Chunk = chunk;
        public readonly int Row = row;

        public int CompareTo(Target other) =>
            Archetype != other.Archetype ? Archetype.CompareTo(other.Archetype)
            : Chunk != other.Chunk ? other.Chunk.CompareTo(Chunk)
            : other.Row.CompareTo(Row);
    }
}
