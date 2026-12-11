using System;
using System.Diagnostics;
using System.Threading;
using BrutalEngine.Graphics.Conformance.FrameGraph;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Timestamps;

/// <summary>
/// The Timestamps category (docs/design/graphics.md section 15, section 11 for the rules): pass timings arrive without
/// waiting where the device offers timestamp queries, and the unsupported path (always <see langword="false"/>) where it
/// doesn't, on every host, through a device that didn't ask for the feature.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class TimestampTests(ITestOutputHelper output)
{
    // How long the row polls for a frame's results before failing: the device's default GPU timeout, a hang guard only.
    private static readonly TimeSpan _pollLimit = TimeSpan.FromSeconds(10);

    // A device without the feature never reports timings, even for a completed frame. A device that asked for it as
    // optional and got it reports nothing for a frame still open (its labelled passes recorded, its slot holding an
    // earlier frame's completed results), then the submitted frame's timings without any
    // wait or later frame: one per labelled pass, in recording order, with the pass's index among all the frame's passes
    // (an unlabelled pass in between is counted but not timed), its label, and a time that is finite and not negative
    // (all the specification promises about another driver's ticks); and nothing once frames in flight later frames have
    // begun in its slot. A device that asked and didn't get it reports nothing either.
    [Fact]
    public void ResultsWithoutWaiting_OrUnsupported() => ConformanceFixture.Run(fixture =>
    {
        var timings = new PassTiming[4];
        GraphicsDevice without = fixture.Device;
        long unsupportedFrame = RecordFrame(without, new FrameKit(without), dispose: true, without.CreateDebugLabel("first pass"), without.CreateDebugLabel("second pass"));
        Assert.True(without.WaitIdle().IsSuccess);
        Assert.False(without.TryGetPassTimings(unsupportedFrame, timings, out int written));
        Assert.Equal(0, written);

        GraphicsDevice device = fixture.CreateDevice(fixture.Options with { OptionalFeatures = GraphicsFeatures.TimestampQueries }).Value;
        bool supported = (device.Capabilities.Features & GraphicsFeatures.TimestampQueries) != 0;
        output.WriteLine($"Adapter: {device.Adapter.Name}, timestamps: {supported}, period: {device.Capabilities.Limits.TimestampPeriodNanoseconds} ns");
        using var kit = new FrameKit(device);
        DebugLabel first = device.CreateDebugLabel("first pass");
        DebugLabel second = device.CreateDebugLabel("second pass");
        for (int warm = 0; warm < 2; warm++)
        {
            _ = RecordFrame(device, kit, dispose: false, first, second);
        }

        Assert.True(device.WaitIdle().IsSuccess);
        long frame = RecordFrame(device, kit, dispose: false, first, second, open => Assert.False(device.TryGetPassTimings(open, timings, out _)));
        if (!supported)
        {
            Assert.True(device.WaitIdle().IsSuccess);
            Assert.False(device.TryGetPassTimings(frame, timings, out written));
            Assert.Equal(0, written);
            return;
        }

        int polls = 0;
        var clock = Stopwatch.StartNew();
        while (!device.TryGetPassTimings(frame, timings, out written))
        {
            Assert.True(clock.Elapsed < _pollLimit, $"No timings for frame {frame} after {polls} polls.");
            Assert.Equal(frame + 1, device.FrameNumber);
            polls++;
            Thread.Yield();
        }

        output.WriteLine($"Timings after {polls} polls: {timings[0]}, {timings[1]}");
        Assert.Equal(2, written);
        Assert.Equal(new PassTiming(0, first, timings[0].Milliseconds), timings[0]);
        Assert.Equal(new PassTiming(2, second, timings[1].Milliseconds), timings[1]);
        Assert.True(double.IsFinite(timings[0].Milliseconds) && timings[0].Milliseconds >= 0, timings[0].ToString());
        Assert.True(double.IsFinite(timings[1].Milliseconds) && timings[1].Milliseconds >= 0, timings[1].ToString());
        for (int later = 0; later < 2; later++)
        {
            _ = RecordFrame(device, kit, dispose: false);
        }

        Assert.False(device.TryGetPassTimings(frame, timings, out written));
        Assert.Equal(0, written);
    });

    // One frame of three compute passes (labelled first, unlabelled, labelled second when labels are given), each
    // dispatching compute.slang on a storage buffer, then `beforeSubmit` with the frame's number; returns that number.
    private static long RecordFrame(GraphicsDevice device, FrameKit kit, bool dispose, DebugLabel first = default, DebugLabel second = default, Action<long>? beforeSubmit = null)
    {
        BufferHandle storage = kit.Buffer(FrameKit.ComputeWords * 4, BufferUsage.Storage, "timed storage");
        BindGroupHandle group = kit.StorageGroup(new BufferBinding(storage));
        long frame = device.FrameNumber;
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        foreach (DebugLabel label in (ReadOnlySpan<DebugLabel>)[first, default, second])
        {
            kit.Dispatch(commands, group, 4, 3, 2, label);
        }

        beforeSubmit?.Invoke(frame);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        if (dispose)
        {
            kit.Dispose();
        }

        return frame;
    }
}
