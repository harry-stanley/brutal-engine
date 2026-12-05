namespace BrutalEngine.World;

/// <summary>
/// A system: game logic that a <c>Schedule</c> configures once and runs in order (docs/design/world.md,
/// section 7).
/// </summary>
/// <remarks>
/// <see cref="Configure"/> declares what the system touches. The schedule derives the system's access set from it and
/// reports conflicting systems with no order between them from <c>Schedule.Build</c>. Schedules call both
/// members on the world's owner thread.
/// </remarks>
public interface ISystem
{
    /// <summary>
    /// Declares the system's queries and random access. A schedule calls it once per addition, from the first
    /// <c>Schedule.Build</c> after the system was added.
    /// </summary>
    /// <param name="builder">The system's builder. It can't be used after this method returns.</param>
    public void Configure(SystemBuilder builder);

    /// <summary>Runs the system once, when its schedule runs.</summary>
    /// <param name="context">The world, this system's command buffer, the delta and the system's last-run tick.</param>
    public void Run(in SystemContext context);
}
