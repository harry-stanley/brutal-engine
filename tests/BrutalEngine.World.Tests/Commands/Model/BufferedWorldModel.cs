using System.Collections.Generic;

namespace BrutalEngine.World.Tests.Commands.Model;

/// <summary>
/// A reference model of a world changed directly and through command buffers, sharing no code with the world: its own
/// slot generations and first-in, first-out free queue, each alive entity's component set and value seeds, which
/// buffer reserved each pending entity, and each buffer's recorded commands with the values they copied when recorded.
/// </summary>
/// <remarks>
/// It follows docs/design/world.md, sections 2 and 6: a spawn record reserves the longest-free slot at once; playback
/// applies records in order, skips a dead target and counts it, and throws for a target another buffer still holds,
/// keeping the records before it and releasing the reservations of it and the rest; a clear releases every reservation
/// in recording order. A released or despawned slot advances its generation and joins the back of the free queue.
/// Retirement at generation <see cref="uint.MaxValue"/> isn't modelled: no sequence gets near it.
/// </remarks>
internal sealed class BufferedWorldModel
{
    /// <summary>The component bit of <c>Position</c> in a component set.</summary>
    public const int PositionBit = 1;

    /// <summary>The component bit of <c>Health</c>.</summary>
    public const int HealthBit = 2;

    /// <summary>The component bit of <c>Payload</c>.</summary>
    public const int PayloadBit = 4;

    /// <summary>The component bit of the <c>Marker</c> tag.</summary>
    public const int MarkerBit = 8;

    private readonly List<uint> _generations = [];
    private readonly Queue<int> _free = new();
    private readonly List<Command>[] _buffers;

    /// <summary>Creates an empty model with <paramref name="bufferCount"/> empty buffers.</summary>
    public BufferedWorldModel(int bufferCount)
    {
        _buffers = new List<Command>[bufferCount];
        for (int i = 0; i < bufferCount; i++)
        {
            _buffers[i] = [];
        }
    }

    /// <summary>What a recorded command does.</summary>
    public enum Op
    {
        Spawn,
        Despawn,
        Set,
        Remove,
    }

    /// <summary>The slots issued so far; each one's current generation is <see cref="Generation"/>.</summary>
    public int SlotCount => _generations.Count;

    /// <summary>Alive entities: their component set and the seed of each data component's value.</summary>
    public Dictionary<Entity, (int Mask, int[] Seeds)> Alive { get; } = [];

    /// <summary>Pending entities and the buffer that reserved each one.</summary>
    public Dictionary<Entity, int> Pending { get; } = [];

    /// <summary>Every entity despawned or released so far, for commands that target a dead entity.</summary>
    public List<Entity> Dead { get; } = [];

    /// <summary>The generation a slot has now.</summary>
    public uint Generation(int index) => _generations[index];

    /// <summary>The number of commands <paramref name="buffer"/> holds.</summary>
    public int CommandCount(int buffer) => _buffers[buffer].Count;

    /// <summary>A direct spawn: takes a slot and places it with the components of <paramref name="mask"/>.</summary>
    public Entity Spawn(int mask, int seed)
    {
        Entity entity = TakeSlot();
        Alive.Add(entity, (mask, [seed, seed, seed]));
        return entity;
    }

    /// <summary>A direct despawn of an alive entity.</summary>
    public void Despawn(Entity entity)
    {
        _ = Alive.Remove(entity);
        Release(entity);
    }

    /// <summary>A set of an alive entity's component: added if absent, replaced if present; a tag has no value.</summary>
    public void Set(Entity entity, int bit, int seed)
    {
        (int mask, int[] seeds) = Alive[entity];
        Alive[entity] = (mask | bit, seeds);
        if (bit != MarkerBit)
        {
            seeds[SeedIndex(bit)] = seed;
        }
    }

    /// <summary>A removal of an alive entity's component; returns whether it had it.</summary>
    public bool Remove(Entity entity, int bit)
    {
        (int mask, int[] seeds) = Alive[entity];
        Alive[entity] = (mask & ~bit, seeds);
        return (mask & bit) != 0;
    }

    /// <summary>Records a spawn in <paramref name="buffer"/>, reserving its entity now.</summary>
    public Entity RecordSpawn(int buffer, int mask, int seed)
    {
        Entity entity = TakeSlot();
        Pending.Add(entity, buffer);
        _buffers[buffer].Add(new Command(Op.Spawn, entity, mask, seed, TargetWasPending: false));
        return entity;
    }

    /// <summary>Records a despawn, set or remove of any entity in <paramref name="buffer"/>; checked at playback.</summary>
    public void Record(int buffer, Op op, Entity target, int bit, int seed) =>
        _buffers[buffer].Add(new Command(op, target, bit, seed, Pending.ContainsKey(target)));

    /// <summary>Plays <paramref name="buffer"/> back and empties it.</summary>
    public PlaybackResult Playback(int buffer)
    {
        List<Command> commands = _buffers[buffer];
        PlaybackResult result = default;
        for (int i = 0; i < commands.Count; i++)
        {
            Command command = commands[i];
            if (command.Op == Op.Spawn)
            {
                _ = Pending.Remove(command.Target);
                Alive.Add(command.Target, (command.Bits, [command.Seed, command.Seed, command.Seed]));
            }
            else if (Alive.ContainsKey(command.Target))
            {
                Apply(command);
                result.AppliedToReserved |= command.TargetWasPending;
            }
            else if (Pending.ContainsKey(command.Target))
            {
                result.Throws = true;
                ReleaseReservations(commands, i);
                break;
            }
            else
            {
                result.Skipped++;
            }
        }

        commands.Clear();
        return result;
    }

    /// <summary>Discards <paramref name="buffer"/>'s commands; returns the number of reservations released.</summary>
    public int Clear(int buffer)
    {
        int released = ReleaseReservations(_buffers[buffer], 0);
        _buffers[buffer].Clear();
        return released;
    }

    /// <summary>The seed slot of a data component's bit.</summary>
    public static int SeedIndex(int bit) => bit switch
    {
        PositionBit => 0,
        HealthBit => 1,
        _ => 2,
    };

    private void Apply(Command command)
    {
        switch (command.Op)
        {
            case Op.Despawn:
                Despawn(command.Target);
                break;
            case Op.Set:
                Set(command.Target, command.Bits, command.Seed);
                break;
            default:
                _ = Remove(command.Target, command.Bits);
                break;
        }
    }

    // Releases the reservations of the spawn records from index `from` on, in recording order.
    private int ReleaseReservations(List<Command> commands, int from)
    {
        int released = 0;
        for (int i = from; i < commands.Count; i++)
        {
            if (commands[i].Op == Op.Spawn)
            {
                _ = Pending.Remove(commands[i].Target);
                Release(commands[i].Target);
                released++;
            }
        }

        return released;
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

    /// <summary>A recorded command: a spawn's component set or a set's or remove's bit, and the value seed it copied.</summary>
    private readonly record struct Command(Op Op, Entity Target, int Bits, int Seed, bool TargetWasPending);

    /// <summary>What one modelled playback did.</summary>
    public struct PlaybackResult
    {
        /// <summary>The records skipped for a dead target before playback ended.</summary>
        public int Skipped;

        /// <summary>Whether a record targeted an entity another buffer still holds, so playback throws.</summary>
        public bool Throws;

        /// <summary>Whether a record whose target was pending when it was recorded found it alive and applied.</summary>
        public bool AppliedToReserved;
    }
}
