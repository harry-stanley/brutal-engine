using System;
using System.Collections.Generic;
using System.Text;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Structural;
using Xunit;
using static BrutalEngine.World.Tests.Systems.ScheduleOrderingTests;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>
/// A seeded world run through a schedule twice gives the same world (docs/design/world.md, section 7, "Determinism",
/// and section 12): every component byte, chunk tick and entity-table record, after every frame. Eight systems change
/// structure and values directly and through their buffers, around a sync point; most pairs have no order between
/// them, so the result depends on how ties are broken, and one system's output depends on change detection.
/// </summary>
public sealed class DeterminismTests
{
    private const int Frames = 200;

    [Fact]
    public void SameSeed_ByteIdentical()
    {
        Outcome first = RunScenario(seed: 2024);
        Outcome second = RunScenario(seed: 2024);

        Assert.Equal(first.Final, second.Final);
        Assert.Equal(first.FrameHashes, second.FrameHashes);

        // The comparison sees the scenario: another seed gives another world, some archetype spans chunks after a frame
        // (so moves cross chunks), and the change filter yielded some of the rows its query matches but not all.
        Outcome other = RunScenario(seed: 4202);
        Assert.NotEqual(first.Final, other.Final);
        Assert.True(first.MostChunks >= 2, $"No archetype got past one chunk after a frame ({first.MostChunks}).");
        Assert.InRange(first.WatchedRows, 1, first.MatchingRows - 1);
    }

    /// <summary>
    /// Builds a seeded world and schedule, runs it for <see cref="Frames"/> frames, and records a hash of the world after
    /// each frame plus a full snapshot at the end. Every random choice comes from a generator of the test's own per
    /// system, so the sequence depends only on the seed and on what each system sees.
    /// </summary>
    private static Outcome RunScenario(ulong seed)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        ulong[] hashes = new ulong[Frames];
        string final;
        int mostChunks = 0;
        Shared shared = new();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            StructuralSupport.RegisterInOrder(world);
            ulong state = seed;
            for (int i = 0; i < 200; i++)
            {
                int value = (int)(Next(ref state) % 1000);
                _ = i % 4 == 0 ? world.Spawn(new Health(value), new Position(value, 0)) : world.Spawn(new Position(0, value), new Payload(value));
            }

            Schedule schedule = new(world, ScheduleLabel.Update);
            for (int kind = 0; kind < ScenarioSystem.Names.Length; kind++)
            {
                // Insertion order differs from the names' order, so neither alone gives the run order.
                int index = (kind * 3) % ScenarioSystem.Names.Length;
                string name = ScenarioSystem.Names[index];
                schedule.Add(new ScenarioSystem(index, (seed * 31) + (ulong)index, shared), Options(name, after: index == 6 ? ["Sync"] : []));
            }

            schedule.AddSyncPoint(Options("Sync", after: ["Spawner"]));
            for (int frame = 0; frame < Frames; frame++)
            {
                schedule.Run(TimeSpan.FromMilliseconds(16));
                hashes[frame] = Fnv(Snapshot(world));
                for (int a = 0; a < world.ArchetypeCount; a++)
                {
                    mostChunks = Math.Max(mostChunks, world.Archetypes[a].Chunks.ChunkCount);
                }
            }

            final = Snapshot(world);
        }

        tracking.ThrowIfLeaks();
        return new Outcome(final, hashes, mostChunks, shared.WatchedRows, shared.MatchingRows);
    }

    /// <summary>
    /// The world's change tick and counts, every archetype's chunks (row counts, Changed and Added ticks, entity ids and
    /// column bytes, from <see cref="StructuralSupport.Dump"/>) and every entity-table record: generation, archetype,
    /// chunk and row, free, pending and retired slots included.
    /// </summary>
    private static string Snapshot(EcsWorld world)
    {
        Storage.EntityTable table = world.Entities;
        StringBuilder text = new();
        text.Append("tick=").Append(world.ChangeTick).Append(" slots=").Append(table.SlotCount).Append(" free=").Append(table.FreeCount)
            .Append(" pending=").Append(table.PendingCount).Append(" retired=").Append(table.RetiredCount).AppendLine();
        for (int i = 0; i < table.SlotCount; i++)
        {
            EntityRecord record = table.GetRecord(i);
            text.Append(record.Generation).Append(':').Append(record.Archetype).Append(':').Append(record.Chunk).Append(':').Append(record.Row).Append(';');
        }

        return text.AppendLine().Append(StructuralSupport.Dump(world)).ToString();
    }

    /// <summary>FNV-1a (64-bit) over the UTF-16 code units of <paramref name="text"/>.</summary>
    private static ulong Fnv(string text)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in text)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        return hash;
    }

    /// <summary>SplitMix64: a small generator whose sequence is fixed by its seed.</summary>
    private static ulong Next(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>What one run of the scenario produced.</summary>
    private sealed record Outcome(string Final, ulong[] FrameHashes, int MostChunks, int WatchedRows, int MatchingRows);

    /// <summary>What the scenario's systems share: the rows the change-filtered system's chunks held, and the rows its query matched.</summary>
    private sealed class Shared
    {
        public int WatchedRows { get; set; }

        public int MatchingRows { get; set; }
    }

    /// <summary>
    /// One of the scenario's eight systems, by kind: buffered spawns, buffered despawns, buffered structural adds and
    /// removes, direct writes to Position, direct writes to Health, buffered writes to Health computed from the current
    /// value, a Changed&lt;Health&gt; filter whose output lands in Payload, and an exclusive system making direct
    /// structural changes. Only the sync point (after Spawner) and Watcher (after it) are ordered.
    /// </summary>
    private sealed class ScenarioSystem(int kind, ulong seed, Shared shared) : ISystem
    {
        public static readonly string[] Names = ["Spawner", "Despawner", "Restructurer", "Mover", "Healer", "Damager", "Watcher", "Reaper"];

        private readonly List<Entity> _picked = [];
        private ulong _state = seed;
        private Query? _query;

        public void Configure(SystemBuilder builder)
        {
            _query = kind switch
            {
                0 => null,
                2 => builder.Query().Read<Position>().Build(),
                3 => builder.Query().Write<Position>().Build(),
                4 => builder.Query().Write<Health>().Build(),
                6 => builder.Query().Changed<Health>().Write<Payload>().Build(),
                _ => builder.Query().Read<Health>().Build(),
            };
            if (kind == 7)
            {
                _ = builder.Exclusive();
            }
        }

        public void Run(in SystemContext context)
        {
            switch (kind)
            {
                case 0:
                    Spawn(context.Commands);
                    break;
                case 3:
                    Move();
                    break;
                case 4:
                    Heal();
                    break;
                case 6:
                    Watch();
                    break;
                case 7:
                    Reap(context.World);
                    break;
                default:
                    Record(context.Commands);
                    break;
            }
        }

        private int Roll(int range) => (int)(Next(ref _state) % (ulong)range);

        private void Spawn(CommandBuffer commands)
        {
            for (int i = Roll(4); i > 0; i--)
            {
                int value = Roll(1000);
                _ = Roll(4) switch
                {
                    0 => commands.Spawn(new Health(value)),
                    1 => commands.Spawn(new Health(value), new Position(value, -value)),
                    2 => commands.Spawn(new Position(value, value), new Payload(value)),
                    _ => commands.Spawn(new Health(value), new Payload(value), default(Marker)),
                };
            }
        }

        // Despawner, Restructurer and Damager: commands chosen per entity of the query, in iteration order.
        private void Record(CommandBuffer commands)
        {
            foreach (ChunkView chunk in _query!)
            {
                ReadOnlySpan<Entity> entities = chunk.Entities;
                for (int row = 0; row < entities.Length; row++)
                {
                    int roll = Roll(100);
                    if (kind == 1 && roll < 3)
                    {
                        commands.Despawn(entities[row]);
                    }
                    else if (kind == 2)
                    {
                        Restructure(commands, entities[row], roll);
                    }
                    else if (kind == 5 && roll < 5)
                    {
                        commands.Set(entities[row], new Health((chunk.Read<Health>()[row].Value / 2) + roll));
                    }
                }
            }
        }

        private static void Restructure(CommandBuffer commands, Entity entity, int roll)
        {
            switch (roll)
            {
                case < 2:
                    commands.Set(entity, default(Marker));
                    break;
                case < 4:
                    commands.Remove<Marker>(entity);
                    break;
                case < 5:
                    commands.Remove<Payload>(entity);
                    break;
                case < 7:
                    commands.Set(entity, new Payload(roll));
                    break;
                case < 8:
                    commands.Set(entity, new Health(roll));
                    break;
                default:
                    break;
            }
        }

        private void Move()
        {
            foreach (ChunkView chunk in _query!)
            {
                foreach (ref Position position in chunk.Write<Position>())
                {
                    position.X += 1.5f;
                    position.Y = (position.Y * 0.5f) + position.X;
                }
            }
        }

        // Only on some frames, so the change-filtered system has frames with nothing new.
        private void Heal()
        {
            if (Roll(4) != 0)
            {
                return;
            }

            foreach (ChunkView chunk in _query!)
            {
                foreach (ref Health health in chunk.Write<Health>())
                {
                    health.Value = ((health.Value * 3) + 1) % 1_000_003;
                }
            }
        }

        private void Watch()
        {
            shared.MatchingRows += _query!.CountEntities();
            foreach (ChunkView chunk in _query)
            {
                shared.WatchedRows += chunk.Count;
                foreach (ref Payload payload in chunk.Write<Payload>())
                {
                    payload.Values[0] += chunk.Count;
                }
            }
        }

        // Direct structural calls, allowed in an exclusive system: picks first, so no call runs inside the loop.
        private void Reap(EcsWorld world)
        {
            _picked.Clear();
            foreach (ChunkView chunk in _query!)
            {
                foreach (Entity entity in chunk.Entities)
                {
                    if (Roll(100) < 4)
                    {
                        _picked.Add(entity);
                    }
                }
            }

            foreach (Entity entity in _picked)
            {
                if (Roll(2) == 0)
                {
                    world.Despawn(entity);
                }
                else
                {
                    _ = world.Remove<Health>(entity);
                }
            }

            if (Roll(2) == 0)
            {
                int value = Roll(1000);
                _ = world.Spawn(new Health(value), new Position(value, value));
            }
        }
    }
}
