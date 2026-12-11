using System;
using System.Linq;
using Brutal.ImGuiApi;
using BrutalEngine.DebugOverlay.Tests.Context;
using BrutalEngine.DebugOverlay.Tests.Cursors;
using BrutalEngine.DebugOverlay.Tests.Recording;
using BrutalEngine.Platform;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

public sealed class LayoutStateTests
{
    [Fact]
    public void Hidden_ReturnsAtOnce()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        LaidOutFrame(fixture, overlay);
        overlay.SetVisible(false);
        fixture.Frame(overlay);
        AssertReturnsAtOnce(fixture, overlay);
    }

    [Theory]
    [InlineData(0, 600)]
    [InlineData(800, 0)]
    public void Minimised_ReturnsAtOnce(int width, int height)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        LaidOutFrame(fixture, overlay);
        fixture.FakeWindow.ChangePixelSize(new WindowSize(width, height));
        fixture.Frame(overlay);
        AssertReturnsAtOnce(fixture, overlay);
    }

    [Fact]
    public void WithoutBeginFrame_DoesNothing()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        // Before any BeginFrame, then a second Layout for one BeginFrame.
        AssertReturnsAtOnce(fixture, overlay);
        LaidOutFrame(fixture, overlay);
        AssertReturnsAtOnce(fixture, overlay);
    }

    [Fact]
    public void Layout_FinishesFrameForRecord()
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Host.Frame(rig.Overlay);

        rig.Overlay.Layout(new OverlayStats { Schedules = Schedules() });
        RecordRig.Recorded recorded = rig.Record(target);

        Assert.False(OverlayFixture.ReadContext(rig.Overlay, context => (bool)context.WithinFrameScope));
        Assert.True(recorded.Stats.DrawCalls > 0);
        Assert.True(recorded.Stats.Vertices > 0);
        Assert.Contains("Frame timings", OverlayFixture.ReadContext(rig.Overlay, _ => ImGuiProbe.WindowNames()));
        Assert.Equal(1, OverlayFixture.ReadContext(rig.Overlay, context => context.FrameCount));
    }

    [Fact]
    public void Layout_RunsTheCursorStep()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        CursorTests.Capture(fixture, overlay);
        OverlayFixture.Draw(overlay, () => ImGui.SetMouseCursor(ImGuiMouseCursor.Hand));

        overlay.Layout(default);

        Assert.Equal([SystemCursor.Pointer], fixture.Platform.CursorCalls);
    }

    [Fact]
    public void Layout_PushesTheBeginFrameDelta()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay, TimeSpan.FromMilliseconds(25));

        overlay.Layout(default);

        Assert.Equal([25f], overlay.Timings.Model.Deltas.ToArray());
        Assert.Equal(25, overlay.Timings.Model.Summarise().LastMilliseconds);
    }

    [Fact]
    public void Layout_HistoryKeepsFramesFromBeforeHiding()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay, TimeSpan.FromMilliseconds(10));
        overlay.Layout(default);
        overlay.SetVisible(false);
        fixture.Frame(overlay, TimeSpan.FromMilliseconds(99));
        overlay.Layout(default);
        overlay.SetVisible(true);
        fixture.Frame(overlay, TimeSpan.FromMilliseconds(30));

        overlay.Layout(default);

        // The hidden frame's delta isn't in the history; the one from before hiding still is.
        Assert.Equal([10f, 30f], overlay.Timings.Model.Deltas.ToArray());
    }

    [Fact]
    public void Layout_StartsTextEmptyEachFrame()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        overlay.Layout(new OverlayStats { Schedules = Schedules() });
        string[] first = TimingText.Lines(overlay);
        int length = overlay.Timings.Text.Length;

        fixture.Frame(overlay);
        overlay.Layout(new OverlayStats { Schedules = Schedules() });

        Assert.True(length > 0);
        Assert.Equal(length, overlay.Timings.Text.Length);
        Assert.Equal(first.Length, TimingText.Lines(overlay).Length);
    }

    [Fact]
    public void Layout_FullTextBuffer_ShowsWhatFitted()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        string longName = new('s', 4000);
        SystemTiming[] systems = [.. Enumerable.Range(0, 8).Select(i => new SystemTiming(longName + i, TimeSpan.FromMilliseconds(i)))];

        overlay.Layout(new OverlayStats { Schedules = new OverlayScheduleTimings[] { new("Update", 1, systems) } });

        // Each name with its NUL takes 4,002 bytes, so only some fit in the 16 KiB buffer; the rest are left out whole.
        string[] lines = TimingText.Lines(overlay);
        Assert.InRange(overlay.Timings.Text.Length, 16 * 1024 - 4002, 16 * 1024);
        Assert.All(lines.Where(l => l.StartsWith('s')), l => Assert.Equal(4001, l.Length));
        Assert.Equal(1, OverlayFixture.ReadContext(overlay, context => context.FrameCount));
    }

    /// <summary>Three schedules, the shape the Runtime host passes.</summary>
    internal static OverlayScheduleTimings[] Schedules() =>
    [
        new("FixedUpdate", 2, new SystemTiming[] { new("Physics", TimeSpan.FromMilliseconds(1.25)), new("Triggers", TimeSpan.FromMilliseconds(0.5)) }),
        new("Update", 1, new SystemTiming[] { new("Input", TimeSpan.FromMilliseconds(0.1)), new("Move", TimeSpan.FromMilliseconds(0.75)) }),
        new("PostUpdate", 1, new SystemTiming[] { new("Transforms", TimeSpan.FromMilliseconds(0.2)) }),
    ];

    // Starts a frame and lays it out, so the history holds one delta and ImGui has finished one frame.
    private static void LaidOutFrame(OverlayFixture fixture, Overlay overlay)
    {
        fixture.Frame(overlay);
        overlay.Layout(default);
    }

    // Layout made no ImGui call (each scope makes native calls), rendered no frame and pushed no delta.
    private static void AssertReturnsAtOnce(OverlayFixture fixture, Overlay overlay)
    {
        int calls = fixture.Native.Calls.Count;
        int deltas = overlay.Timings.Model.Count;
        int frames = OverlayFixture.ReadContext(overlay, context => context.FrameCountRendered);
        int afterRead = fixture.Native.Calls.Count;

        overlay.Layout(new OverlayStats { FixedSteps = 1, Schedules = Schedules() });

        Assert.Equal(afterRead, fixture.Native.Calls.Count);
        Assert.True(afterRead > calls);
        Assert.Equal(deltas, overlay.Timings.Model.Count);
        Assert.Equal(frames, OverlayFixture.ReadContext(overlay, context => context.FrameCountRendered));
    }
}
