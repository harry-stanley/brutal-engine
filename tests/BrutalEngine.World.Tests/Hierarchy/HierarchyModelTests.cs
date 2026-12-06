using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Commands;
using BrutalEngine.World.Tests.Entities;
using CsCheck;
using Xunit;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary>
/// The command-buffer model of the world's entity tests, extended with the hierarchy: random direct and buffered
/// spawns, despawns, <c>SetParent</c> and <c>ClearParent</c>, played back and cleared in any order, against a reference
/// that shares no code with the world. Despawns there are recursive (children before parents, in children order, the
/// entity leaving its parent's list), and playback skips dead entities, throws for pending ones and for refused parent
/// changes, keeping the records before them.
/// </summary>
public sealed class HierarchyModelTests
{
    private const int BufferCount = 2;
    private const int Steps = 200;
    private const int Samples = 40;
    private const int MaxDepth = 3;

    /// <summary>
    /// Forty sequences of 200 steps from a pinned PCG stream and seed, each run with batched and with record-by-record
    /// playback. After every step the world's slots, generations, live and pending entities, values, parents and
    /// children lists (in order), playback skip counts and failures match the model, and the two runs agree on every
    /// entity's archetype and on each archetype's rows and chunks. Together the sequences reach each of these paths: a
    /// direct and a buffered despawn of a family, a despawn record whose target an earlier despawn in the same playback
    /// took as a descendant, buffered parent changes applied, a parent change refused at playback, a pending entity, an
    /// archetype in its second chunk (every entity carries a wide ballast component, so chunks hold few rows), and a
    /// playback whose batched despawn run ran and that freed a chunk.
    /// </summary>
    [Fact]
    public void WithBuffers_MatchModel()
    {
        Gen<(int Op, int Pick)[]> gen = Gen.Select(Gen.Int[0, 99], Gen.Int[0, int.MaxValue]).Array[Steps];
        PCG pcg = new(stream: 1, seed: 349);
        Coverage reached = new();
        for (int sample = 0; sample < Samples; sample++)
        {
            (int Op, int Pick)[] steps = gen.Generate(pcg, null, out _);
            List<string> batched = Run(steps, batching: true, reached);
            List<string> recordByRecord = Run(steps, batching: false, reached);
            for (int s = 0; s < steps.Length; s++)
            {
                Assert.True(batched[s] == recordByRecord[s], $"sample {sample}, step {s + 1}: batched {batched[s]}, record by record {recordByRecord[s]}");
            }
        }

        Assert.True(reached.All, reached.ToString());
    }

    // Runs the steps against the model and returns, per step, where each alive entity is stored.
    private static List<string> Run((int Op, int Pick)[] steps, bool batching, Coverage reached)
    {
        List<string> locations = [];
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (EcsWorld world = HierarchyTestSupport.NewWorld(tracking, MaxDepth))
        {
            var buffers = new CommandBuffer[BufferCount];
            try
            {
                for (int b = 0; b < BufferCount; b++)
                {
                    buffers[b] = new CommandBuffer(world) { BatchingEnabled = batching };
                }

                // Forty-eight entities, then parent changes between them, so a child archetype starts past its first chunk.
                Model model = new(BufferCount);
                for (int i = 0; i < 16; i++)
                {
                    RunStep(world, buffers, model, (0, 2), 0, reached);
                }

                for (int i = 0; i < 32; i++)
                {
                    RunStep(world, buffers, model, (20, (i * 7919) + 13), 0, reached);
                }

                AssertMatches(world, model, buffers, $"warm-up, batching {batching}");
                for (int s = 0; s < steps.Length; s++)
                {
                    int chunks = ChunkTotal(world);
                    int runs = DespawnRuns(buffers);
                    RunStep(world, buffers, model, steps[s], s + 1, reached);

                    // Only a playback whose batched despawn run ran counts, not one that freed a chunk by a parent change.
                    reached.ChunkFreed |= DespawnRuns(buffers) > runs && ChunkTotal(world) < chunks;
                    AssertMatches(world, model, buffers, $"step {s + 1} {steps[s]}, batching {batching}");
                    locations.Add(Locations(world, model, reached));
                }
            }
            finally
            {
                foreach (CommandBuffer? buffer in buffers)
                {
                    buffer?.Dispose();
                }
            }
        }

        tracking.ThrowIfLeaks();
        return locations;
    }

    // Each alive entity's archetype, in slot order, then each archetype's row and chunk counts. Rows themselves aren't
    // compared: a batched run removes its rows sorted by row, descending, so the rows left behind can sit in a different
    // order than record-by-record removal leaves them.
    private static string Locations(EcsWorld world, Model model, Coverage reached)
    {
        StringBuilder text = new();
        foreach (Entity entity in model.Alive.Keys.OrderBy(entity => entity.Index))
        {
            text.Append(CultureInfo.InvariantCulture, $"{entity.Index}:{world.Entities.Validate(entity).Archetype} ");
        }

        for (int i = 0; i < world.ArchetypeCount; i++)
        {
            Archetype archetype = world.Archetypes[i];
            text.Append(CultureInfo.InvariantCulture, $"| {i}: {archetype.RowCount} rows in {archetype.Chunks.ChunkCount} ");
            reached.SecondChunk |= archetype.Chunks.ChunkCount > 1;
        }

        return text.ToString();
    }

    private static int ChunkTotal(EcsWorld world)
    {
        int chunks = 0;
        for (int i = 0; i < world.ArchetypeCount; i++)
        {
            chunks += world.Archetypes[i].Chunks.ChunkCount;
        }

        return chunks;
    }

    // The batched despawn runs the buffers have played back: only batched playback makes them.
    private static int DespawnRuns(CommandBuffer[] buffers)
    {
        int runs = 0;
        foreach (CommandBuffer buffer in buffers)
        {
            runs += buffer.DespawnRun.RunCount;
        }

        return runs;
    }

    private static void RunStep(EcsWorld world, CommandBuffer[] buffers, Model model, (int Op, int Pick) step, int health, Coverage reached)
    {
        int pick = step.Pick;
        int b = pick % BufferCount;
        Entity alive = model.Alive.Count > 0 ? model.Alive.Keys.ElementAt(pick / 7 % model.Alive.Count) : Entity.Null;
        Entity other = model.Alive.Count > 0 ? model.Alive.Keys.ElementAt(pick / 13 % model.Alive.Count) : Entity.Null;
        if (step.Op is >= 14 and < 38 && alive.IsNull)
        {
            // A direct change with no alive entity: nothing to do.
            return;
        }

        switch (step.Op)
        {
            case < 14:
                // One to three entities, so archetypes outgrow their first chunk.
                for (int i = 0; i <= pick % 3; i++)
                {
                    Assert.Equal(model.Spawn(health), world.Spawn(new Health(health), default(Ballast)));
                }

                break;
            case < 20:
                world.Despawn(alive);
                reached.DirectFamily |= model.Despawn(alive) > 1;
                break;
            case < 34:
                string? refusal = model.Refusal(alive, other, MaxDepth);
                if (refusal is null)
                {
                    world.SetParent(alive, other);
                    model.SetParent(alive, other);
                }
                else
                {
                    Assert.Contains(refusal, Assert.Throws<InvalidOperationException>(() => world.SetParent(alive, other)).Message, StringComparison.Ordinal);
                }

                break;
            case < 38:
                world.ClearParent(alive);
                model.Detach(alive);
                break;
            case < 50:
                Assert.Equal(model.RecordSpawn(b, health), buffers[b].Spawn(new Health(health), default(Ballast)));
                break;
            case < 62:
                // One to three despawns in a row, so batched playback often gathers several families into one run. The
                // last of two or three is often the child parented last, usually its archetype's last row, which then fills a row
                // gathered before it.
                for (int i = 0, p = pick; i <= pick % 3; i++, p /= 17)
                {
                    Entity target = i > 0 && i == pick % 3 && pick / 5 % 2 == 0 ? model.LastChild : PickAny(model, p);
                    Record(buffers[b], model, b, Op.Despawn, target.IsNull ? PickAny(model, p) : target, Entity.Null);
                }

                break;
            case < 78:
                Record(buffers[b], model, b, Op.SetParent, PickAny(model, pick), PickAny(model, pick / 11));
                break;
            case < 84:
                Record(buffers[b], model, b, Op.ClearParent, PickAny(model, pick), Entity.Null);
                break;
            case < 96:
                Playback(buffers[b], model, b, reached);
                break;
            default:
                buffers[b].Clear();
                model.Clear(b);
                break;
        }
    }

    private static void Record(CommandBuffer buffer, Model model, int b, Op op, Entity target, Entity other)
    {
        if (target.IsNull || (op == Op.SetParent && other.IsNull))
        {
            return;
        }

        switch (op)
        {
            case Op.Despawn:
                buffer.Despawn(target);
                break;
            case Op.SetParent:
                buffer.SetParent(target, other);
                break;
            default:
                buffer.ClearParent(target);
                break;
        }

        model.Record(b, op, target, other);
    }

    private static void Playback(CommandBuffer buffer, Model model, int b, Coverage reached)
    {
        PlaybackResult expected = model.Playback(b, MaxDepth);
        Exception? thrown = Xunit.Record.Exception(buffer.Playback);
        if (expected.Failure is null)
        {
            Assert.Null(thrown);
        }
        else
        {
            Assert.Contains(expected.Failure, Assert.IsType<InvalidOperationException>(thrown).Message, StringComparison.Ordinal);
        }

        Assert.Equal(expected.Skipped, buffer.LastPlaybackSkippedCount);
        reached.BufferedFamily |= expected.Family;
        reached.Deduped |= expected.Deduped;
        reached.ParentChanged |= expected.ParentChanged;
        reached.Refused |= expected.Failure is not null && expected.Failure != "pending";
        reached.Pending |= expected.Failure == "pending";
    }

    // Alive (6 in 10), pending (3 in 10) or dead (1 in 10); another kind when the chosen one is empty.
    private static Entity PickAny(Model model, int pick)
    {
        IReadOnlyCollection<Entity>[] pools = [model.Alive.Keys, model.Pending.Keys, model.Dead];
        int kind = pick / 3 % 10;
        int first = kind < 6 ? 0 : kind < 9 ? 1 : 2;
        for (int i = 0; i < pools.Length; i++)
        {
            IReadOnlyCollection<Entity> pool = pools[(first + i) % pools.Length];
            if (pool.Count > 0)
            {
                return pool.ElementAt(pick / 17 % pool.Count);
            }
        }

        return Entity.Null;
    }

    private static void AssertMatches(EcsWorld world, Model model, CommandBuffer[] buffers, string where)
    {
        Assert.True(world.EntityCount == model.Alive.Count, $"{where}: {world.EntityCount} alive, model {model.Alive.Count}");
        int rows = 0;
        for (int i = 0; i < world.ArchetypeCount; i++)
        {
            rows += world.Archetypes[i].RowCount;
        }

        Assert.True(rows == model.Alive.Count, $"{where}: the archetypes hold {rows} rows, model {model.Alive.Count} entities");
        Assert.True(CommandTestSupport.PendingCount(world) == model.Pending.Count, $"{where}: pending differs");
        Assert.True(world.Entities.SlotCount == model.SlotCount, $"{where}: slot count differs");
        for (int i = 0; i < model.SlotCount; i++)
        {
            var entity = new Entity((uint)i, model.Generation(i));
            Assert.True(
                CommandTestSupport.SlotGeneration(world, entity) == entity.Generation
                    && world.IsAlive(entity) == model.Alive.ContainsKey(entity)
                    && world.IsPending(entity) == model.Pending.ContainsKey(entity),
                $"{where}: slot {i} differs from model {entity}");
        }

        foreach ((Entity entity, int seed) in model.Alive)
        {
            Entity[] children = model.ChildrenOf.TryGetValue(entity, out List<Entity>? list) ? [.. list] : [];
            Entity parent = model.ParentOf.GetValueOrDefault(entity);
            Assert.True(world.Get<Health>(entity).Value == seed, $"{where}: {entity}'s value differs");
            Assert.True(world.TryGet(entity, out Parent p) ? p.Value == parent : parent.IsNull, $"{where}: {entity}'s parent differs");
            Assert.True(world.GetChildren(entity).SequenceEqual(children), $"{where}: {entity}'s children differ");
            Assert.True(world.Has<Children>(entity) == children.Length > 0, $"{where}: {entity}'s Children differs");
        }

        for (int b = 0; b < buffers.Length; b++)
        {
            Assert.True(buffers[b].CommandCount == model.CommandCount(b), $"{where}: buffer {b}'s command count differs");
        }
    }

    private enum Op
    {
        Spawn,
        Despawn,
        SetParent,
        ClearParent,
    }

    /// <summary>What one modelled playback did.</summary>
    private struct PlaybackResult
    {
        public int Skipped;
        public string? Failure;
        public bool Family;
        public bool Deduped;
        public bool ParentChanged;
    }

    /// <summary>
    /// The reference: slot generations and a first-in, first-out free queue, alive entities with their value, pending
    /// entities, a parent map and ordered child lists, and each buffer's commands.
    /// </summary>
    private sealed class Model(int bufferCount)
    {
        private readonly List<uint> _generations = [];
        private readonly Queue<int> _free = new();
        private readonly List<Command>[] _buffers = [.. Enumerable.Range(0, bufferCount).Select(_ => new List<Command>())];
        private readonly HashSet<Entity> _despawnedAsDescendant = [];
        private Entity _lastParented;

        public Dictionary<Entity, int> Alive { get; } = [];

        public Dictionary<Entity, int> Pending { get; } = [];

        public List<Entity> Dead { get; } = [];

        public Dictionary<Entity, Entity> ParentOf { get; } = [];

        public Dictionary<Entity, List<Entity>> ChildrenOf { get; } = [];

        public int SlotCount => _generations.Count;

        // The child given a parent last, if it still has one; Entity.Null otherwise.
        public Entity LastChild => ParentOf.ContainsKey(_lastParented) ? _lastParented : Entity.Null;

        public uint Generation(int index) => _generations[index];

        public int CommandCount(int buffer) => _buffers[buffer].Count;

        public Entity Spawn(int seed)
        {
            Entity entity = TakeSlot();
            Alive.Add(entity, seed);
            return entity;
        }

        public Entity RecordSpawn(int buffer, int seed)
        {
            Entity entity = TakeSlot();
            Pending.Add(entity, seed);
            _buffers[buffer].Add(new Command(Op.Spawn, entity, Entity.Null));
            return entity;
        }

        public void Record(int buffer, Op op, Entity target, Entity other) => _buffers[buffer].Add(new Command(op, target, other));

        /// <summary>Despawns an alive entity and its descendants; returns how many went.</summary>
        public int Despawn(Entity entity)
        {
            Detach(entity);
            return Kill(entity);
        }

        public void Detach(Entity child)
        {
            if (ParentOf.Remove(child, out Entity parent))
            {
                List<Entity> list = ChildrenOf[parent];
                _ = list.Remove(child);
                if (list.Count == 0)
                {
                    _ = ChildrenOf.Remove(parent);
                }
            }
        }

        public void SetParent(Entity child, Entity parent)
        {
            if (ParentOf.TryGetValue(child, out Entity current) && current == parent)
            {
                return;
            }

            Detach(child);
            ParentOf[child] = parent;
            _lastParented = child;
            if (!ChildrenOf.TryGetValue(parent, out List<Entity>? list))
            {
                list = [];
                ChildrenOf[parent] = list;
            }

            list.Add(child);
        }

        // Why the change is refused, as the message's distinguishing text, or null if it is allowed.
        public string? Refusal(Entity child, Entity parent, int maxDepth)
        {
            if (child == parent)
            {
                return "can't be its own parent";
            }

            if (ParentOf.TryGetValue(child, out Entity current) && current == parent)
            {
                return null;
            }

            for (Entity node = parent; ParentOf.TryGetValue(node, out Entity up); node = up)
            {
                if (up == child)
                {
                    return "is a descendant of";
                }
            }

            return Depth(parent) + 1 + Height(child) > maxDepth ? "deeper than" : null;
        }

        public PlaybackResult Playback(int buffer, int maxDepth)
        {
            List<Command> commands = _buffers[buffer];
            PlaybackResult result = default;
            _despawnedAsDescendant.Clear();
            for (int i = 0; i < commands.Count && result.Failure is null; i++)
            {
                Command command = commands[i];
                if (command.Op == Op.Spawn)
                {
                    _ = Pending.Remove(command.Target, out int seed);
                    Alive.Add(command.Target, seed);
                    continue;
                }

                result.Failure = Pending.ContainsKey(command.Target) ? "pending" : null;
                if (result.Failure is null && !Alive.ContainsKey(command.Target))
                {
                    result.Skipped++;
                    result.Deduped |= command.Op == Op.Despawn && _despawnedAsDescendant.Contains(command.Target);
                    continue;
                }

                if (result.Failure is null)
                {
                    Apply(command, maxDepth, ref result);
                }

                if (result.Failure is not null)
                {
                    ReleaseReservations(commands, i);
                }
            }

            commands.Clear();
            return result;
        }

        public void Clear(int buffer)
        {
            ReleaseReservations(_buffers[buffer], 0);
            _buffers[buffer].Clear();
        }

        private void Apply(Command command, int maxDepth, ref PlaybackResult result)
        {
            switch (command.Op)
            {
                case Op.Despawn:
                    Detach(command.Target);
                    result.Family |= Kill(command.Target) > 1;
                    break;
                case Op.ClearParent:
                    result.ParentChanged |= ParentOf.ContainsKey(command.Target);
                    Detach(command.Target);
                    break;
                default:
                    if (Pending.ContainsKey(command.Other))
                    {
                        result.Failure = "pending";
                    }
                    else if (!Alive.ContainsKey(command.Other))
                    {
                        result.Skipped++;
                    }
                    else
                    {
                        result.Failure = Refusal(command.Target, command.Other, maxDepth);
                        if (result.Failure is null)
                        {
                            result.ParentChanged = true;
                            SetParent(command.Target, command.Other);
                        }
                    }

                    break;
            }
        }

        // Frees the entity after its descendants, children in list order; returns how many went.
        private int Kill(Entity entity, bool root = true)
        {
            int count = 1;
            if (ChildrenOf.Remove(entity, out List<Entity>? children))
            {
                foreach (Entity child in children)
                {
                    _ = ParentOf.Remove(child);
                    count += Kill(child, root: false);
                }
            }

            if (!root)
            {
                _ = _despawnedAsDescendant.Add(entity);
            }

            _ = Alive.Remove(entity);
            Release(entity);
            return count;
        }

        private int Depth(Entity entity) => ParentOf.TryGetValue(entity, out Entity up) ? 1 + Depth(up) : 0;

        private int Height(Entity entity) =>
            ChildrenOf.TryGetValue(entity, out List<Entity>? list) ? list.Max(child => 1 + Height(child)) : 0;

        private void ReleaseReservations(List<Command> commands, int from)
        {
            for (int i = from; i < commands.Count; i++)
            {
                if (commands[i].Op == Op.Spawn && Pending.Remove(commands[i].Target))
                {
                    Release(commands[i].Target);
                }
            }
        }

        private Entity TakeSlot()
        {
            if (!_free.TryDequeue(out int index))
            {
                index = _generations.Count;
                _generations.Add(1);
            }

            return new Entity((uint)index, _generations[index]);
        }

        private void Release(Entity entity)
        {
            Dead.Add(entity);
            _generations[(int)entity.Index]++;
            _free.Enqueue((int)entity.Index);
        }

        private readonly record struct Command(Op Op, Entity Target, Entity Other);
    }

    /// <summary>A wide tag-free component every entity carries, so an archetype's chunk holds sixteen or seventeen rows.</summary>
    [InlineArray(118)]
    private struct Ballast : IComponent
    {
        private long _element;

        public static ComponentInfo Info { get; } = EntityComponents.InfoFor(typeof(Ballast).FullName!);
    }

    /// <summary>Which guarded paths the sequences reached.</summary>
    private sealed class Coverage
    {
        public bool DirectFamily { get; set; }

        public bool BufferedFamily { get; set; }

        public bool Deduped { get; set; }

        public bool ParentChanged { get; set; }

        public bool Refused { get; set; }

        public bool Pending { get; set; }

        public bool SecondChunk { get; set; }

        public bool ChunkFreed { get; set; }

        public bool All => DirectFamily && BufferedFamily && Deduped && ParentChanged && Refused && Pending && SecondChunk && ChunkFreed;

        public override string ToString() =>
            $"direct family {DirectFamily}, buffered family {BufferedFamily}, deduped {Deduped}, parent changed {ParentChanged}, refused {Refused}, pending {Pending}, second chunk {SecondChunk}, chunk freed {ChunkFreed}";
    }
}
