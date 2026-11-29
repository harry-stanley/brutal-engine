namespace BrutalEngine.World.Tests.Commands;

/// <summary>The command buffer's members, for the misuse rows (wrong thread, disposed buffer, disposed world).</summary>
public enum CommandMember
{
    Constructor,
    World,
    CommandCount,
    ByteCount,
    Spawn0,
    Spawn1,
    Spawn2,
    Spawn3,
    Spawn4,
    Despawn,
    Set,
    Remove,
    Clear,
    Dispose,
}
