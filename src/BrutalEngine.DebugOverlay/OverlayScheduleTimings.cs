using System;
using BrutalEngine.World;

namespace BrutalEngine.DebugOverlay;

/// <summary>One schedule's CPU timings in a frame, for the overlay's frame-timings window (docs/design/debug-overlay.md section 5).</summary>
/// <param name="Name">
/// The schedule's name, as its <see cref="ScheduleLabel.Name"/>; <see cref="ScheduleLabel.FixedUpdate"/>'s name marks
/// the fixed-step schedule, whose systems' times are those of its last step.
/// </param>
/// <param name="Runs">How many times the schedule ran in the frame.</param>
/// <param name="Systems">
/// Each system's time in its last run, in execution order, as <see cref="Schedule.GetTimings(Span{SystemTiming})"/> gives
/// them.
/// </param>
/// <remarks>
/// An immutable value. The memory <paramref name="Systems"/> names belongs to the caller. <c>default</c> has a
/// <see langword="null"/> name and no systems.
/// </remarks>
public readonly record struct OverlayScheduleTimings(string Name, int Runs, ReadOnlyMemory<SystemTiming> Systems);
