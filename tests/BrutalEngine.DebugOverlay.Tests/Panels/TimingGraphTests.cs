using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Internal;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

public sealed class TimingGraphTests
{
    [Fact]
    public void WrappedRing_GraphStartsAtOldest()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(fixture.Options() with { FrameHistory = 16 });

        // 1 to 20 ms into a ring of 16: it holds 5-20 ms, with 17-20 ms in slots 0-3, so the graph's offset is 4.
        for (int ms = 1; ms <= 20; ms++)
        {
            fixture.Frame(overlay, TimeSpan.FromMilliseconds(ms));
            overlay.Layout(default);
        }

        // Read oldest first, the values rise from 5 to 20 ms: the line's left end is lowest (largest y) and its right
        // end highest. Read from slot 0 instead, it would start at 17 ms and end at 16 ms, left end above right end.
        (float leftY, float rightY) = OverlayFixture.ReadContext(overlay, context => PlotEnds(context));
        Assert.True(leftY > rightY, $"The graph's left end (y {leftY}) isn't below its right end (y {rightY}).");
    }

    // The y of the leftmost and rightmost vertices drawn in the graph's line colour in the frame-timings window.
    private static unsafe (float LeftY, float RightY) PlotEnds(ImGuiContextPtr context)
    {
        uint lineColour = Unsafe.BitCast<ImColor8, uint>(ImGui.GetColorU32(ImGuiCol.PlotLines));
        ImGuiWindowPtr window = context.Windows.Span.ToArray().Single(w => Marshal.PtrToStringUTF8((nint)w.Name) == "Frame timings");
        ImDrawVert[] line = [.. window.DrawList.VtxBuffer.Span.ToArray().Where(v => v.col == lineColour)];
        Assert.NotEmpty(line);
        float left = line.Min(v => v.pos.X);
        float right = line.Max(v => v.pos.X);
        return (line.Where(v => v.pos.X == left).Average(v => v.pos.Y), line.Where(v => v.pos.X == right).Average(v => v.pos.Y));
    }
}
