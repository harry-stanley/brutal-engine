namespace BrutalEngine.World;

/// <summary>
/// Two systems with no order between them whose access conflicts: one writes a component the other reads or writes, or
/// either is exclusive (docs/design/world.md, section 7, "Access and conflicts").
/// </summary>
/// <param name="First">The system that comes first in <see cref="ScheduleReport.Order"/>.</param>
/// <param name="Second">The system that comes second.</param>
/// <param name="ComponentName">
/// The conflicting component's <see cref="ComponentInfo.FullName"/>, or <see cref="ExclusiveAccess"/> when either
/// system is exclusive.
/// </param>
/// <remarks>An immutable value: safe from any thread.</remarks>
public readonly record struct SystemConflict(string First, string Second, string ComponentName)
{
    /// <summary>The <see cref="ComponentName"/> of a conflict with an exclusive system: <c>"(exclusive)"</c>.</summary>
    public const string ExclusiveAccess = "(exclusive)";
}
