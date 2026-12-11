using System;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// Draws the log window from <see cref="LogPanelModel"/>'s lines (docs/design/debug-overlay.md section 5, "Log"): a
/// minimum-level menu and the dropped count, then the shown lines through ImGui's list clipper, following new lines
/// while scrolled to the bottom. Without a log tail it says "No log tail".
/// </summary>
/// <remarks>
/// <para>
/// The tail is copied only while the window is open and not collapsed (<c>ImGui.Begin</c> returns
/// <see langword="true"/>). Every text widget is <c>ImGui.PInvoke.TextUnformatted(begin, end)</c>: the window's own text
/// as pieces of one <see cref="Utf8TextWriter"/>, reset at the start of each <see cref="Draw"/>, and each message straight
/// from the copied buffer; no format string, no <see cref="string"/> and no <c>ImString</c> arena. A line is its
/// prefix, its message's first line and, when cut, <c> …</c>, side by side in its level's colour; a prefix the writer
/// refuses is left out, the message is still drawn, and a line left with nothing to draw gets an empty text widget, so
/// every line keeps the one fixed height.
/// </para>
/// <para>Owner thread only, inside the overlay's ImGui scope and frame. Only the constructor allocates.</para>
/// </remarks>
internal sealed unsafe class LogWindow
{
    /// <summary>The text buffer's size in bytes.</summary>
    public const int TextCapacity = 16 * 1024;

    private readonly MemoryLogSink? _sink;

    /// <param name="sink">The log tail; <see langword="null"/> for none.</param>
    public LogWindow(MemoryLogSink? sink) =>
        (_sink, Model) = (sink, sink is null ? null : new LogPanelModel(sink.CapacityEntries, sink.CapacityBytes));

    /// <summary>Gets the window's lines; <see langword="null"/> without a log tail.</summary>
    public LogPanelModel? Model { get; }

    /// <summary>Gets the window's text buffer.</summary>
    public Utf8TextWriter Text { get; } = new(TextCapacity);

    private static ReadOnlySpan<byte> Ellipsis => " \u2026"u8;

    /// <summary>Resets the text and draws the window, placed at its default position and size on its first use only.</summary>
    public void Draw()
    {
        Text.Reset();
        ImGui.SetNextWindowPos(new float2(380f, 10f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(560f, 320f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Log"u8))
        {
            if (Model is null)
            {
                Text.Append("No log tail"u8);
                _ = Line();
            }
            else
            {
                Model.Copy(_sink!);
                DrawTail(Model);
            }
        }

        ImGui.End();
    }

    /// <summary>Gets the colour a level's lines are drawn in.</summary>
    /// <param name="level">A level from <see cref="LogLevel.Trace"/> to <see cref="LogLevel.Critical"/>.</param>
    public static ImColor8 Colour(LogLevel level) => level switch
    {
        LogLevel.Trace => new ImColor8(128, 128, 128),
        LogLevel.Debug => new ImColor8(176, 176, 176),
        LogLevel.Information => new ImColor8(255, 255, 255),
        LogLevel.Warning => new ImColor8(255, 214, 64),
        LogLevel.Error => new ImColor8(255, 96, 80),
        _ => new ImColor8(255, 48, 160),
    };

    private void DrawTail(LogPanelModel model)
    {
        ImGui.SetNextItemWidth(130f);
        if (ImGui.BeginCombo("Minimum level"u8, LogPanelModel.LevelName(model.MinimumLevel)))
        {
            for (int level = (int)LogLevel.Trace; level <= (int)LogLevel.Critical; level++)
            {
                if (ImGui.Selectable(LogPanelModel.LevelName((LogLevel)level), level == (int)model.MinimumLevel))
                {
                    model.MinimumLevel = (LogLevel)level;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        model.WriteDropped(Text);
        _ = Line();
        if (ImGui.BeginChild("lines"u8, default, ImGuiChildFlags.Borders, ImGuiWindowFlags.HorizontalScrollbar))
        {
            // Scrolled to the bottom as of the last frame: keep following once this frame's lines are in.
            bool atBottom = ImGui.GetScrollY() >= ImGui.GetScrollMaxY();
            ImGuiListClipper clipper = default;
            clipper.Begin(model.ShownCount, ImGui.GetTextLineHeightWithSpacing());
            while (clipper.Step())
            {
                for (int line = clipper.DisplayStart; line < clipper.DisplayEnd; line++)
                {
                    DrawLine(model, line);
                }
            }

            if (atBottom)
            {
                ImGui.SetScrollHereY(1f);
            }
        }

        ImGui.EndChild();
    }

    private void DrawLine(LogPanelModel model, int line)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Colour(model.Level(line)));
        model.WritePrefix(line, Text);
        bool started = Line();
        started = Unformatted(model.Message(line, out bool cut), started);
        if (cut)
        {
            started = Unformatted(Ellipsis, started);
        }

        if (!started)
        {
            // A refused prefix and an empty, uncut first line: an empty text widget still takes the line's height, so the
            // clipper's rows stay one fixed height.
            DrawText(Ellipsis[..0]);
        }

        ImGui.PopStyleColor();
    }

    // Ends the open piece and draws it, unless the writer refused it; returns whether it drew.
    private bool Line()
    {
        bool fits = Text.TryEndPiece(out ReadOnlySpan<byte> piece);
        if (fits)
        {
            DrawText(piece);
        }

        return fits;
    }

    // Draws non-empty text after the line's earlier widgets, if any, with no spacing; returns whether the line has one now.
    private static bool Unformatted(ReadOnlySpan<byte> text, bool started)
    {
        if (text.IsEmpty)
        {
            return started;
        }

        if (started)
        {
            ImGui.SameLine(0f, 0f);
        }

        DrawText(text);
        return true;
    }

    private static void DrawText(ReadOnlySpan<byte> text)
    {
        // Sound: the bytes are pinned for the call, and ImGui reads [begin, end) without keeping the pointers. An empty
        // writer piece still points into the buffer (at its NUL), where a fixed span would give null.
        fixed (byte* begin = &MemoryMarshal.GetReference(text))
        {
            ImGui.PInvoke.TextUnformatted(begin, begin + text.Length);
        }
    }
}
