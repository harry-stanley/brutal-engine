using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Internal;
using Brutal.Numerics;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.DebugOverlay.Internal;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

public sealed class LogPanelTests
{
    [Fact]
    public void NoLogTail_SaysSo()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        LaidOut(fixture, overlay);

        Assert.Null(overlay.LogPanel.Model);
        Assert.Equal(["No log tail"], TimingText.LogLines(overlay));
        Assert.Contains("Log", OverlayFixture.ReadContext(overlay, _ => Context.ImGuiProbe.WindowNames()));
    }

    [Fact]
    public void Create_SizesBuffersFromSink()
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(37, 4099);

        using Overlay overlay = fixture.Create(fixture.Options() with { LogTail = sink });

        Assert.Equal(37, overlay.LogPanel.Model!.CapacityEntries);
        Assert.Equal(4099, overlay.LogPanel.Model.CapacityBytes);
        Assert.Equal(0, overlay.LogPanel.Model.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosedOrCollapsed_CopiesNothing(bool collapse)
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(16, 4096);
        using Overlay overlay = fixture.Create(fixture.Options() with { LogTail = sink });
        LogRecords.Write(sink, LogLevel.Information, "first");
        LaidOut(fixture, overlay);
        Assert.Equal(1, overlay.LogPanel.Model!.Count);
        LogRecords.Write(sink, LogLevel.Information, "second");

        // Hidden, or shown with the log window collapsed: the copy keeps the first entry only.
        Close(fixture, overlay, collapse, closed: true);
        Assert.Equal(1, overlay.LogPanel.Model.Count);
        Assert.Equal(["first"], LogRecords.Messages(overlay.LogPanel.Model));

        // Open again, the next frame copies the tail.
        Close(fixture, overlay, collapse, closed: false);
        Assert.Equal(["first", "second"], LogRecords.Messages(overlay.LogPanel.Model));
    }

    [Fact]
    public void Lines_DrawnThroughClipper()
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(200, 64 * 1024);
        using Overlay overlay = fixture.Create(fixture.Options() with { LogTail = sink });
        for (int i = 0; i < 200; i++)
        {
            LogRecords.Write(sink, LogLevel.Information, $"line {i}", $"C{i}");
        }

        LaidOut(fixture, overlay, frames: 3);

        // The dropped count, then one prefix per line drawn: only the visible ones, which are the newest, since the view
        // starts at the bottom, consecutive and in order.
        string[] lines = TimingText.LogLines(overlay);
        Assert.Equal("0 dropped", lines[0]);
        string[] prefixes = lines[1..];
        Assert.InRange(prefixes.Length, 5, 60);
        string[] expected = [.. Enumerable.Range(200 - prefixes.Length, prefixes.Length).Select(i => $"10:20:30.400 INFO [C{i}] ")];
        Assert.Equal(expected, prefixes);

        // Every line one fixed height: the clipper sizes the content for all 200.
        (float content, float lineHeight) = OverlayFixture.ReadContext(overlay, context => (LinesWindow(context).ContentSize.Y, ImGui.GetTextLineHeightWithSpacing()));
        Assert.InRange(content, (200 * lineHeight) - 5, 200 * lineHeight);
    }

    [Theory]
    [InlineData("a message that is long enough to be wider than its prefix", false)]
    [InlineData("first line of two\nsecond line", true)]
    public void Line_DrawnAsPrefixMessageAndEllipsisOnOneRow(string message, bool cut)
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(4, 1024);
        using Overlay overlay = fixture.Create(fixture.Options() with { LogTail = sink });
        LogRecords.Write(sink, LogLevel.Warning, message, "Audio");

        LaidOut(fixture, overlay, frames: 2);

        // The row is exactly as wide as the whole line's text: prefix, first line and " …" side by side, no spacing.
        string line = "10:20:30.400 WARN [Audio] " + message.Split('\n')[0] + (cut ? " \u2026" : "");
        Assert.Equal(line, LogRecords.Line(overlay.LogPanel.Model!, 0));
        (float2 content, float textWidth, float lineHeight) = OverlayFixture.ReadContext(overlay, context =>
            (LinesWindow(context).ContentSize, ImGui.CalcTextSize(new ImString(Encoding.UTF8.GetBytes(line))).X, ImGui.GetTextLineHeightWithSpacing()));
        // Each widget's width is rounded to whole pixels on its own, so the sum may differ from the whole text's by a pixel
        // per widget; spacing between them (8 px) or a missing piece would be far more.
        Assert.Equal(textWidth, content.X, 2f);
        Assert.InRange(content.Y, lineHeight - 5, lineHeight);
    }

    [Fact]
    public void FollowsNewLinesWhileAtBottom()
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(400, 64 * 1024);
        using Overlay overlay = fixture.Create(fixture.Options() with { LogTail = sink });
        Write(sink, 0, 100);
        LaidOut(fixture, overlay, frames: 3);
        (float scroll, float max) = Scroll(overlay);
        Assert.True(max > 0);
        Assert.Equal(max, scroll);

        // At the bottom, new lines keep the view at the new bottom.
        Write(sink, 100, 50);
        LaidOut(fixture, overlay, frames: 2);
        (float followed, float grown) = Scroll(overlay);
        Assert.True(grown > max);
        Assert.Equal(grown, followed);
        Assert.EndsWith("[C149] ", TimingText.LogLines(overlay)[^1], StringComparison.Ordinal);

        // Scrolled up, new lines leave the view where it is.
        OverlayFixture.Draw(overlay, () => ScrollTo(0));
        LaidOut(fixture, overlay, frames: 1);
        Write(sink, 150, 50);
        LaidOut(fixture, overlay, frames: 2);
        (float kept, float grownAgain) = Scroll(overlay);
        Assert.True(grownAgain > grown);
        Assert.Equal(0, kept);
    }

    [Fact]
    public void MinimumLevelMenu_SelectsLevel()
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(16, 4096);
        using Overlay overlay = fixture.Create(fixture.Options() with { LogTail = sink });
        foreach (LogLevel level in Enum.GetValues<LogLevel>()[..6])
        {
            LogRecords.Write(sink, level, level.ToString());
        }

        LaidOut(fixture, overlay);
        Assert.Equal(LogLevel.Information, overlay.LogPanel.Model!.MinimumLevel);

        // Open the menu (the window's first item), then pick its fifth entry, Error: each item's rows are a text line apart.
        (float2 combo, float frameHeight) = OverlayFixture.ReadContext(overlay, context => (Named(context, "Log").DC.CursorStartPos, ImGui.GetFrameHeight()));
        Click(fixture, overlay, combo.X + 20f, combo.Y + (frameHeight / 2f));

        // ImGui places a new popup in its second frame.
        LaidOut(fixture, overlay);
        (float2 first, float row, float font) = OverlayFixture.ReadContext(overlay, context =>
            (Named(context, "##Combo_00").DC.CursorStartPos, ImGui.GetTextLineHeightWithSpacing(), ImGui.GetFontSize()));
        Click(fixture, overlay, first.X + 20f, first.Y + (4 * row) + (font / 2f));

        Assert.Equal(LogLevel.Error, overlay.LogPanel.Model.MinimumLevel);
        Assert.Equal(["Error", "Critical"], LogRecords.Messages(overlay.LogPanel.Model));
    }

    [Fact]
    public void Lines_DrawnInTheirLevelsColour()
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(16, 4096);
        using Overlay overlay = fixture.Create(fixture.Options() with { LogTail = sink });
        LogRecords.Write(sink, LogLevel.Debug, "debug line");
        LogRecords.Write(sink, LogLevel.Warning, "warning line\nsecond");
        LogRecords.Write(sink, LogLevel.Error, "error line");
        overlay.LogPanel.Model!.MinimumLevel = LogLevel.Trace;

        LaidOut(fixture, overlay, frames: 2);

        // Each row's glyphs, prefix, message and " …" alike, carry its own level's colour and no other level's.
        LogLevel[] levels = [LogLevel.Debug, LogLevel.Warning, LogLevel.Error];
        uint[][] rows = OverlayFixture.ReadContext(overlay, context => RowColours(context, levels.Length));
        for (int row = 0; row < levels.Length; row++)
        {
            Assert.Equal([Packed(LogWindow.Colour(levels[row]))], rows[row]);
        }
    }

    [Fact]
    public void RefusedPrefix_EmptyLine_KeepsItsHeight()
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(16, 64 * 1024);
        using Overlay overlay = fixture.Create(fixture.Options() with { LogTail = sink });

        // Each prefix takes 3,022 bytes with its NUL, so after "0 dropped" five fit in the 16 KiB text buffer and the
        // rest are refused. Row 5's message is a bare line break: nothing to draw once its prefix is refused. Row 6 is
        // drawn by its message alone.
        string category = new('c', 3000);
        for (int i = 0; i < 5; i++)
        {
            LogRecords.Write(sink, LogLevel.Warning, "fits", category);
        }

        LogRecords.Write(sink, LogLevel.Warning, "\n", category);
        LogRecords.Write(sink, LogLevel.Error, "after", category);

        LaidOut(fixture, overlay, frames: 2);

        // Row 6's glyphs sit in row 6, one fixed line height below row 5, not drawn over it.
        Assert.Equal(5, TimingText.LogLines(overlay).Length - 1);
        uint[][] rows = OverlayFixture.ReadContext(overlay, context => RowColours(context, 7));
        Assert.Empty(rows[5]);
        Assert.Equal([Packed(LogWindow.Colour(LogLevel.Error))], rows[6]);
    }

    [Fact]
    public void Colour_DistinctPerLevel()
    {
        // Trace and Debug grey, Information white, Warning yellow, Error and Critical reds.
        uint[] colours = [.. Enumerable.Range(0, 6).Select(l => Packed(LogWindow.Colour((LogLevel)l)))];

        Assert.Equal(6, colours.Distinct().Count());
        Assert.All(colours, c => Assert.Equal(0xFFu, c >> 24));
        Assert.Equal(0xFFFFFFFFu, colours[(int)LogLevel.Information]);
    }

    private static uint Packed(ImColor8 colour) => Unsafe.BitCast<ImColor8, uint>(colour);

    private static void Write(MemoryLogSink sink, int first, int count)
    {
        for (int i = first; i < first + count; i++)
        {
            LogRecords.Write(sink, LogLevel.Information, $"line {i}", $"C{i}");
        }
    }

    // Hides or shows the overlay, or collapses or expands the log window, then lays out one frame.
    private static void Close(OverlayFixture fixture, Overlay overlay, bool collapse, bool closed)
    {
        if (!collapse)
        {
            overlay.SetVisible(!closed);
        }

        fixture.Frame(overlay);
        if (collapse)
        {
            OverlayFixture.Draw(overlay, () => ImGui.SetWindowCollapsed("Log"u8, closed));
        }

        overlay.Layout(default);
    }

    private static void LaidOut(OverlayFixture fixture, Overlay overlay, int frames = 1)
    {
        for (int i = 0; i < frames; i++)
        {
            fixture.Frame(overlay);
            overlay.Layout(default);
        }
    }

    // Moves the mouse to (x, y), presses and releases the left button there, a laid-out frame after each.
    private static void Click(OverlayFixture fixture, Overlay overlay, float x, float y)
    {
        fixture.Platform.Enqueue(Input.TestEvents.Motion(fixture.FakeWindow.Id, x, y));
        LaidOut(fixture, overlay);
        fixture.Platform.Enqueue(Input.TestEvents.Button(fixture.FakeWindow.Id, Platform.MouseButton.Left, true, x, y));
        LaidOut(fixture, overlay);
        fixture.Platform.Enqueue(Input.TestEvents.Button(fixture.FakeWindow.Id, Platform.MouseButton.Left, false, x, y));
        LaidOut(fixture, overlay);
    }

    private static unsafe ImGuiWindowPtr Named(ImGuiContextPtr context, string name) =>
        context.Windows.Span.ToArray().Single(w => Marshal.PtrToStringUTF8((nint)w.Name) == name);

    // Per row of the lines child, from the top, the distinct level colours its vertices carry; the vertices of other
    // colours (the child's background, borders and scrollbars) are left out.
    private static uint[][] RowColours(ImGuiContextPtr context, int rows)
    {
        uint[] palette = [.. Enumerable.Range(0, 6).Select(l => Packed(LogWindow.Colour((LogLevel)l)))];
        ImGuiWindowPtr window = LinesWindow(context);
        float top = window.DC.CursorStartPos.Y;
        float height = ImGui.GetTextLineHeightWithSpacing();
        ImDrawVert[] vertices = [.. window.DrawList.VtxBuffer.Span.ToArray().Where(v => palette.Contains(v.col))];
        return
        [
            .. Enumerable.Range(0, rows).Select(row => vertices
                .Where(v => v.pos.Y >= top + (row * height) && v.pos.Y < top + ((row + 1) * height))
                .Select(v => v.col).Distinct().ToArray()),
        ];
    }

    // The log window's scrolling child, which holds the lines.
    private static unsafe ImGuiWindowPtr LinesWindow(ImGuiContextPtr context) =>
        context.Windows.Span.ToArray().Single(w => Marshal.PtrToStringUTF8((nint)w.Name)!.StartsWith("Log/lines", StringComparison.Ordinal));

    private static (float Scroll, float Max) Scroll(Overlay overlay) =>
        OverlayFixture.ReadContext(overlay, context => (LinesWindow(context).Scroll.Y, LinesWindow(context).ScrollMax.Y));

    // Scrolls the lines as the mouse wheel would, between frames: no pending scroll target.
    private static void ScrollTo(float y)
    {
        ImGuiWindowPtr window = LinesWindow(ImGui.GetCurrentContext());
        window.Scroll.Y = y;
        window.ScrollTarget.Y = float.MaxValue;
    }
}
