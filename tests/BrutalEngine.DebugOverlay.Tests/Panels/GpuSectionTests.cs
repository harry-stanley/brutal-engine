using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

public sealed class GpuSectionTests
{
    [Fact]
    public void TimingOff_SaysUnavailable()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        PassTiming[] passes = [new(0, fixture.Device.CreateDebugLabel("Sprites"), 1.5)];

        // Timing off wins over a frame number and passes, which aren't read.
        string[] lines = LaidOut(fixture, overlay, new OverlayStats { GpuTimingAvailable = false, GpuFrameNumber = 9, GpuPasses = passes });

        Assert.Equal("GPU timing unavailable", lines[^1]);
        Assert.DoesNotContain("Sprites", lines);
        Assert.DoesNotContain("GPU timings pending", lines);
        Assert.Equal("GPU timing unavailable", LaidOut(fixture, overlay, default)[^1]);
    }

    [Fact]
    public void FrameZero_SaysPending()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        PassTiming[] passes = [new(0, fixture.Device.CreateDebugLabel("Sprites"), 1.5)];

        string[] lines = LaidOut(fixture, overlay, new OverlayStats { GpuTimingAvailable = true, GpuFrameNumber = 0, GpuPasses = passes });

        Assert.Equal("GPU timings pending", lines[^1]);
        Assert.DoesNotContain("Sprites", lines);
        Assert.DoesNotContain("GPU timing unavailable", lines);
    }

    [Fact]
    public void Available_ListsPassesUnderFrame()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        DebugLabel sprites = fixture.Device.CreateDebugLabel("Sprites");
        DebugLabel overlayPass = fixture.Device.CreateDebugLabel("DebugOverlay");

        // Recording order, not label order; an unlabelled pass has an empty name; a frame number past 32 bits.
        PassTiming[] passes = [new(3, overlayPass, 0.5), new(0, sprites, 1.25), new(5, default, 2)];
        string[] lines = LaidOut(fixture, overlay, new OverlayStats
        {
            GpuTimingAvailable = true,
            GpuFrameNumber = (1L << 40) + 3,
            GpuPasses = passes,
            Schedules = LayoutStateTests.Schedules(),
        });

        // After the schedules' sections: the header, then name and milliseconds per pass.
        int header = Array.IndexOf(lines, "GPU passes, frame 1099511627779 (ms)");
        Assert.True(header > Array.IndexOf(lines, "Transforms"), "The GPU part follows the schedules.");
        Assert.Equal(["DebugOverlay", "0.50", "Sprites", "1.25", "", "2.00"], lines[(header + 1)..]);
        Assert.DoesNotContain("GPU timings pending", lines);
        Assert.DoesNotContain("GPU timing unavailable", lines);
    }

    [Fact]
    public void Available_NoPasses_ShowsHeaderOnly()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        string[] lines = LaidOut(fixture, overlay, new OverlayStats { GpuTimingAvailable = true, GpuFrameNumber = 1 });

        Assert.Equal("GPU passes, frame 1 (ms)", lines[^1]);
    }

    [Fact]
    public void StaleLabel_ThrowsBeforeAnyImGuiCall()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        DebugLabel live = fixture.Device.CreateDebugLabel("Sprites");
        DebugLabel foreign = ForeignLabel(fixture);
        fixture.Frame(overlay);
        int calls = fixture.Native.Calls.Count;
        PassTiming[] passes = [new(0, live, 1), new(1, foreign, 1)];

        // The bad label after a good one, so a check that stops at the first pass can't pass.
        Assert.Throws<StaleHandleException>(() => overlay.Layout(new OverlayStats { GpuTimingAvailable = true, GpuFrameNumber = 4, GpuPasses = passes }));

        // No ImGui call, so the frame is still open and a correct Layout finishes it.
        Assert.Equal(calls, fixture.Native.Calls.Count);
        Assert.Equal(0, overlay.Timings.Model.Count);
        overlay.Layout(new OverlayStats { GpuTimingAvailable = true, GpuFrameNumber = 4, GpuPasses = passes.AsSpan(0, 1) });
        Assert.Equal(1, OverlayFixture.ReadContext(overlay, context => context.FrameCountRendered));
    }

    [Theory]
    [InlineData(false, 4L)]
    [InlineData(true, 0L)]
    public void StaleLabel_NotRead_WhenNoTableShown(bool available, long frame)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        PassTiming[] passes = [new(0, ForeignLabel(fixture), 1)];

        string[] lines = LaidOut(fixture, overlay, new OverlayStats { GpuTimingAvailable = available, GpuFrameNumber = frame, GpuPasses = passes });

        Assert.Equal(available ? "GPU timings pending" : "GPU timing unavailable", lines[^1]);
    }

    // A label the fixture's device never interned: the third of another device's.
    private static DebugLabel ForeignLabel(OverlayFixture fixture)
    {
        using GraphicsDevice other = GraphicsDevice.Create(new FakeGraphicsBackend(new FakeBackendScript()), new GraphicsDeviceOptions { Logger = fixture.Logger }).Value;
        _ = other.CreateDebugLabel("a");
        _ = other.CreateDebugLabel("b");
        return other.CreateDebugLabel("c");
    }

    private static string[] LaidOut(OverlayFixture fixture, Overlay overlay, in OverlayStats stats)
    {
        fixture.Frame(overlay);
        overlay.Layout(stats);
        return TimingText.Lines(overlay);
    }
}
