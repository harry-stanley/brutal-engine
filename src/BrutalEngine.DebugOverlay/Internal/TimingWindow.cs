using System;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// Draws the frame-timings window from <see cref="TimingPanelModel"/>'s numbers (docs/design/debug-overlay.md section 5,
/// "Frame timings"): the frame part (last delta and rate, minimum, average and maximum over the history, a graph of it,
/// the fixed steps and the spiral count), then one section per schedule with its runs and a table of its systems'
/// milliseconds and their sum, then the GPU part: one line for its state, or the frame number above a table of each
/// pass's label name and milliseconds.
/// </summary>
/// <remarks>
/// <para>
/// Every text is a piece of one <see cref="Utf8TextWriter"/>, reset at the start of each <see cref="Draw"/>, drawn with
/// <c>ImGui.PInvoke.TextUnformatted(begin, end)</c>: no format string, no <see cref="string"/> and no
/// <c>ImString</c> arena. A piece the writer refuses is left out; the window shows what fitted.
/// </para>
/// <para>Owner thread only, inside the overlay's ImGui scope and frame. Only the constructor allocates.</para>
/// </remarks>
internal sealed unsafe class TimingWindow
{
    /// <summary>The text buffer's size in bytes.</summary>
    public const int TextCapacity = 16 * 1024;

    private readonly GraphicsDevice _device;

    /// <param name="frameHistory">The number of frame deltas the history keeps.</param>
    /// <param name="device">The device whose label names the GPU part shows.</param>
    public TimingWindow(int frameHistory, GraphicsDevice device) => (Model, _device) = (new TimingPanelModel(frameHistory), device);

    /// <summary>Gets the window's numbers.</summary>
    public TimingPanelModel Model { get; }

    /// <summary>Gets the window's text buffer.</summary>
    public Utf8TextWriter Text { get; } = new(TextCapacity);

    /// <summary>
    /// Resets the text, adds <paramref name="delta"/> to the history and draws the window, placed at its default position
    /// and size on its first use only.
    /// </summary>
    public void Draw(TimeSpan delta, in OverlayStats stats)
    {
        Text.Reset();
        Model.Push(delta);
        ImGui.SetNextWindowPos(new float2(10f, 10f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(360f, 420f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Frame timings"u8))
        {
            DrawFrame(stats);
            for (int i = 0; i < stats.Schedules.Length; i++)
            {
                ImGui.PushID(i);
                DrawSchedule(stats.Schedules[i]);
                ImGui.PopID();
            }

            DrawGpu(stats);
        }

        ImGui.End();
    }

    /// <summary>
    /// Throws unless every pass the GPU part would show has the null label or a label of the device; makes no ImGui call.
    /// </summary>
    /// <exception cref="StaleHandleException">A pass's label isn't a live label of the device.</exception>
    public void CheckLabels(in OverlayStats stats)
    {
        if (ShowsPasses(stats))
        {
            foreach (PassTiming pass in stats.GpuPasses)
            {
                _ = _device.GetDebugLabelName(pass.Label);
            }
        }
    }

    private void DrawFrame(in OverlayStats stats)
    {
        FrameSummary frame = Model.Summarise();
        Text.Append("Frame "u8);
        Text.Append(frame.LastMilliseconds);
        Text.Append(" ms, "u8);
        Text.Append(frame.Fps);
        Text.Append(" fps"u8);
        Line();
        Text.Append("Min "u8);
        Text.Append(frame.MinMilliseconds);
        Text.Append(", avg "u8);
        Text.Append(frame.AverageMilliseconds);
        Text.Append(", max "u8);
        Text.Append(frame.MaxMilliseconds);
        Text.Append(" ms over "u8);
        Text.Append(frame.Frames);
        Text.Append(" frames"u8);
        Line();
        ImGui.PlotLines("##deltas"u8, Model.Deltas, Model.Offset, default, 0f, float.MaxValue, new float2(0f, 60f));
        Text.Append("Fixed steps "u8);
        Text.Append(stats.FixedSteps);
        Text.Append(", spiral frames "u8);
        Text.Append(stats.SpiralCount);
        Line();
    }

    private void DrawSchedule(in OverlayScheduleTimings schedule)
    {
        ScheduleSummary summary = TimingPanelModel.Summarise(schedule);
        ImGui.Separator();
        Text.Append(summary.Name);
        Text.Append(": "u8);
        Text.Append(summary.Runs);
        Text.Append(summary.Runs == 1 ? " run"u8 : " runs"u8);
        Text.Append(summary.LastStep ? ", last step's times (ms)"u8 : ", times (ms)"u8);
        Line();
        if (!ImGui.BeginTable("systems"u8, 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            return;
        }

        for (int i = 0; i < summary.Systems; i++)
        {
            SystemRow row = TimingPanelModel.System(schedule, i);
            Row(row.Name, row.Milliseconds);
        }

        Row("Total", summary.TotalMilliseconds);
        ImGui.EndTable();
    }

    // Whether the GPU part shows the passes' table rather than a one-line state.
    private static bool ShowsPasses(in OverlayStats stats) => stats.GpuTimingAvailable && stats.GpuFrameNumber != 0;

    private void DrawGpu(in OverlayStats stats)
    {
        ImGui.Separator();
        if (!ShowsPasses(stats))
        {
            Text.Append(stats.GpuTimingAvailable ? "GPU timings pending"u8 : "GPU timing unavailable"u8);
            Line();
            return;
        }

        Text.Append("GPU passes, frame "u8);
        Text.Append(stats.GpuFrameNumber);
        Text.Append(" (ms)"u8);
        Line();
        if (!ImGui.BeginTable("passes"u8, 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            return;
        }

        foreach (PassTiming pass in stats.GpuPasses)
        {
            Row(_device.GetDebugLabelName(pass.Label), pass.Milliseconds);
        }

        ImGui.EndTable();
    }

    private void Row(string name, double milliseconds)
    {
        _ = ImGui.TableNextColumn();
        Text.Append(name);
        Line();
        _ = ImGui.TableNextColumn();
        Text.Append(milliseconds);
        Line();
    }

    // Ends the open piece and draws it, unless the writer refused it.
    private void Line()
    {
        if (Text.TryEndPiece(out ReadOnlySpan<byte> piece))
        {
            // Sound: the buffer is pinned for the call, ImGui reads [begin, end) without keeping the pointers, and an
            // empty piece still points into the buffer (at its NUL), where a fixed span would give null.
            fixed (byte* begin = &MemoryMarshal.GetReference(piece))
            {
                ImGui.PInvoke.TextUnformatted(begin, begin + piece.Length);
            }
        }
    }
}
