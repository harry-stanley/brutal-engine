using System.Collections.Generic;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Structural;
using CsCheck;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// Batched playback gives the result that applying every record on its own gives: the same entities alive with the
/// same components and values, the same skipped count, the same slots freed in the same order, and every chunk's row
/// count and Added ticks. Only the rows of survivors may differ, and with them the Changed ticks of the chunks that
/// rows moved into (docs/design/world.md, section 6, "Playback order"). Two worlds record the same random command
/// mixes; one buffer batches, the other is the reference with batching off.
/// </summary>
public sealed class BatchingProperties
{
    private const int MaxSteps = 60;

    // Every sample starts with a run of three spawns with the same set, then a run of despawns with a duplicate target,
    // so every sample batches a spawn run and drops a duplicate despawn.
    private static readonly (int Kind, int A, int B)[] _prefix = [(0, 2, 1), (2, 0, 0), (2, 0, 0), (2, 1, 0)];

    [Fact]
    public void SameResultAsUnbatched()
    {
        Gen<(int Kind, int A, int B)[]> genSteps = Gen.Select(Gen.Int[0, 7], Gen.Int[0, 200], Gen.Int[0, 8]).Array[1, MaxSteps];
        genSteps.Sample(steps => Run([.. _prefix, .. steps]), iter: 150, threads: 1);
    }

    private static void Run((int Kind, int A, int B)[] steps)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld batched = EntityTestSupport.NewWorld(tracking))
        using (EcsWorld reference = EntityTestSupport.NewWorld(tracking))
        {
            using CommandBuffer fast = new(batched);
            using CommandBuffer slow = new(reference) { BatchingEnabled = false };
            List<Entity> known = [];
            for (int i = 0; i < 3; i++)
            {
                Entity entity = batched.Spawn(new Health(i), new Position(i, i));
                Assert.Equal(entity, reference.Spawn(new Health(i), new Position(i, i)));
                known.Add(entity);
            }

            int value = 0;
            foreach ((int kind, int a, int b) in steps)
            {
                if (kind == 7)
                {
                    PlayBoth(fast, slow, batched, reference, known);
                    continue;
                }

                int start = value;
                int count = known.Count;
                Record(fast, kind, a, b, known, ref value);
                value = start;
                List<Entity> mirror = known.GetRange(0, count);
                Record(slow, kind, a, b, mirror, ref value);

                // Both worlds reserve the same handles, so every later command targets the same entity in both.
                Assert.Equal(known, mirror);
            }

            PlayBoth(fast, slow, batched, reference, known);
            Assert.True(fast.SpawnRun.CachedRecordCount > 0);
            Assert.True(fast.DespawnRun.RunCount > 0);
            Assert.Equal(0, slow.SpawnRun.RunCount);
            Assert.Equal(0, slow.DespawnRun.RunCount);
        }

        tracking.ThrowIfLeaks();
    }

    /// <summary>
    /// Records one step: a run of spawns with one set (kind 0), a batch (1), a despawn (2), a set (3), a removal (4), a
    /// spawn with no components (5), or a run of despawns (6) of known entities, alive, dead or duplicated.
    /// </summary>
    private static void Record(CommandBuffer buffer, int kind, int a, int b, List<Entity> known, ref int value)
    {
        switch (kind)
        {
            case 0:
                for (int i = 0; i <= a % 12; i++)
                {
                    known.Add(SpawnWithSet(buffer, b, value++));
                }

                break;
            case 1:
                SpawnBatchWithSet(buffer, b, 1 + (a % 70), known, ref value);
                break;
            case 2:
                buffer.Despawn(known[a % known.Count]);
                break;
            case 3:
                buffer.Set(known[a % known.Count], new Health(value++));
                break;
            case 4:
                if (b % 2 == 0)
                {
                    buffer.Remove<Health>(known[a % known.Count]);
                }
                else
                {
                    buffer.Remove<Position>(known[a % known.Count]);
                }

                break;
            case 5:
                known.Add(buffer.Spawn());
                break;
            default:
                for (int i = 0; i <= b; i++)
                {
                    buffer.Despawn(known[(a + (i * 7)) % known.Count]);
                }

                break;
        }
    }

    /// <summary>
    /// Spawns with set <paramref name="set"/>. Sets 1 and 2 are the same components in two orders; sets 6, 7 and 8 have
    /// the counts of sets 0, 1 and 3 with other components, so a run that merged by count alone would be caught.
    /// </summary>
    private static Entity SpawnWithSet(CommandBuffer buffer, int set, int value) => set switch
    {
        0 => buffer.Spawn(new Position(value, -value)),
        1 => buffer.Spawn(new Position(value, -value), new Health(value)),
        2 => buffer.Spawn(new Health(value), new Position(value, -value)),
        3 => buffer.Spawn(new Payload(value), new Health(value), default(Marker)),
        4 => buffer.Spawn(new Position(value, -value), new Health(value), default(Marker), new Payload(value)),
        6 => buffer.Spawn(new Health(value)),
        7 => buffer.Spawn(new Payload(value), new Health(value)),
        8 => buffer.Spawn(new Position(value, -value), new Health(value), default(Marker)),
        _ => buffer.Spawn(),
    };

    /// <summary>A batch of <paramref name="count"/> with the sets of <see cref="SpawnWithSet"/> (set 5 uses set 0's).</summary>
    private static void SpawnBatchWithSet(CommandBuffer buffer, int set, int count, List<Entity> known, ref int value)
    {
        var positions = new Position[count];
        var healths = new Health[count];
        var payloads = new Payload[count];
        var markers = new Marker[count];
        for (int i = 0; i < count; i++)
        {
            positions[i] = new Position(value, -value);
            healths[i] = new Health(value);
            payloads[i] = new Payload(value);
            value++;
        }

        var entities = new Entity[count];
        switch (set)
        {
            case 1:
                buffer.SpawnBatch<Position, Health>(positions, healths, entities);
                break;
            case 2:
                buffer.SpawnBatch<Health, Position>(healths, positions, entities);
                break;
            case 3:
                buffer.SpawnBatch<Payload, Health, Marker>(payloads, healths, markers, entities);
                break;
            case 4:
                buffer.SpawnBatch<Position, Health, Marker, Payload>(positions, healths, markers, payloads, entities);
                break;
            case 6:
                buffer.SpawnBatch<Health>(healths, entities);
                break;
            case 7:
                buffer.SpawnBatch<Payload, Health>(payloads, healths, entities);
                break;
            case 8:
                buffer.SpawnBatch<Position, Health, Marker>(positions, healths, markers, entities);
                break;
            default:
                buffer.SpawnBatch<Position>(positions, entities);
                break;
        }

        known.AddRange(entities);
    }

    private static void PlayBoth(CommandBuffer fast, CommandBuffer slow, EcsWorld batched, EcsWorld reference, List<Entity> known)
    {
        Assert.Equal(slow.CommandCount, fast.CommandCount);
        fast.Playback();
        slow.Playback();
        Assert.Equal(slow.LastPlaybackSkippedCount, fast.LastPlaybackSkippedCount);
        Assert.Equal(reference.EntityCount, batched.EntityCount);
        Assert.Equal(reference.ArchetypeCount, batched.ArchetypeCount);
        Assert.Equal(reference.ChunkCount, batched.ChunkCount);
        foreach (Entity entity in known)
        {
            Assert.Equal(reference.IsAlive(entity), batched.IsAlive(entity));
            Assert.False(batched.IsPending(entity));
            if (!reference.IsAlive(entity))
            {
                continue;
            }

            Assert.Equal(reference.Has<Position>(entity), batched.Has<Position>(entity));
            Assert.Equal(reference.Has<Health>(entity), batched.Has<Health>(entity));
            Assert.Equal(reference.Has<Payload>(entity), batched.Has<Payload>(entity));
            Assert.Equal(reference.Has<Marker>(entity), batched.Has<Marker>(entity));
            if (reference.TryGet(entity, out Position position))
            {
                Assert.True(EntityComponents.Same(position, batched.Get<Position>(entity)));
            }

            if (reference.TryGet(entity, out Health health))
            {
                Assert.Equal(health.Value, batched.Get<Health>(entity).Value);
            }

            if (reference.TryGet(entity, out Payload payload))
            {
                Assert.True(EntityComponents.Same(payload, batched.Get<Payload>(entity)));
            }

            // The same archetype. The row may differ: a despawn run removes rows from the last down, which moves
            // survivors to other rows than record-by-record playback does.
            Assert.True(reference.Entities.TryGetLocation(entity, out EntityRecord expected));
            Assert.True(batched.Entities.TryGetLocation(entity, out EntityRecord actual));
            Assert.Equal(expected.Archetype, actual.Archetype);
        }

        AssertSameChunks(batched, reference);
        StructuralSupport.AssertDense(batched);
    }

    /// <summary>
    /// Every archetype has the same chunks in both worlds: row counts and Added ticks. Rows are only ever appended to an
    /// archetype's last chunk, so where rows arrive doesn't depend on which survivors moved; Changed ticks do, because a
    /// moved row stamps the chunk it moved into.
    /// </summary>
    private static void AssertSameChunks(EcsWorld batched, EcsWorld reference)
    {
        for (int a = 0; a < reference.ArchetypeCount; a++)
        {
            ChunkTable expected = reference.Archetypes[a].Chunks;
            ChunkTable actual = batched.Archetypes[a].Chunks;
            Assert.Equal(expected.ChunkCount, actual.ChunkCount);
            for (int chunk = 0; chunk < expected.ChunkCount; chunk++)
            {
                Assert.Equal(expected.GetCount(chunk), actual.GetCount(chunk));
                Assert.Equal(expected.GetAdded(chunk).ToArray(), actual.GetAdded(chunk).ToArray());
            }
        }
    }
}
