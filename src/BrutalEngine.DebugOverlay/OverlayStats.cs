using System;

namespace BrutalEngine.DebugOverlay;

/// <summary>
/// What <see cref="Overlay.Layout(in OverlayStats)"/> shows in the frame-timings window besides the frame deltas, which
/// come from <see cref="Overlay.BeginFrame(in OverlayInput)"/> (docs/design/debug-overlay.md section 5).
/// </summary>
/// <remarks>
/// A <see langword="ref"/> struct over the caller's spans, so a frame passes it without allocating. The overlay reads it
/// only during the <see cref="Overlay.Layout(in OverlayStats)"/> call and keeps nothing of it. <c>default</c> shows no
/// fixed steps, a spiral count of 0 and no schedules.
/// </remarks>
public readonly ref struct OverlayStats
{
    /// <summary>Gets how many times the <c>FixedUpdate</c> schedule ran this frame.</summary>
    /// <value>Shown as given.</value>
    public int FixedSteps { get; init; }

    /// <summary>Gets the number of frames whose delta hit the frame clock's maximum, since the clock was created.</summary>
    /// <value>Shown as given.</value>
    public long SpiralCount { get; init; }

    /// <summary>Gets the CPU timings of this frame's schedules, one section each, in this order.</summary>
    /// <value>Empty for none.</value>
    public ReadOnlySpan<OverlayScheduleTimings> Schedules { get; init; }
}
