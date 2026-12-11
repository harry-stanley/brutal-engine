using System;
using System.Globalization;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <summary>
/// Per-pass GPU timings (docs/design/graphics.md section 11): two query indices per labelled pass, numbered from 0 in each
/// frame, and <see cref="GraphicsDevice.TryGetPassTimings"/>, which never waits and reads only completed frames whose
/// slot wasn't reused.
/// </summary>
public sealed class PassTimingTests : IDisposable
{
    private const double Period = 2.5;

    private readonly DeviceFixture _fixture = new();

    public PassTimingTests()
    {
        _fixture.Script.RecordPlans = true;
        _fixture.Script.Capabilities = FakeBackendScript.DefaultCapabilities with
        {
            Features = GraphicsFeatures.TimestampQueries,
            Limits = FakeBackendScript.DefaultCapabilities.Limits with { TimestampPeriodNanoseconds = Period },
        };
        // Query i of frame f reads f * 1,000,000 + i * i * 1000 + i ticks, so each pass's duration depends on its indices.
        _fixture.Script.TimestampTicks = static (frame, index) => (ulong)((frame * 1_000_000) + (index * index * 1000) + index);
    }

    public void Dispose() => _fixture.Dispose();

    public static TheoryData<int> FramesInFlight() => [1, 2, 3];

    [Fact]
    public void Indices_AndConversion()
    {
        GraphicsDevice device = Create();
        var kit = new PassKit(device);

        // Frame 0: a labelled render pass, an unlabelled compute pass, a labelled compute pass, an unlabelled render pass.
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginRenderPass(kit.Pass()).End();
        commands.BeginComputePass().End();
        commands.BeginComputePass(kit.Inner).End();
        commands.BeginRenderPass(kit.Pass() with { Label = default }).End();
        _ = device.SubmitFrame(commands);
        Assert.Equal([(0, 1), (-1, -1), (2, 3), (-1, -1)], Queries());

        // Frame 1 numbers its queries from 0 again.
        _ = device.BeginFrame(out commands);
        commands.BeginComputePass(kit.Label).End();
        _ = device.SubmitFrame(commands);
        Assert.Equal([(0, 1)], Queries());
        Assert.True(device.WaitIdle().IsSuccess);

        // Pass 0 spans queries 0 and 1: 1001 ticks; pass 2 spans 2 and 3: (9003 - 4002) = 5001 ticks; 2.5 ns per tick.
        var sentinel = new PassTiming(-7, default, -7);
        PassTiming[] timings = [sentinel, sentinel, sentinel];
        Assert.True(device.TryGetPassTimings(0, timings, out int written));
        Assert.Equal(2, written);
        Assert.Equal(new PassTiming(0, kit.Label, 1001 * Period / 1e6), timings[0]);
        Assert.Equal(new PassTiming(2, kit.Inner, 5001 * Period / 1e6), timings[1]);
        Assert.Equal(sentinel, timings[2]);

        // A shorter destination gets the first passes only; frame 1's single pass reads its own frame's ticks.
        PassTiming[] one = [sentinel];
        Assert.True(device.TryGetPassTimings(0, one, out written));
        Assert.Equal((1, new PassTiming(0, kit.Label, 1001 * Period / 1e6)), (written, one[0]));
        Assert.True(device.TryGetPassTimings(1, timings, out written));
        Assert.Equal((1, new PassTiming(0, kit.Label, 1001 * Period / 1e6)), (written, timings[0]));
    }

    [Fact]
    public void ManyLabelledPasses_EachTimed()
    {
        GraphicsDevice device = Create();
        var kit = new PassKit(device);

        // 40 labelled passes, well past the slot list's first size, then one more frame of 40 on the grown lists.
        for (int frame = 0; frame < 2; frame++)
        {
            _ = device.BeginFrame(out CommandList commands);
            for (int pass = 0; pass < 40; pass++)
            {
                commands.BeginComputePass(pass % 2 == 0 ? kit.Label : kit.Inner).End();
            }

            _ = device.SubmitFrame(commands);
        }

        Assert.True(device.WaitIdle().IsSuccess);
        Assert.Equal(Enumerable.Range(0, 40).Select(pass => (2 * pass, (2 * pass) + 1)), Queries());
        var timings = new PassTiming[50];
        Assert.True(device.TryGetPassTimings(1, timings, out int written));
        Assert.Equal(40, written);
        for (int pass = 0; pass < 40; pass++)
        {
            // Queries 2p and 2p + 1: ((2p + 1)^2 - (2p)^2) * 1000 + 1 ticks.
            long ticks = ((((2 * pass) + 1) * ((2 * pass) + 1)) - (4 * pass * pass)) * 1000 + 1;
            Assert.Equal(new PassTiming(pass, pass % 2 == 0 ? kit.Label : kit.Inner, ticks * Period / 1e6), timings[pass]);
        }
    }

    [Theory]
    [MemberData(nameof(FramesInFlight))]
    public void ManyLabelledPasses_EverySlotReportsAll(int framesInFlight)
    {
        GraphicsDevice device = Create(framesInFlight);
        DebugLabel[] labels = [.. Enumerable.Range(0, 20).Select(i => device.CreateDebugLabel(string.Create(CultureInfo.InvariantCulture, $"pass {i}")))];

        // One frame in each slot, of 12 labelled passes: past the 8 a slot's list starts with, so the first grows them all.
        for (int frame = 0; frame < framesInFlight; frame++)
        {
            RecordLabelled(device, labels, frame, 12);
        }

        Assert.True(device.WaitIdle().IsSuccess);
        for (int frame = 0; frame < framesInFlight; frame++)
        {
            AssertLabelled(device, labels, frame, 12);
        }

        // The next frame, back in slot 0, has 20 and grows every list again while the other slots still hold their frames.
        RecordLabelled(device, labels, framesInFlight, 20);
        Assert.True(device.WaitIdle().IsSuccess);
        for (int frame = 1; frame <= framesInFlight; frame++)
        {
            AssertLabelled(device, labels, frame, frame == framesInFlight ? 20 : 12);
        }
    }

    [Theory]
    [MemberData(nameof(FramesInFlight))]
    public void FalseUntilCompleteAndWhenTooOld(int framesInFlight)
    {
        GraphicsDevice device = Create(framesInFlight);
        var kit = new PassKit(device);
        FakeBackendDevice backend = _fixture.BackendDevice;
        var timings = new PassTiming[4];

        // Open: refused without asking the backend.
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginComputePass(kit.Label).End();
        Assert.False(device.TryGetPassTimings(0, timings, out int written));
        Assert.Equal((0, 0), (written, Reads()));

        // Submitted but not complete: the backend says no, without waiting.
        _ = device.SubmitFrame(commands);
        Assert.False(device.TryGetPassTimings(0, timings, out written));
        Assert.Equal((0, 1), (written, Reads()));
        Assert.Equal(-1, device.CompletedFrameNumber);

        // Complete: read, before CompletedFrameNumber reaches it.
        backend.CompleteFrame(0);
        Assert.True(device.TryGetPassTimings(0, timings, out written));
        Assert.Equal(1, written);
        Assert.Equal(-1, device.CompletedFrameNumber);

        // Still readable while the frames after it use the other slots, up to the last before its slot comes round.
        for (int frame = 1; frame < framesInFlight; frame++)
        {
            _ = device.BeginFrame(out commands);
            _ = device.SubmitFrame(commands);
            Assert.True(device.TryGetPassTimings(0, timings, out written));
        }

        // A later frame begun in its slot reuses its queries: refused without asking the backend, as is a future frame.
        _ = device.BeginFrame(out commands);
        int reads = Reads();
        Assert.False(device.TryGetPassTimings(0, timings, out written));
        Assert.False(device.TryGetPassTimings(framesInFlight + 5, timings, out written));
        Assert.Equal((0, reads), (written, Reads()));
        _ = device.SubmitFrame(commands);
    }

    [Fact]
    public void FrameWithoutLabelledPasses_TrueWithNoneOnceComplete()
    {
        GraphicsDevice device = Create();
        var kit = new PassKit(device);
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginRenderPass(kit.Pass() with { Label = default }).End();
        _ = device.SubmitFrame(commands);
        var timings = new PassTiming[2];

        Assert.False(device.TryGetPassTimings(0, timings, out int written));
        Assert.True(device.WaitIdle().IsSuccess);
        Assert.True(device.TryGetPassTimings(0, timings, out written));

        Assert.Equal(0, written);
        Assert.Equal(2, Reads());
    }

    [Fact]
    public void WithoutFeature_AlwaysFalse()
    {
        _fixture.Script.Capabilities = FakeBackendScript.DefaultCapabilities;
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginRenderPass(kit.Pass()).End();
        commands.BeginComputePass(kit.Label).End();
        _ = device.SubmitFrame(commands);
        Assert.True(device.WaitIdle().IsSuccess);

        Assert.False(device.TryGetPassTimings(0, new PassTiming[2], out int written));

        Assert.Equal(0, written);
        Assert.Equal([(-1, -1), (-1, -1)], Queries());
        Assert.Equal(0, Reads());
    }

    [Fact]
    public void LostDevice_False()
    {
        GraphicsDevice device = Create();
        var kit = new PassKit(device);
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginComputePass(kit.Label).End();
        _ = device.SubmitFrame(commands);
        Assert.True(device.WaitIdle().IsSuccess);
        Assert.True(device.TryGetPassTimings(0, new PassTiming[1], out _));
        _fixture.Script.FailNext(FakeBackendOperation.Execute, new EngineError(ErrorKind.Unavailable, "lost"));
        _ = device.BeginFrame(out commands);
        _ = device.SubmitFrame(commands);
        int reads = Reads();

        Assert.False(device.TryGetPassTimings(0, new PassTiming[1], out int written));

        Assert.Equal((0, reads), (written, Reads()));
    }

    [Fact]
    public void LargeAndWrappedTicks_ConvertExactly()
    {
        // Pass 0 starts at 2^60, where doubles are 256 apart; pass 1 starts just before the 64-bit counter wraps.
        _fixture.Script.TimestampTicks = static (_, index) => index switch
        {
            0 => 1UL << 60,
            1 => (1UL << 60) + 1001,
            2 => ulong.MaxValue - 499,
            _ => 500,
        };
        GraphicsDevice device = Create();
        var kit = new PassKit(device);
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginComputePass(kit.Label).End();
        commands.BeginComputePass(kit.Inner).End();
        _ = device.SubmitFrame(commands);
        Assert.True(device.WaitIdle().IsSuccess);
        var timings = new PassTiming[2];

        Assert.True(device.TryGetPassTimings(0, timings, out int written));

        Assert.Equal(2, written);
        Assert.Equal(1001 * Period / 1e6, timings[0].Milliseconds);
        Assert.Equal(1000 * Period / 1e6, timings[1].Milliseconds);
    }

    [Fact]
    public void ReusedSlot_ReadsOnlyItsOwnFrame()
    {
        GraphicsDevice device = Create();
        var kit = new PassKit(device);

        // Frame 0 has two labelled passes in slot 0; frame 2 comes back to slot 0 with one.
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginComputePass(kit.Label).End();
        commands.BeginComputePass(kit.Label).End();
        _ = device.SubmitFrame(commands);
        _ = device.BeginFrame(out commands);
        _ = device.SubmitFrame(commands);
        _ = device.BeginFrame(out commands);
        commands.BeginComputePass(kit.Inner).End();
        _ = device.SubmitFrame(commands);
        Assert.Equal([(0, 1)], Queries());
        Assert.True(device.WaitIdle().IsSuccess);
        var timings = new PassTiming[3];

        Assert.True(device.TryGetPassTimings(2, timings, out int written));

        // Queries 0 and 1 of frame 2: 1001 ticks.
        Assert.Equal(1, written);
        Assert.Equal(new PassTiming(0, kit.Inner, 1001 * Period / 1e6), timings[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NegativeFrame_ThrowsBeforeLostAndFeatureChecks(bool lost)
    {
        GraphicsDevice device;
        if (lost)
        {
            device = Create();
            _fixture.Script.FailNext(FakeBackendOperation.Execute, new EngineError(ErrorKind.Unavailable, "lost"));
            _ = device.BeginFrame(out CommandList commands);
            _ = device.SubmitFrame(commands);
            Assert.True(device.IsLost);
        }
        else
        {
            _fixture.Script.Capabilities = FakeBackendScript.DefaultCapabilities;
            device = _fixture.Create();
        }

        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(() => device.TryGetPassTimings(-1, new PassTiming[1], out _));

        Assert.Equal("frameNumber", thrown.ParamName);
        Assert.Equal(0, Reads());
    }

    [Fact]
    public void NegativeFrame_Throws()
    {
        GraphicsDevice device = Create();

        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(() => device.TryGetPassTimings(-1, new PassTiming[1], out _));

        Assert.Equal("frameNumber", thrown.ParamName);
        Assert.Equal(0, Reads());
    }

    private GraphicsDevice Create(int framesInFlight = 2) =>
        _fixture.Create(_fixture.Options() with { RequiredFeatures = GraphicsFeatures.TimestampQueries, FramesInFlight = framesInFlight });

    // A frame of an unlabelled compute pass, then count labelled ones; frame f's pass p is labelled (f + p) % 20, so each
    // frame's labels start at another one.
    private static void RecordLabelled(GraphicsDevice device, DebugLabel[] labels, int frame, int count)
    {
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginComputePass().End();
        for (int pass = 0; pass < count; pass++)
        {
            commands.BeginComputePass(labels[(frame + pass) % labels.Length]).End();
        }

        _ = device.SubmitFrame(commands);
    }

    // The frame's timings are its count labelled passes, in order: pass p is the frame's pass p + 1, after the unlabelled
    // one, and spans queries 2p and 2p + 1: ((2p + 1)^2 - (2p)^2) * 1000 + 1 ticks.
    private static void AssertLabelled(GraphicsDevice device, DebugLabel[] labels, int frame, int count)
    {
        var timings = new PassTiming[labels.Length + 1];
        Assert.True(device.TryGetPassTimings(frame, timings, out int written));
        Assert.Equal(count, written);
        for (int pass = 0; pass < count; pass++)
        {
            long ticks = ((4L * pass) + 1) * 1000 + 1;
            Assert.Equal(new PassTiming(pass + 1, labels[(frame + pass) % labels.Length], ticks * Period / 1e6), timings[pass]);
        }
    }

    private int Reads() => _fixture.BackendDevice.Calls.Count(call => call.Operation == FakeBackendOperation.TryReadTimestamps);

    // Each pass's begin and end query indices in the last plan, in order.
    private (int Begin, int End)[] Queries()
    {
        var queries = new System.Collections.Generic.List<(int, int)>();
        int begin = 0;
        var reader = new CommandReader(_fixture.BackendDevice.Plans[^1].Commands);
        while (reader.MoveNext())
        {
            switch (reader.Kind)
            {
                case CommandKind.BeginRenderPass:
                    begin = reader.Payload<BeginRenderPassCommand>().TimestampQueryIndex;
                    break;
                case CommandKind.BeginComputePass:
                    begin = reader.Payload<BeginComputePassCommand>().TimestampQueryIndex;
                    break;
                case CommandKind.EndRenderPass or CommandKind.EndComputePass:
                    queries.Add((begin, reader.Payload<EndPassCommand>().TimestampQueryIndex));
                    break;
            }
        }

        return [.. queries];
    }
}
