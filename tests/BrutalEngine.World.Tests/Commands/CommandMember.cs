namespace BrutalEngine.World.Tests.Commands;

/// <summary>The command buffer's members, for the misuse rows (wrong thread, disposed buffer, disposed world).</summary>
public enum CommandMember
{
    Constructor,
    World,
    CommandCount,
    ByteCount,
    LastPlaybackSkippedCount,
    Spawn0,
    Spawn1,
    Spawn2,
    Spawn3,
    Spawn4,
    SpawnBatch1,
    SpawnBatch2,
    SpawnBatch3,
    SpawnBatch4,
    Despawn,
    Set,
    Remove,
    Playback,
    Clear,
    Dispose,
}
