using System;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.DebugOverlay.Tests.Panels;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Allocation;

/// <summary>
/// <c>Layout</c>'s zero-allocation rule for the frame-timings window (docs/design/debug-overlay.md section 5). Not run in
/// parallel with other tests: another overlay holding the ImGui lock would make this thread wait, and a contended lock
/// allocates.
/// </summary>
[Collection(nameof(TimingAllocationTests))]
[CollectionDefinition(nameof(TimingAllocationTests), DisableParallelization = true)]
public sealed class TimingAllocationTests
{
    private const int WarmUpFrames = 50;
    private const int MeasuredFrames = 1000;

    [Fact]
    public void Layout_SteadyFrames_DoNotAllocate()
    {
        // The real native seam: the fixture's counting seam records every call, which allocates.
        using var fixture = new OverlayFixture();
        using Overlay overlay = Overlay.Create(fixture.Options(), new ImGuiNative(), fixture.Allocator).Value;
        OverlayScheduleTimings[] schedules = LayoutStateTests.Schedules();

        // Warm-up: the window's first use, ImGui's first table and plot, and the first-call costs of each path.
        for (int i = 0; i < WarmUpFrames; i++)
        {
            overlay.BeginFrame(Input(i));
            overlay.Layout(new OverlayStats { FixedSteps = i % 3, SpiralCount = i, Schedules = schedules });
        }

        // Only Layout is measured: BeginFrame's own rule belongs to the whole-frame test. The deltas vary, so the
        // history wraps (240 by default) and the numbers change from frame to frame.
        long allocated = 0;
        for (int i = 0; i < MeasuredFrames; i++)
        {
            overlay.BeginFrame(Input(i));
            long before = GC.GetAllocatedBytesForCurrentThread();
            overlay.Layout(new OverlayStats { FixedSteps = i % 3, SpiralCount = i, Schedules = schedules });
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
        Assert.Equal(240, overlay.Timings.Model.Count);
        Assert.Contains("PostUpdate: 1 run, times (ms)", TimingText.Lines(overlay));
    }

    private static OverlayInput Input(int frame) =>
        new() { Events = default, Delta = TimeSpan.FromTicks(160_000 + (frame % 7 * 1_000)) };
}
