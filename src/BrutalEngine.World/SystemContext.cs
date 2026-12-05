using System;
using BrutalEngine.World.Commands;

namespace BrutalEngine.World;

/// <summary>
/// What a system's <see cref="ISystem.Run"/> receives: the world, the system's own command buffer, the delta and the
/// system's last-run tick (docs/design/world.md, section 7).
/// </summary>
/// <remarks>
/// It has no public constructor: contexts are made for running systems. <c>default(SystemContext)</c> has a
/// <see langword="null"/> <see cref="World"/> and <see cref="Commands"/>. A read-only value: every member reads a field
/// (<see cref="DeltaSeconds"/> converts one), allocates nothing and is safe from any thread. The context doesn't own the
/// world or the buffer.
/// </remarks>
public readonly struct SystemContext
{
    /// <summary>Makes a context; the schedule that runs the system calls it.</summary>
    /// <param name="world">The world the system runs on.</param>
    /// <param name="commands">The system's own command buffer.</param>
    /// <param name="delta">The time step of this run.</param>
    /// <param name="lastRunTick">
    /// The world's change tick when the system's previous run returned, or when its schedule built it before its first run.
    /// </param>
    /// <param name="isFirstRun">Whether this is the system's first run.</param>
    internal SystemContext(EcsWorld world, CommandBuffer commands, TimeSpan delta, uint lastRunTick, bool isFirstRun)
    {
        World = world;
        Commands = commands;
        Delta = delta;
        LastRunTick = lastRunTick;
        IsFirstRun = isFirstRun;
    }

    /// <summary>Gets the world the system runs on.</summary>
    public EcsWorld World { get; }

    /// <summary>Gets the system's own command buffer, played back at the next sync point.</summary>
    public CommandBuffer Commands { get; }

    /// <summary>Gets the time step of this run.</summary>
    public TimeSpan Delta { get; }

    /// <summary>Gets <see cref="Delta"/> in seconds, as a <see cref="float"/>.</summary>
    public float DeltaSeconds => (float)Delta.TotalSeconds;

    /// <summary>
    /// Gets the world's change tick when the system's previous run returned (before its first run, when its schedule
    /// built it). The system's queries filter <c>Changed</c> and <c>Added</c> against it.
    /// </summary>
    public uint LastRunTick { get; }

    /// <summary>Gets whether this is the system's first run, in which change filters match every chunk.</summary>
    public bool IsFirstRun { get; }
}
