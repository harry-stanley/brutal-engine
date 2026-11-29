namespace BrutalEngine.World.Tests.Commands;

/// <summary>The command buffer's members, for the misuse rows (wrong thread, disposed buffer, disposed world).</summary>
public enum CommandMember
{
    Constructor,
    World,
    CommandCount,
    ByteCount,
    Spawn0,
    Despawn,
    Clear,
    Dispose,
}
