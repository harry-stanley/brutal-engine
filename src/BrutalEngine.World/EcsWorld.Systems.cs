using System.Collections.Generic;
using BrutalEngine.World.Internal;

namespace BrutalEngine.World;

// Schedules: every schedule made for the world (whose systems' command buffers the world disposes), the schedule that is
// running and the running system's access guard (docs/design/world.md, section 7).
public sealed partial class EcsWorld
{
    // Every schedule made for this world, in creation order. Schedules are never removed.
    private readonly List<Schedule> _scheduleList = [];

    // The running system's access checks; passes everything while no system runs.
    private readonly SystemAccessGuard _accessGuard = new();

    /// <summary>The schedule of this world whose <see cref="Schedule.Run"/> is executing, or <see langword="null"/>.</summary>
    internal Schedule? RunningSchedule { get; set; }

    /// <summary>The running system's access checks, which the schedule enters and exits around each system.</summary>
    internal SystemAccessGuard AccessGuard => _accessGuard;

    /// <summary>Adds a new schedule to the world's list, so <see cref="Dispose"/> disposes its systems' buffers.</summary>
    /// <param name="schedule">A schedule just made for this world.</param>
    internal void AddSchedule(Schedule schedule) => _scheduleList.Add(schedule);

    // Disposes every schedule's command buffers; the world is marked disposed already, so they only free their memory.
    private void ReleaseSchedules()
    {
        foreach (Schedule schedule in _scheduleList)
        {
            schedule.ReleaseBuffers();
        }
    }
}
