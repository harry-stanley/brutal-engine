using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay;

public sealed partial class Overlay
{
    /// <summary>
    /// Builds the overlay's panels for the frame the last <see cref="BeginFrame(in OverlayInput)"/> started, then ends
    /// the ImGui frame, so <see cref="Record"/> draws it, and updates the cursor (docs/design/debug-overlay.md section 5).
    /// Call it once per frame, after the frame's schedules ran, so their timings are current.
    /// </summary>
    /// <param name="stats">
    /// The fixed steps, spiral count, schedule timings and GPU pass times to show; read during this call only.
    /// </param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">
    /// The overlay has been disposed; or the GPU part would show the passes (<see cref="OverlayStats.GpuTimingAvailable"/>
    /// and a <see cref="OverlayStats.GpuFrameNumber"/> other than 0) and the overlay's device has been disposed, as
    /// <see cref="GraphicsDevice.GetDebugLabelName"/> throws it. That one is thrown before any ImGui call.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// The GPU part would show the passes and <see cref="GraphicsDevice.GetDebugLabelName"/> throws for a pass's label: it
    /// isn't <c>default</c> and isn't detected as a live label of the overlay's device (see that method's exception docs:
    /// another device's label whose index and generation match one of this device's isn't detected). Thrown before any
    /// ImGui call, so the frame stays open for a correct call.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>Order.</b> The thread check runs first, then the disposal check. Then, when no ImGui frame is open, because the
    /// overlay is hidden, its window was minimised at the last <see cref="BeginFrame(in OverlayInput)"/>, or there was no
    /// <see cref="BeginFrame(in OverlayInput)"/> since the last <see cref="Layout(in OverlayStats)"/>, it returns at once:
    /// no ImGui call, no change to the frame history and no copy of the log tail. Otherwise it reads the GPU passes' label
    /// names through the device, which checks them, then, under the process-wide lock, builds the frame-timings window
    /// and the log window, each positioned and sized on its first use only, then ends the frame with <c>ImGui.Render</c>;
    /// then the cursor step applies ImGui's mouse cursor while <see cref="Capture"/> has
    /// <see cref="OverlayCapture.Mouse"/>, or restores the cursor if the overlay changed it.
    /// </para>
    /// <para>
    /// <b>The frame-timings window</b> shows the last frame's delta (<see cref="OverlayInput.Delta"/> of the last
    /// <see cref="BeginFrame(in OverlayInput)"/>) in milliseconds and frames per second (0 for a delta that isn't
    /// positive); the minimum, average and maximum of the last <see cref="OverlayOptions.FrameHistory"/> deltas, with a
    /// graph of them; <see cref="OverlayStats.FixedSteps"/> and <see cref="OverlayStats.SpiralCount"/>; then, per
    /// schedule in <see cref="OverlayStats.Schedules"/>, its name (a <see langword="null"/> one as empty) and runs and a
    /// table of its systems' milliseconds in execution order with their sum, labelled as the last step's times for the
    /// schedule named <c>FixedUpdate</c>, whatever its runs; then the GPU part: "GPU timing unavailable" while
    /// <see cref="OverlayStats.GpuTimingAvailable"/> is <see langword="false"/>, otherwise "GPU timings pending" while
    /// <see cref="OverlayStats.GpuFrameNumber"/> is 0, otherwise that frame number above a table of each pass's label name
    /// (<see cref="GraphicsDevice.GetDebugLabelName"/>, empty for an unlabelled pass) and milliseconds, in the order given.
    /// Only the frames this
    /// method lays out add their delta to the history, so after the overlay is hidden and shown again, the history still
    /// holds the frames from before. Numbers are formatted in the invariant culture, with two decimals for milliseconds
    /// and rates.
    /// </para>
    /// <para>
    /// <b>The log window</b> says "No log tail" without <see cref="OverlayOptions.LogTail"/>. With one, while the window
    /// is open and not collapsed, each call copies the whole tail (a collapsed window copies nothing) and shows a
    /// minimum-level menu (<see cref="LogLevel.Trace"/> to <see cref="LogLevel.Critical"/>, <see cref="LogLevel.Information"/>
    /// at first), the sink's <see cref="MemoryLogSink.DroppedCount"/> as "N dropped", and one line per entry at or above
    /// the minimum level, oldest first, through ImGui's list clipper, so only the visible lines are drawn. A line is
    /// <c>HH:mm:ss.fff LEVEL [Category] message</c>, the time in UTC and the level as the log file's four-letter token,
    /// in its level's colour; the message is shown up to its first line break, followed by <c> …</c> when text other
    /// than line breaks comes after it, so every line has one fixed height. While the lines are scrolled to the bottom,
    /// the view follows new ones.
    /// </para>
    /// <para>
    /// <b>Allocation.</b> Allocates no managed memory in steady state: each window's text goes through a buffer the
    /// overlay owns (16 KiB each; text that doesn't fit is left out, a whole piece (one text widget) at a time), the log
    /// tail is copied into buffers <see cref="Create(OverlayOptions)"/> allocated, and no <see cref="string"/> is passed
    /// to ImGui. Entering the process-wide lock while another overlay holds it allocates on the waiting thread.
    /// </para>
    /// </remarks>
    public void Layout(in OverlayStats stats)
    {
        _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(Layout));
        ObjectDisposedException.ThrowIf(_context == 0, this);
        if (!_frameOpen)
        {
            return;
        }

        _timings.CheckLabels(stats);
        using (ImGuiScope scope = EnterScope())
        {
            _timings.Draw(_delta, stats);
            _log.Draw();
        }

        FinishFrame();
        UpdateCursor();
    }

    /// <summary>The frame-timings window: its numbers and text; for tests.</summary>
    internal TimingWindow Timings => _timings;

    /// <summary>The log window: its lines and text; for tests.</summary>
    internal LogWindow LogPanel => _log;
}
