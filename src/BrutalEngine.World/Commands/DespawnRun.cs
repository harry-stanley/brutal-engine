using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World.Commands;

/// <summary>
/// Plays back a run of consecutive despawn records as one batch (docs/design/world.md, section 6, "Playback order"):
/// the targets and their descendants are resolved once into unmanaged scratch, with dead and duplicate targets
/// dropped, then their rows are removed sorted by archetype, then chunk and row descending.
/// </summary>
/// <remarks>
/// <para>
/// Each target is checked and freed in recording order as it is gathered, so a later duplicate finds it dead and is
/// skipped, and the freed slots are reused in the order record-by-record playback would reuse them. The rows go
/// afterwards, from the last row down: a swap-remove moves an archetype's last row, which is then never a row still to
/// be removed, so every gathered location stays valid and a removal moves a row only to keep a survivor. Only the rows
/// of survivors differ from record-by-record playback, the same way for a given buffer and world.
/// </para>
/// <para>
/// <b>The hierarchy</b> (docs/design/world.md, section 8). A target in the hierarchy leaves its parent's list first,
/// then its descendants are gathered and freed depth first, children before parents, and the target last, as the
/// world's despawn does; their children lists go back to the slab. A descendant recorded later is dead by then and is
/// skipped as a duplicate. Before a target whose parent moves (it is the parent's only child), or whose descendants
/// don't fit the scratch, the rows gathered so far are removed: a move must not meet a gathered row, and growing the
/// scratch doesn't keep it.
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
    private int _count;

    /// <summary>Creates a run with no scratch; the first run allocates it.</summary>
    /// <param name="allocator">The world's allocator. Not owned; must outlive the run.</param>
    public DespawnRun(INativeAllocator allocator) => _allocator = allocator;

    /// <summary>Test seam: the runs played back.</summary>
    internal int RunCount { get; private set; }

    /// <summary>Test seam: the removals that moved a surviving row into the hole they left.</summary>
    internal int MovedRowCount { get; private set; }

    /// <summary>Test seam: the entries the scratch holds before it grows. The engine never reads it.</summary>
    internal int Capacity => _capacity;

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
    /// <exception cref="OutOfMemoryException">
    /// The scratch couldn't grow to the run's length, or to a target's descendants, or the walk stack or the parent's
    /// move a target needs couldn't be provided. The targets before it are removed; it and the rest are not applied.
    /// </exception>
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
        _count = 0;
        try
        {
            while (offset < end)
            {
                // Sound: offset is the start of a committed despawn record of the run, measured above.
                var record = (CommandRecord*)stream.At(offset);
                Entity target = record->Target;
                offset += CommandRecord.Size + record->PayloadBytes;
                records--;
                if (!entities.TryGetLocation(target, out EntityRecord location))
                {
                    skipped += entities.IsPending(target) ? throw Playback.PendingTarget(target) : 1;
                    continue;
                }

                if (world.InHierarchy(location))
                {
                    GatherFamily(world, target, location, records);
                    continue;
                }

                // Sound: _count + records < _capacity: one entry per record to come at least is free (Reserve, GatherFamily).
                _targets[_count++] = new Target(location.Archetype, location.Chunk, location.Row);
                entities.Free((int)target.Index);
            }
        }
        finally
        {
            // The targets gathered are freed already, so their rows go even when a later target fails.
            Remove(world);
        }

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

    /// <summary>
    /// Gathers a target in the hierarchy and its descendants, after taking it out of its parent's list. The steps that
    /// can fail (the walk stack, the scratch, the parent's move) come before the target's first change.
    /// </summary>
    /// <param name="world">The world.</param>
    /// <param name="target">The target, alive.</param>
    /// <param name="location">Its record.</param>
    /// <param name="later">The records of the run after this one, each of which needs a free entry.</param>
    private void GatherFamily(EcsWorld world, Entity target, EntityRecord location, int later)
    {
        bool hasChildren = world.TryGetChildren(location, out Children list);
        int family = 1 + (hasChildren ? DescendantWalk.Measure(world, list) : 0);
        if (_count + family + later > _capacity || world.UnlinkMovesParent(location))
        {
            // Removing the gathered rows can move the target's row, or empty its chunk: read where it is now.
            Remove(world);
            Reserve(family + later);
            location = world.Entities.GetRecord((int)target.Index);
        }

        world.UnlinkFromParent(target, location);
        if (hasChildren)
        {
            DescendantWalk walk = new(world, list);
            while (walk.MoveNext(out Entity descendant))
            {
                Gather(world, descendant);
            }
        }

        Gather(world, target);
    }

    /// <summary>Gathers an alive entity's row, returning its children list to the slab, and frees its slot.</summary>
    private void Gather(EcsWorld world, Entity entity)
    {
        EntityTable entities = world.Entities;
        EntityRecord location = entities.GetRecord((int)entity.Index);
        world.ReturnChildren(location);

        // Sound: GatherFamily made room for the target's whole family and one entry per later record.
        _targets[_count++] = new Target(location.Archetype, location.Chunk, location.Row);
        entities.Free((int)entity.Index);
    }

    /// <summary>Removes the gathered rows, sorted so the last rows go first, and empties the scratch.</summary>
    private void Remove(EcsWorld world)
    {
        // Sound: _count <= _capacity targets were written at the start of the scratch, which holds _capacity of them.
        var targets = new Span<Target>(_targets, _count);
        _count = 0;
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
