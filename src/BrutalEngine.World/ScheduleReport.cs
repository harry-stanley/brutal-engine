using System.Collections.Generic;

namespace BrutalEngine.World;

/// <summary>What <see cref="Schedule.Build"/> found (docs/design/world.md, section 7).</summary>
/// <param name="Order">The names of the schedule's systems and sync points, in run order.</param>
/// <param name="UnorderedConflicts">
/// Each pair of systems whose access conflicts with no ordering path between them, once per conflicting component (once
/// per pair when either is exclusive). Sorted by the first system's position in <paramref name="Order"/>, then the
/// second's, then by component id. Not an error: such pairs run in their build order.
/// </param>
/// <remarks>An immutable record when made by a schedule: safe to read from any thread.</remarks>
public sealed record ScheduleReport(IReadOnlyList<string> Order, IReadOnlyList<SystemConflict> UnorderedConflicts);
