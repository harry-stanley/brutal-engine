using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay;

/// <summary>
/// What <see cref="Overlay.Layout(in OverlayStats)"/> shows in the frame-timings window besides the frame deltas, which
/// come from <see cref="Overlay.BeginFrame(in OverlayInput)"/> (docs/design/debug-overlay.md section 5).
/// </summary>
/// <remarks>
/// A <see langword="ref"/> struct over the caller's spans, so a frame passes it without allocating. The overlay reads it
/// only during the <see cref="Overlay.Layout(in OverlayStats)"/> call and keeps nothing of it. <c>default</c> shows no
/// fixed steps, a spiral count of 0, no schedules and "GPU timing unavailable".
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

    /// <summary>Gets whether the device measures GPU pass times: its <see cref="GraphicsFeatures.TimestampQueries"/> is enabled.</summary>
    /// <value><see langword="false"/>: the GPU part says "GPU timing unavailable", and the other GPU members aren't read.</value>
    public bool GpuTimingAvailable { get; init; }

    /// <summary>Gets the number of the frame <see cref="GpuPasses"/> belong to, as given to <see cref="GraphicsDevice.TryGetPassTimings"/>.</summary>
    /// <value>
    /// 0: no timings yet, so the GPU part says "GPU timings pending" and <see cref="GpuPasses"/> isn't read. Otherwise shown
    /// as given, above the passes' table.
    /// </value>
    public long GpuFrameNumber { get; init; }

    /// <summary>Gets the GPU time of each labelled pass of frame <see cref="GpuFrameNumber"/>, one table row each, in this order.</summary>
    /// <value>
    /// Empty for none. Read only while <see cref="GpuTimingAvailable"/> is <see langword="true"/> and
    /// <see cref="GpuFrameNumber"/> isn't 0; then each <see cref="PassTiming.Label"/> must be <c>default</c> or a label of the
    /// overlay's device, as <see cref="GraphicsDevice.TryGetPassTimings"/> writes them. Each name is read with
    /// <see cref="GraphicsDevice.GetDebugLabelName"/>, so a label it detects as not the device's makes
    /// <see cref="Overlay.Layout(in OverlayStats)"/> throw its <see cref="StaleHandleException"/>. As that method's exception
    /// docs say, another device's label whose index and generation match one of this device's isn't detected, and this
    /// device's name for it is shown.
    /// </value>
    public ReadOnlySpan<PassTiming> GpuPasses { get; init; }
}
