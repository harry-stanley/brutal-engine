using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.World.Internal;
using BrutalEngine.World.Transforms;

namespace BrutalEngine.World;

// Schedules: the world's schedule collection, every schedule made for the world (whose systems' command buffers the
// world disposes), the schedule that is running, the running system's access guard and the timing clock
// (docs/design/world.md, section 7).
public sealed partial class EcsWorld
{
    // Every schedule made for this world, in creation order. Schedules are never removed.
    private readonly List<Schedule> _scheduleList = [];

    // The running system's access checks; passes everything while no system runs.
    private readonly SystemAccessGuard _accessGuard = new();

    // WorldOptions.Clock and the schedule collection, set by the constructor.
    private readonly TimeProvider _clock;
    private readonly ScheduleCollection _schedules;

    /// <summary>
    /// The world's schedules by label: <see cref="ScheduleLabel.FixedUpdate"/>, <see cref="ScheduleLabel.Update"/> and
    /// <see cref="ScheduleLabel.PostUpdate"/> from the start (<see cref="ScheduleLabel.PostUpdate"/> with the world's
    /// <see cref="TransformSystem"/> installed, pinned last), and any made with <see cref="ScheduleCollection.Create"/>.
    /// </summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>The collection belongs to the world. Allocates nothing.</remarks>
    public ScheduleCollection Schedules
    {
        get
        {
            ThrowIfUnusable("EcsWorld.Schedules");
            return _schedules;
        }
    }

    /// <summary>The schedule of this world whose <see cref="Schedule.Run"/> is executing, or <see langword="null"/>.</summary>
    internal Schedule? RunningSchedule { get; set; }

    /// <summary>The running system's access checks, which the schedule enters and exits around each system.</summary>
    internal SystemAccessGuard AccessGuard => _accessGuard;

    /// <summary>The source of timestamps for schedule timings, from <see cref="WorldOptions.Clock"/>.</summary>
    internal TimeProvider Clock => _clock;

    /// <summary>Runs <c>Schedules[label]</c> once with <paramref name="delta"/>, as <see cref="Schedule.Run"/> does.</summary>
    /// <param name="label">The schedule's label.</param>
    /// <param name="delta">The time step handed to every system.</param>
    /// <exception cref="ArgumentException">The world has no schedule with <paramref name="label"/>. Nothing runs.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Schedule.Run"/>: a schedule of the world is running.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// Exceptions from the schedule's build, systems and playbacks propagate as from <see cref="Schedule.Run"/>. The
    /// lookup allocates nothing, so the call allocates no more than <see cref="Schedule.Run"/>.
    /// </remarks>
    public void RunSchedule(ScheduleLabel label, TimeSpan delta)
    {
        ThrowIfUnusable("EcsWorld.RunSchedule");
        _schedules[label].Run(delta);
    }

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
