namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>One schedule's heading and total in the timings window (<see cref="TimingPanelModel.Summarise(in OverlayScheduleTimings)"/>).</summary>
/// <param name="Name">The schedule's name.</param>
/// <param name="Runs">How many times it ran this frame.</param>
/// <param name="LastStep">Whether its table holds the last step's timings (the <c>FixedUpdate</c> schedule).</param>
/// <param name="Systems">The number of systems in its table.</param>
/// <param name="TotalMilliseconds">The sum of its systems' milliseconds.</param>
internal readonly record struct ScheduleSummary(string Name, int Runs, bool LastStep, int Systems, double TotalMilliseconds);
