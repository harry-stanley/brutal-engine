using System.Runtime.InteropServices;

namespace BrutalEngine.World.Commands;

/// <summary>What a command record does when its buffer is played back.</summary>
internal enum CommandOp : byte
{
    /// <summary>Places the record's reserved entity with the record's components.</summary>
    Spawn = 1,

    /// <summary>Despawns the record's target.</summary>
    Despawn = 2,

    /// <summary>Adds or replaces the record's one component on the target.</summary>
    Set = 3,

    /// <summary>Removes the record's one component from the target, if it has it.</summary>
    Remove = 4,

    /// <summary>
    /// Places a batch of reserved entities with the same components. The target is <see cref="Entity.Null"/>; the
    /// payload is the entity count (an <see cref="int"/>, then 4 zero bytes), the entities, and then one
    /// <see cref="CommandComponent"/> entry per component whose <see cref="CommandComponent.ValueBytes"/> is the size of
    /// one value, followed by every entity's value in entity order, padded to <see cref="CommandRecord.Alignment"/>.
    /// </summary>
    SpawnBatch = 5,
}

/// <summary>
/// The fixed start of every record in a command stream: the header (operation, flags, component count, payload bytes)
/// and the target entity, 16 bytes (docs/design/world.md, section 6, "Record format"). The payload follows it: one
/// <see cref="CommandComponent"/> entry per component, each followed by its value bytes padded to
/// <see cref="Alignment"/> (a <see cref="CommandOp.SpawnBatch"/> payload is laid out as that operation says). A record
/// is <see cref="Size"/> plus <see cref="PayloadBytes"/> bytes long, so every record starts 8-byte aligned.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CommandRecord
{
    /// <summary>The size of the fixed part, in bytes.</summary>
    public const int Size = 16;

    /// <summary>The alignment of every record, entry and value within the stream, in bytes.</summary>
    public const int Alignment = 8;

    /// <summary>The bytes before a <see cref="CommandOp.SpawnBatch"/> payload's entities: the count and its padding.</summary>
    public const int BatchHeaderSize = 8;

    /// <summary>What the record does.</summary>
    public CommandOp Op;

    /// <summary>Reserved for operations that need options (the hierarchy's); 0 for every operation today.</summary>
    public byte Flags;

    /// <summary>The number of component entries in the payload.</summary>
    public ushort ComponentCount;

    /// <summary>The payload's length in bytes after the fixed part: a multiple of <see cref="Alignment"/>.</summary>
    public int PayloadBytes;

    /// <summary>The entity the record acts on: the reserved entity of a spawn; <see cref="Entity.Null"/> for a batch.</summary>
    public Entity Target;

    /// <summary>Rounds a byte count up to a multiple of <see cref="Alignment"/>.</summary>
    /// <param name="bytes">A count from 0 to <see cref="int.MaxValue"/> - 7.</param>
    /// <returns>The rounded count.</returns>
    public static int Align(int bytes) => (bytes + (Alignment - 1)) & ~(Alignment - 1);

    /// <summary>Rounds a byte count up to a multiple of <see cref="Alignment"/>.</summary>
    /// <param name="bytes">A count from 0 to <see cref="long.MaxValue"/> - 7.</param>
    /// <returns>The rounded count.</returns>
    public static long Align(long bytes) => (bytes + (Alignment - 1)) & ~(long)(Alignment - 1);
}

/// <summary>
/// A component entry in a record's payload: the component's id in the world's registry and the number of value bytes
/// that follow it (the component's size, or 0 for a tag or a removal), 8 bytes. The value bytes are a copy made when
/// the command was recorded, padded with zeros to <see cref="CommandRecord.Alignment"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CommandComponent
{
    /// <summary>The size of an entry, in bytes.</summary>
    public const int Size = 8;

    /// <summary>The component's <see cref="ComponentId.Index"/>.</summary>
    public int Id;

    /// <summary>The number of value bytes after the entry, before padding.</summary>
    public int ValueBytes;
}
