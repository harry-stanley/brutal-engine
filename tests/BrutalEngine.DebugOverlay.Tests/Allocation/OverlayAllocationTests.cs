using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.DebugOverlay.Tests.Panels;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Allocation;

/// <summary>
/// The overlay's zero-allocation rule over whole frames: <c>BeginFrame</c>, <c>Layout</c> and <c>Record</c> with both
/// panels open (docs/design/debug-overlay.md section 5, "Proof"). In the timing rows' non-parallel collection: another
/// overlay holding the ImGui lock would make this thread wait, and a contended lock allocates.
/// </summary>
[Collection(nameof(TimingAllocationTests))]
public sealed class OverlayAllocationTests
{
    private const int WarmUpFrames = 60;
    private const int MeasuredFrames = 1000;

    [Fact]
    public void SteadyFrames_DoNotAllocate()
    {
        // The real native seam: the fixture's counting seam records every call, which allocates.
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(64, 8 * 1024);
        using Overlay overlay = Overlay.Create(fixture.Options() with { LogTail = sink }, new ImGuiNative(), fixture.Allocator).Value;
        using var frames = new FullFrames(fixture, overlay, sink);

        // Warm-up: each window's first use, ImGui's first table, plot, combo, child and clipper, the pipeline and the font
        // texture, and the first-call costs of each path.
        for (int i = 0; i < WarmUpFrames; i++)
        {
            _ = frames.Run(i);
        }

        // Every frame logs a new entry, cycles the minimum level through every level and the GPU part through its three
        // states, so each level's colour, the cut and uncut lines and each GPU state run in the measured window.
        long allocated = 0;
        for (int i = 0; i < MeasuredFrames; i++)
        {
            allocated += frames.Run(i);
        }

        Assert.Equal(0, allocated);
        Assert.Equal(0, frames.RecordFailures);
        Assert.Equal(WarmUpFrames + MeasuredFrames, frames.FramesDrawn);
        Assert.True(sink.DroppedCount > MeasuredFrames);
        Assert.Contains($"{overlay.LogPanel.Model!.Dropped} dropped", TimingText.LogLines(overlay));
    }

    [Fact]
    public void HiddenFrames_DoNotAllocate()
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(64, 8 * 1024);
        using Overlay overlay = Overlay.Create(fixture.Options() with { LogTail = sink, StartVisible = false }, new ImGuiNative(), fixture.Allocator).Value;
        using var frames = new FullFrames(fixture, overlay, sink);
        for (int i = 0; i < WarmUpFrames; i++)
        {
            _ = frames.Run(i);
        }

        long allocated = 0;
        for (int i = 0; i < MeasuredFrames; i++)
        {
            allocated += frames.Run(i);
        }

        Assert.Equal(0, allocated);
        Assert.Equal(0, frames.RecordFailures);
        Assert.Equal(0, frames.FramesDrawn);
        Assert.Equal(0, overlay.LogPanel.Model!.Count);
    }
}
