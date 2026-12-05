using System.Collections.Generic;

namespace BrutalEngine.World;

/// <summary>
/// How a system or sync point is added to a <c>Schedule</c>: its name and its order constraints
/// (docs/design/world.md, section 7, "Ordering").
/// </summary>
/// <remarks>
/// Names compare ordinally. <c>Schedule.Add</c> and <c>Schedule.AddSyncPoint</c> validate the options and
/// copy the lists, so changing a list afterwards doesn't change the schedule. An immutable record: safe to read from
/// any thread.
/// </remarks>
public sealed record SystemOptions
{
    /// <summary>Gets the name: not empty or white space, unique within the schedule.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the names of the systems and sync points this one runs after. Empty by default.</summary>
    public IReadOnlyList<string> After { get; init; } = [];

    /// <summary>Gets the names of the systems and sync points this one runs before. Empty by default.</summary>
    public IReadOnlyList<string> Before { get; init; } = [];
}
