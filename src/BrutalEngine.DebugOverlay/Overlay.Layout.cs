using System;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Internal;

namespace BrutalEngine.DebugOverlay;

public sealed partial class Overlay
{
    /// <summary>
    /// Builds the overlay's panels for the frame the last <see cref="BeginFrame(in OverlayInput)"/> started, then ends
    /// the ImGui frame, so <see cref="Record"/> draws it, and updates the cursor (docs/design/debug-overlay.md section 5).
    /// Call it once per frame, after the frame's schedules ran, so their timings are current.
    /// </summary>
    /// <param name="stats">The fixed steps, spiral count and schedule timings to show; read during this call only.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <remarks>
    /// <para>
    /// <b>Order.</b> The thread check runs first, then the disposal check. Then, when no ImGui frame is open, because the
    /// overlay is hidden, its window was minimised at the last <see cref="BeginFrame(in OverlayInput)"/>, or there was no
    /// <see cref="BeginFrame(in OverlayInput)"/> since the last <see cref="Layout(in OverlayStats)"/>, it returns at once:
    /// no ImGui call and no change to the frame history. Otherwise, under the process-wide lock, it builds the
    /// frame-timings window, positioned and sized on its first use only, then ends the frame with <c>ImGui.Render</c>;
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
    /// schedule named <c>FixedUpdate</c>, whatever its runs. Only the frames this
    /// method lays out add their delta to the history, so after the overlay is hidden and shown again, the history still
    /// holds the frames from before. Numbers are formatted in the invariant culture, with two decimals for milliseconds
    /// and rates.
    /// </para>
    /// <para>
    /// <b>Allocation.</b> Allocates no managed memory in steady state: its text goes through a buffer the overlay owns
    /// (16 KiB; text that doesn't fit is left out, a whole line at a time), and no <see cref="string"/> is passed to
    /// ImGui. Entering the process-wide lock while another overlay holds it allocates on the waiting thread.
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

        using (ImGuiScope scope = EnterScope())
        {
            _timings.Draw(_delta, stats);
        }

        FinishFrame();
        UpdateCursor();
    }

    /// <summary>The frame-timings window: its numbers and text; for tests.</summary>
    internal TimingWindow Timings => _timings;
}
