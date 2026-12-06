using System;
using System.Runtime.CompilerServices;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World.Commands;

/// <summary>
/// Applies one command record to its world: the step a command buffer's playback takes per record
/// (docs/design/world.md, section 6, "Playback order").
/// </summary>
/// <remarks>
/// Each record's target is checked once. A spawn places its reserved entity in the archetype of its components,
/// resolved now, and a batch places each of its entities so, in order. Any other record skips a dead target (stale,
/// retired, or out of the world's table) and reports it, and throws for a target that is still pending, which another
/// buffer reserved and hasn't played back. The world's untyped entry points do the rest with the same steps as its
/// typed members. A set or remove of <see cref="Parent"/> is a buffered <c>SetParent</c> or <c>ClearParent</c>, the only
/// way a buffer records either, and goes through the hierarchy instead: a set's parent is checked as its target is.
/// Allocates no managed memory once the archetypes exist, except to throw.
/// </remarks>
internal static unsafe class Playback
{
    // The most components one spawn record holds: CommandBuffer.Spawn<T1, T2, T3, T4>.
    private const int MaxSpawnComponents = 4;

    /// <summary>Applies <paramref name="record"/> to <paramref name="world"/>.</summary>
    /// <param name="world">The world, checked by the caller and with its change tick advanced for this playback.</param>
    /// <param name="record">A committed record of a buffer of <paramref name="world"/>.</param>
    /// <returns><see langword="false"/> if the record's target, or the parent it names, was dead and the record was skipped.</returns>
    /// <exception cref="InvalidOperationException">
    /// The target, or the parent it names, is pending: reserved by another buffer that hasn't been played back. Or a
    /// parent change would make a cycle or too deep a hierarchy, or the world refused the change (an archetype row too
    /// wide for a chunk). Nothing of this record is applied.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The world's allocator failed. Nothing of this record is applied.</exception>
    public static bool Apply(EcsWorld world, CommandRecord* record)
    {
        // Sound: the payload directly follows the record's fixed part, inside the same committed record.
        byte* payload = (byte*)(record + 1);
        Entity target = record->Target;
        if (record->Op == CommandOp.Spawn)
        {
            Spawn(world, target, record->ComponentCount, payload);
            return true;
        }

        if (record->Op == CommandOp.SpawnBatch)
        {
            SpawnBatch(world, record->ComponentCount, payload);
            return true;
        }

        EntityTable entities = world.Entities;
        if (!entities.TryGetLocation(target, out EntityRecord location))
        {
            return entities.IsPending(target) ? throw PendingTarget(target) : false;
        }

        // Sound: a set or remove record holds exactly one entry, written by CommandBuffer, followed by its value.
        var entry = (CommandComponent*)payload;
        switch (record->Op)
        {
            case CommandOp.Despawn:
                world.DespawnAt(target, location);
                break;
            case CommandOp.Set when world.IsParentComponent(entry->Id):
                return SetParent(world, target, location, Unsafe.ReadUnaligned<Parent>(entry + 1).Value);
            case CommandOp.Set:
                world.SetBytes(target, location, new ComponentId(entry->Id), (byte*)(entry + 1));
                break;
            default:
                // CommandOp.Remove, the only other operation a buffer records.
                if (world.IsParentComponent(entry->Id))
                {
                    world.ClearParentAt(target, location);
                    break;
                }

                _ = world.RemoveById(target, location, new ComponentId(entry->Id));
                break;
        }

        return true;
    }

    /// <summary>The exception for a record whose target another buffer reserved and hasn't played back.</summary>
    /// <param name="target">The pending target.</param>
    /// <returns>The exception, naming the target, for the caller to throw.</returns>
    public static InvalidOperationException PendingTarget(Entity target) =>
        new($"{target} is pending: another command buffer reserved it and hasn't been played back. Play that buffer back first; this buffer's remaining commands were discarded.");

    /// <summary>Applies a buffered <c>SetParent</c> of an alive child; returns <see langword="false"/> for a dead parent.</summary>
    private static bool SetParent(EcsWorld world, Entity child, EntityRecord childRecord, Entity parent)
    {
        EntityTable entities = world.Entities;
        if (!entities.TryGetLocation(parent, out EntityRecord parentRecord))
        {
            return entities.IsPending(parent) ? throw PendingTarget(parent) : false;
        }

        world.SetParentAt(child, childRecord, parent, parentRecord, "CommandBuffer.Playback");
        return true;
    }

    /// <summary>Places a spawn record's reserved entity with the record's components.</summary>
    private static void Spawn(EcsWorld world, Entity entity, int componentCount, byte* payload)
    {
        Span<ComponentId> ids = stackalloc ComponentId[MaxSpawnComponents];
        Span<nint> values = stackalloc nint[MaxSpawnComponents];
        for (int i = 0; i < componentCount; i++)
        {
            // Sound: the record holds componentCount entries, each followed by its value padded to 8 bytes.
            var entry = (CommandComponent*)payload;
            ids[i] = new ComponentId(entry->Id);
            values[i] = (nint)(entry + 1);
            payload += CommandComponent.Size + CommandRecord.Align(entry->ValueBytes);
        }

        world.PlacePending(entity, ids[..componentCount], values[..componentCount]);
    }

    /// <summary>
    /// Places a batch record's reserved entities one at a time, in entity order, as the same number of spawn records
    /// would: the reference the batched playback of spawn runs must match.
    /// </summary>
    private static void SpawnBatch(EcsWorld world, int componentCount, byte* payload)
    {
        // Sound: a batch payload holds its count, its padding, that many entities, then componentCount columns, each an
        // entry followed by count values of entry->ValueBytes bytes, padded to 8 bytes.
        int count = *(int*)payload;
        var entities = (Entity*)(payload + CommandRecord.BatchHeaderSize);
        byte* column = (byte*)(entities + count);
        Span<ComponentId> ids = stackalloc ComponentId[MaxSpawnComponents];
        Span<nint> values = stackalloc nint[MaxSpawnComponents];
        Span<int> sizes = stackalloc int[MaxSpawnComponents];
        for (int i = 0; i < componentCount; i++)
        {
            var entry = (CommandComponent*)column;
            ids[i] = new ComponentId(entry->Id);
            sizes[i] = entry->ValueBytes;
            values[i] = (nint)(entry + 1);
            column = (byte*)(entry + 1) + CommandRecord.Align((long)count * entry->ValueBytes);
        }

        for (int e = 0; e < count; e++)
        {
            world.PlacePending(entities[e], ids[..componentCount], values[..componentCount]);
            for (int i = 0; i < componentCount; i++)
            {
                values[i] += sizes[i];
            }
        }
    }
}
