using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Tests.Commands.Model;
using BrutalEngine.World.Tests.Entities;
using CsCheck;
using Xunit;
using static BrutalEngine.World.Tests.Commands.Model.BufferedWorldModel;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// Random sequences of direct changes and of spawns, despawns, sets and removes recorded into three interleaved command
/// buffers, played back and cleared in any order, against <see cref="BufferedWorldModel"/>. Targets are alive, pending
/// in the recording buffer or another one, or dead. After every playback and clear, and once the buffers are disposed,
/// the world's slots, generations, live and pending entities, components and values match the model.
/// </summary>
public sealed class CommandBufferModelTests
{
    private const int BufferCount = 3;
    private const int MaxSteps = 160;

    // At least this many cases run; more run, in batches, only until every coverage guard has held.
    private const int MinCases = 1000;
    private const int MaxCases = 20_000;
    private const int Batch = 250;

    private static readonly Gen<Step[]> _sequences =
        Gen.Select(Gen.Int[0, 99], Gen.Int[0, int.MaxValue], (op, pick) => new Step(op, pick)).Array[1, MaxSteps];

    /// <summary>
    /// At least 1,000 random sequences match the model, and together they reach every guarded path: three buffers
    /// holding commands at one playback, a dead target skipped, a clear releasing reservations, a playback throwing for
    /// a target another buffer holds, and a command applied to an entity that was pending when it was recorded.
    /// CsCheck shrinks a failing sequence and prints its seed.
    /// </summary>
    [Fact]
    public void RandomSequences_MatchModel()
    {
        Coverage reached = new();
        int cases = 0;
        while (cases < MinCases || (!reached.All && cases < MaxCases))
        {
            _sequences.Sample(steps => reached.Merge(Run(steps)), iter: Batch, threads: 1);
            cases += Batch;
        }

        Assert.True(reached.All, $"{cases} sequences never reached: {reached}");
    }

    /// <summary>
    /// Each guard has a pinned seed whose sequence reaches it and matches the model, and the same seed gives the same
    /// sequence and the same outcome twice: the regression rows for the guards, and the determinism check.
    /// </summary>
    [Theory]
    [InlineData(nameof(Coverage.Interleaved), "5v0j58r9XO91")]
    [InlineData(nameof(Coverage.DeadSkipped), "5YFpPMoAowE1")]
    [InlineData(nameof(Coverage.ClearReleased), "0Zm0pWTMPaJ1")]
    [InlineData(nameof(Coverage.PendingElsewhere), "atmGEPuTVZ07")]
    [InlineData(nameof(Coverage.AppliedToReserved), "fdN770_RHKV1")]
    public void PinnedSeed_ReachesGuardAndIsDeterministic(string guard, string seed)
    {
        Step[] steps = Check.Single(_sequences, candidate => Run(candidate).Reached(guard), seed);
        Step[] again = Check.Single(_sequences, _ => true, seed);

        Assert.Equal(steps, again);
        Assert.Equal(Run(steps).Trace, Run(again).Trace);
    }

    private static Coverage Run(Step[] steps)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        Coverage coverage = new();
        using (EcsWorld world = EntityTestSupport.NewWorld(tracking))
        {
            var buffers = new CommandBuffer[BufferCount];
            try
            {
                for (int b = 0; b < BufferCount; b++)
                {
                    buffers[b] = new CommandBuffer(world);
                }

                BufferedWorldModel model = new(BufferCount);
                for (int s = 0; s < steps.Length; s++)
                {
                    RunStep(world, buffers, model, coverage, steps[s], seed: s + 1);
                }

                for (int b = 0; b < BufferCount; b++)
                {
                    buffers[b].Dispose();
                    _ = model.Clear(b);
                }

                AssertMatches(world, model, buffers: [], "after the buffers were disposed");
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
        return coverage;
    }

    private static void RunStep(EcsWorld world, CommandBuffer[] buffers, BufferedWorldModel model, Coverage coverage, Step step, int seed)
    {
        int pick = step.Pick;
        int b = pick % BufferCount;
        int bit = 1 << (pick / BufferCount % 4);
        int mask = pick / BufferCount % 16;
        int index = pick / 48;
        string where = $"step {seed} ({step})";
        switch (step.Op)
        {
            case < 10:
                Entity spawned = SetBits(world, world.Spawn(), mask, seed);
                Assert.True(spawned == model.Spawn(mask, seed), $"{where}: spawned {spawned}");
                break;
            case < 27:
                if (model.Alive.Count > 0)
                {
                    DirectChange(world, model, step.Op, model.Alive.Keys.ElementAt(index % model.Alive.Count), bit, seed, where);
                }

                break;
            case < 29:
                if (model.Pending.Count > 0)
                {
                    DirectOnPendingThrows(world, model.Pending.Keys.ElementAt(index % model.Pending.Count), pick, where);
                }

                break;
            case < 49:
                Entity reserved = BufferSpawn(buffers[b], mask, seed);
                Assert.True(reserved == model.RecordSpawn(b, mask, seed), $"{where}: reserved {reserved}");
                break;
            case < 81:
                Entity target = PickTarget(model, pick / 7 % 10, index);
                if (!target.IsNull)
                {
                    RecordCommand(buffers[b], model, b, step.Op, target, bit, seed);
                }

                break;
            case < 94:
                Playback(world, buffers, model, coverage, b, where);
                break;
            default:
                int released = model.Clear(b);
                buffers[b].Clear();
                coverage.ClearReleased |= released > 0;
                AssertMatches(world, model, buffers, $"{where}, after clearing buffer {b}");
                break;
        }
    }

    // Despawn (op 10 to 14), set (15 to 21) or remove (22 to 26) an alive entity directly.
    private static void DirectChange(EcsWorld world, BufferedWorldModel model, int op, Entity entity, int bit, int seed, string where)
    {
        if (op < 15)
        {
            world.Despawn(entity);
            model.Despawn(entity);
        }
        else if (op < 22)
        {
            _ = SetBits(world, entity, bit, seed);
            model.Set(entity, bit, seed);
        }
        else
        {
            bool removed = RemoveBit(world, entity, bit);
            Assert.True(removed == model.Remove(entity, bit), $"{where}: removing {bit} from {entity} returned {removed}");
        }
    }

    // A pending entity is misuse for the world's direct structural members.
    private static void DirectOnPendingThrows(EcsWorld world, Entity pending, int pick, string where)
    {
        Action direct = (pick % 3) switch
        {
            0 => () => world.Despawn(pending),
            1 => () => world.Set(pending, NewHealth(1)),
            _ => () => world.Remove<Position>(pending),
        };
        Exception? thrown = Record.Exception(direct);
        Assert.True(
            thrown is InvalidOperationException && thrown.Message.Contains("pending", StringComparison.Ordinal),
            $"{where}: a direct change of pending {pending} threw {thrown}");
    }

    // Record a despawn (op 49 to 58), set (59 to 72) or remove (73 to 80) of any entity.
    private static void RecordCommand(CommandBuffer buffer, BufferedWorldModel model, int b, int op, Entity target, int bit, int seed)
    {
        if (op < 59)
        {
            buffer.Despawn(target);
            model.Record(b, Op.Despawn, target, bit, seed);
        }
        else if (op < 73)
        {
            BufferSet(buffer, target, bit, seed);
            model.Record(b, Op.Set, target, bit, seed);
        }
        else
        {
            BufferRemove(buffer, target, bit);
            model.Record(b, Op.Remove, target, bit, seed);
        }
    }

    // Alive (6 in 10), pending in any buffer (3 in 10) or dead (1 in 10); another kind when the chosen one is empty.
    private static Entity PickTarget(BufferedWorldModel model, int kind, int index)
    {
        IReadOnlyCollection<Entity>[] pools = [model.Alive.Keys, model.Pending.Keys, model.Dead];
        int first = kind < 6 ? 0 : kind < 9 ? 1 : 2;
        for (int i = 0; i < pools.Length; i++)
        {
            IReadOnlyCollection<Entity> pool = pools[(first + i) % pools.Length];
            if (pool.Count > 0)
            {
                return pool.ElementAt(index % pool.Count);
            }
        }

        return Entity.Null;
    }

    private static void Playback(EcsWorld world, CommandBuffer[] buffers, BufferedWorldModel model, Coverage coverage, int b, string where)
    {
        bool interleaved = true;
        for (int i = 0; i < BufferCount; i++)
        {
            interleaved &= model.CommandCount(i) > 0;
        }

        PlaybackResult expected = model.Playback(b);
        Exception? thrown = Record.Exception(buffers[b].Playback);
        where = $"{where}, after playing back buffer {b}";
        Assert.True(
            expected.Throws
                ? thrown is InvalidOperationException e && e.Message.Contains("pending", StringComparison.Ordinal)
                : thrown is null,
            $"{where}: expected {(expected.Throws ? "a pending-target failure" : "no exception")}, got {thrown}");
        Assert.True(expected.Skipped == buffers[b].LastPlaybackSkippedCount, $"{where}: skipped {buffers[b].LastPlaybackSkippedCount}, model {expected.Skipped}");
        coverage.Interleaved |= interleaved;
        coverage.DeadSkipped |= expected.Skipped > 0;
        coverage.PendingElsewhere |= expected.Throws;
        coverage.AppliedToReserved |= expected.AppliedToReserved;
        coverage.Trace = unchecked((coverage.Trace * 1_000_003) + (expected.Skipped * 4099) + (world.EntityCount * 2) + (thrown is null ? 1 : 0));
        AssertMatches(world, model, buffers, where);
    }

    /// <summary>
    /// The world's entity and pending counts, every slot's generation and state, each alive entity's components and
    /// values, and each buffer's command count match the model.
    /// </summary>
    private static void AssertMatches(EcsWorld world, BufferedWorldModel model, CommandBuffer[] buffers, string where)
    {
        Assert.True(world.EntityCount == model.Alive.Count, $"{where}: {world.EntityCount} alive, model {model.Alive.Count}");
        Assert.True(CommandTestSupport.PendingCount(world) == model.Pending.Count, $"{where}: {CommandTestSupport.PendingCount(world)} pending, model {model.Pending.Count}");
        Assert.True(world.Entities.SlotCount == model.SlotCount, $"{where}: {world.Entities.SlotCount} slots, model {model.SlotCount}");
        for (int i = 0; i < model.SlotCount; i++)
        {
            var entity = new Entity((uint)i, model.Generation(i));
            Assert.True(
                CommandTestSupport.SlotGeneration(world, entity) == entity.Generation
                    && world.IsAlive(entity) == model.Alive.ContainsKey(entity)
                    && world.IsPending(entity) == model.Pending.ContainsKey(entity),
                $"{where}: slot {i} has generation {CommandTestSupport.SlotGeneration(world, entity)}, alive {world.IsAlive(entity)}, pending {world.IsPending(entity)}; model {entity}, alive {model.Alive.ContainsKey(entity)}, pending {model.Pending.ContainsKey(entity)}");
        }

        foreach ((Entity entity, (int mask, int[] seeds)) in model.Alive)
        {
            Assert.True(ComponentsMatch(world, entity, mask, seeds), $"{where}: {entity} doesn't hold component set {mask} with seeds [{string.Join(", ", seeds)}]");
        }

        for (int b = 0; b < buffers.Length; b++)
        {
            Assert.True(buffers[b].CommandCount == model.CommandCount(b), $"{where}: buffer {b} holds {buffers[b].CommandCount} commands, model {model.CommandCount(b)}");
        }
    }

    private static bool ComponentsMatch(EcsWorld world, Entity entity, int mask, int[] seeds) =>
        world.Has<Position>(entity) == ((mask & PositionBit) != 0)
        && world.Has<Health>(entity) == ((mask & HealthBit) != 0)
        && world.Has<Payload>(entity) == ((mask & PayloadBit) != 0)
        && world.Has<Marker>(entity) == ((mask & MarkerBit) != 0)
        && ((mask & PositionBit) == 0 || EntityComponents.Same(world.Get<Position>(entity), NewPosition(seeds[0])))
        && ((mask & HealthBit) == 0 || EntityComponents.Same(world.Get<Health>(entity), NewHealth(seeds[1])))
        && ((mask & PayloadBit) == 0 || EntityComponents.Same(world.Get<Payload>(entity), new Payload(seeds[2])));

    /// <summary>Sets each component of <paramref name="mask"/> on an alive entity directly; returns the entity.</summary>
    private static Entity SetBits(EcsWorld world, Entity entity, int mask, int seed)
    {
        for (int bit = PositionBit; bit <= MarkerBit; bit <<= 1)
        {
            switch (mask & bit)
            {
                case PositionBit:
                    world.Set(entity, NewPosition(seed));
                    break;
                case HealthBit:
                    world.Set(entity, NewHealth(seed));
                    break;
                case PayloadBit:
                    world.Set(entity, new Payload(seed));
                    break;
                case MarkerBit:
                    world.Set(entity, default(Marker));
                    break;
            }
        }

        return entity;
    }

    private static bool RemoveBit(EcsWorld world, Entity entity, int bit) => bit switch
    {
        PositionBit => world.Remove<Position>(entity),
        HealthBit => world.Remove<Health>(entity),
        PayloadBit => world.Remove<Payload>(entity),
        _ => world.Remove<Marker>(entity),
    };

    // Every spawn overload, with the components in varied orders and the tag in each position.
    private static Entity BufferSpawn(CommandBuffer buffer, int mask, int seed) => mask switch
    {
        0 => buffer.Spawn(),
        1 => buffer.Spawn(NewPosition(seed)),
        2 => buffer.Spawn(NewHealth(seed)),
        3 => buffer.Spawn(NewPosition(seed), NewHealth(seed)),
        4 => buffer.Spawn(new Payload(seed)),
        5 => buffer.Spawn(new Payload(seed), NewPosition(seed)),
        6 => buffer.Spawn(NewHealth(seed), new Payload(seed)),
        7 => buffer.Spawn(new Payload(seed), NewHealth(seed), NewPosition(seed)),
        8 => buffer.Spawn(default(Marker)),
        9 => buffer.Spawn(NewPosition(seed), default(Marker)),
        10 => buffer.Spawn(default(Marker), NewHealth(seed)),
        11 => buffer.Spawn(NewHealth(seed), default(Marker), NewPosition(seed)),
        12 => buffer.Spawn(default(Marker), new Payload(seed)),
        13 => buffer.Spawn(new Payload(seed), NewPosition(seed), default(Marker)),
        14 => buffer.Spawn(new Payload(seed), default(Marker), NewHealth(seed)),
        _ => buffer.Spawn(NewHealth(seed), default(Marker), NewPosition(seed), new Payload(seed)),
    };

    private static void BufferSet(CommandBuffer buffer, Entity target, int bit, int seed)
    {
        switch (bit)
        {
            case PositionBit:
                buffer.Set(target, NewPosition(seed));
                break;
            case HealthBit:
                buffer.Set(target, NewHealth(seed));
                break;
            case PayloadBit:
                buffer.Set(target, new Payload(seed));
                break;
            default:
                buffer.Set(target, default(Marker));
                break;
        }
    }

    private static void BufferRemove(CommandBuffer buffer, Entity target, int bit)
    {
        switch (bit)
        {
            case PositionBit:
                buffer.Remove<Position>(target);
                break;
            case HealthBit:
                buffer.Remove<Health>(target);
                break;
            case PayloadBit:
                buffer.Remove<Payload>(target);
                break;
            default:
                buffer.Remove<Marker>(target);
                break;
        }
    }

    private static Position NewPosition(int seed) => new(seed, -seed);

    private static Health NewHealth(int seed) => new(seed * 7);

    /// <summary>One generated step: the operation share (0 to 99) and the pick that chooses buffer, target and values.</summary>
    private readonly record struct Step(int Op, int Pick);

    /// <summary>Which guarded paths the sequences reached, and a hash of each playback's outcome for determinism.</summary>
    private sealed class Coverage
    {
        public bool Interleaved { get; set; }

        public bool DeadSkipped { get; set; }

        public bool ClearReleased { get; set; }

        public bool PendingElsewhere { get; set; }

        public bool AppliedToReserved { get; set; }

        public long Trace { get; set; }

        public bool All => Interleaved && DeadSkipped && ClearReleased && PendingElsewhere && AppliedToReserved;

        public bool Reached(string guard) => guard switch
        {
            nameof(Interleaved) => Interleaved,
            nameof(DeadSkipped) => DeadSkipped,
            nameof(ClearReleased) => ClearReleased,
            nameof(PendingElsewhere) => PendingElsewhere,
            nameof(AppliedToReserved) => AppliedToReserved,
            _ => throw new ArgumentOutOfRangeException(nameof(guard), guard, null),
        };

        public void Merge(Coverage other)
        {
            Interleaved |= other.Interleaved;
            DeadSkipped |= other.DeadSkipped;
            ClearReleased |= other.ClearReleased;
            PendingElsewhere |= other.PendingElsewhere;
            AppliedToReserved |= other.AppliedToReserved;
        }

        public override string ToString() =>
            $"interleaved {Interleaved}, dead skipped {DeadSkipped}, clear released {ClearReleased}, pending elsewhere {PendingElsewhere}, applied to reserved {AppliedToReserved}";
    }
}
