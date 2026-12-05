namespace BrutalEngine.World;

/// <summary>
/// A system: game logic that a <see cref="Schedule"/> configures once and runs in order (docs/design/world.md,
/// section 7).
/// </summary>
/// <remarks>
/// <see cref="Configure"/> declares what the system touches. The schedule derives the system's access set from it and
/// reports conflicting systems with no order between them from <see cref="Schedule.Build"/>. Schedules call both
/// members on the world's owner thread.
/// </remarks>
public interface ISystem
{
    /// <summary>
    /// Declares the system's queries and random access. A schedule calls it from the first <see cref="Schedule.Build"/>
    /// after the system was added, and again from the next build only if it threw, with a new builder.
    /// </summary>
    /// <param name="builder">The system's builder. It can't be used after this method returns or throws.</param>
    public void Configure(SystemBuilder builder);

    /// <summary>Runs the system once, when its schedule runs.</summary>
    /// <param name="context">The world, this system's command buffer, the delta and the system's last-run tick.</param>
    public void Run(in SystemContext context);
}
