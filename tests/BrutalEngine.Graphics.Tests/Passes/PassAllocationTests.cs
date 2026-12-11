using System;
using System.Globalization;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <summary>
/// Steady frames of a representative pass sequence allocate no managed memory (docs/design/graphics.md sections 9, 11
/// and 14), on a lost device too. The project turns background garbage collection off, which AllocationMeasurementTests
/// guards, so the count is exact.
/// </summary>
public sealed class PassAllocationTests : IDisposable
{
    private const int Frames = 1000;
    private const int WarmUpFrames = 8;

    private readonly DeviceFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void SteadyFrames_DoNotAllocate()
    {
        _fixture.Script.RecordCalls = false;
        _fixture.Script.Capabilities = FakeBackendScript.DefaultCapabilities with { Features = GraphicsFeatures.TimestampQueries };
        GraphicsDevice device = _fixture.Create(_fixture.Options() with { RequiredFeatures = GraphicsFeatures.TimestampQueries });
        var kit = new PassKit(device);
        var timings = new PassTiming[4];

        long checksum = Run(device, kit, timings, Frames + WarmUpFrames, out long allocated);

        Assert.Equal(0, allocated);
        // Each frame reads its own timings once the fake completed it: passes 0 and 1, each 1000 ticks (the fake's default
        // ticks, 1 ns each): 1 + 2000 per frame.
        Assert.Equal((Frames + WarmUpFrames) * 2001L, checksum);

        // A lost device: every call is still checked and nothing is recorded or read, still without allocating.
        _fixture.Script.FailNext(FakeBackendOperation.Execute, new EngineError(ErrorKind.Unavailable, "lost"));
        _ = device.BeginFrame(out CommandList lost);
        _ = device.SubmitFrame(lost);
        Assert.True(device.IsLost);
        checksum = Run(device, kit, timings, Frames + WarmUpFrames, out allocated);

        Assert.Equal(0, allocated);
        Assert.Equal(0, checksum);
    }

    // AC1: 12 labelled passes a frame, past the 8 a slot's pass list starts with. Frame 0 grows every slot's list, so no
    // later frame allocates, the first frame of each later slot included.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ManyLabelledPasses_LaterSlots_DoNotAllocate(int framesInFlight)
    {
        int[] passes = [.. Enumerable.Repeat(12, 4 * framesInFlight)];
        GraphicsDevice device = CreateTimed(framesInFlight);
        long[] allocated = new long[passes.Length];

        int read = RunPasses(device, framesInFlight, Labels(device, 12), passes, allocated);

        Assert.Equal(passes.Sum(), read);
        Assert.Equal(new long[passes.Length - 1], allocated[1..]);
    }

    // AC3: 12 labelled passes a frame, then 20 from frame 5 on, which is in slot 1 at 2 frames in flight and slot 2 at 3.
    // Frames 0 and 5 grow every slot's list, so no other frame allocates.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void PassCountGrowsMidRun_LaterFrames_DoNotAllocate(int framesInFlight)
    {
        int[] passes = [12, 12, 12, 12, 12, 20, 20, 20, 20, 20, 20, 20];
        GraphicsDevice device = CreateTimed(framesInFlight);
        long[] allocated = new long[passes.Length];

        int read = RunPasses(device, framesInFlight, Labels(device, 20), passes, allocated);

        Assert.Equal(passes.Sum(), read);
        (allocated[0], allocated[5]) = (0, 0);
        Assert.Equal(new long[passes.Length], allocated);
    }

    // AC4: without timestamps, labelled passes get no queries, so no list grows: frame 0 warms the path with one labelled
    // pass, and the frames of 12 after it, in every slot, allocate nothing and read no timings.
    [Fact]
    public void TimestampsOff_ManyPasses_DoNotAllocate()
    {
        int[] passes = [1, 12, 12, 12, 12, 12, 12];
        _fixture.Script.RecordCalls = false;
        _fixture.Script.Capabilities = FakeBackendScript.DefaultCapabilities;
        GraphicsDevice device = _fixture.Create(_fixture.Options() with { FramesInFlight = 3 });
        long[] allocated = new long[passes.Length];

        int read = RunPasses(device, 3, Labels(device, 12), passes, allocated);

        Assert.Equal(0, read);
        Assert.Equal(new long[passes.Length - 1], allocated[1..]);
    }

    private GraphicsDevice CreateTimed(int framesInFlight)
    {
        _fixture.Script.RecordCalls = false;
        _fixture.Script.Capabilities = FakeBackendScript.DefaultCapabilities with { Features = GraphicsFeatures.TimestampQueries };
        return _fixture.Create(_fixture.Options() with { RequiredFeatures = GraphicsFeatures.TimestampQueries, FramesInFlight = framesInFlight });
    }

    private static DebugLabel[] Labels(GraphicsDevice device, int count) =>
        [.. Enumerable.Range(0, count).Select(i => device.CreateDebugLabel(string.Create(CultureInfo.InvariantCulture, $"pass {i}")))];

    // Runs one frame per entry of passes, each with that many labelled compute passes, completing it in the fake and
    // reading its timings; allocated receives each frame's bytes. Returns the timings read in total.
    private int RunPasses(GraphicsDevice device, int framesInFlight, DebugLabel[] labels, int[] passes, long[] allocated)
    {
        var timings = new PassTiming[labels.Length];
        int read = 0;
        for (int i = 0; i < passes.Length; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            _ = device.BeginFrame(out CommandList commands);
            for (int pass = 0; pass < passes[i]; pass++)
            {
                commands.BeginComputePass(labels[pass]).End();
            }

            long frame = commands.FrameNumber;
            _ = device.SubmitFrame(commands);
            _fixture.BackendDevice.CompleteFrame((int)(frame % framesInFlight));
            read += device.TryGetPassTimings(frame, timings, out int written) ? written : 0;
            allocated[i] = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        return read;
    }

    // Runs frames of the sequence, measuring the frames after the warm-up: a frame debug group around a labelled render
    // pass that uses every render command and a labelled compute pass that uses every compute command, a frame bind group
    // made each frame, and a timing read of the frame once the fake GPU has finished it.
    private long Run(GraphicsDevice device, PassKit kit, PassTiming[] timings, int frames, out long allocated)
    {
        long checksum = 0;
        long before = 0;
        for (int i = 0; i < frames; i++)
        {
            if (i == WarmUpFrames)
            {
                before = GC.GetAllocatedBytesForCurrentThread();
            }

            _ = device.BeginFrame(out CommandList commands);
            BindGroupHandle frameGroup = device.CreateBindGroup(new BindGroupDescription
            {
                Layout = kit.TextureLayout,
                Entries = kit.FrameEntries,
                Lifetime = BindGroupLifetime.Frame,
            }).TryGetValue(out BindGroupHandle made) ? made : kit.Textures;
            commands.PushDebugGroup(kit.Label);
            RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
            render.SetPipeline(kit.Pipeline);
            render.SetBindGroup(0, frameGroup);
            render.SetBindGroup(1, kit.UniformGroup);
            render.SetVertexBuffer(0, kit.Vertices, i % 16);
            render.SetIndexBuffer(kit.Indices, IndexFormat.Uint16);
            render.SetViewport(new Viewport(0, 0, 64, 32));
            render.SetScissor(new ScissorRect(0, 0, 64, 32));
            render.PushConstants(i);
            render.PushDebugGroup(kit.Inner);
            render.Draw(new DrawArguments(3));
            render.DrawIndexed(new DrawIndexedArguments(6));
            render.PopDebugGroup();
            render.SetPipeline(kit.Stranger);
            render.End();
            ComputePassEncoder compute = commands.BeginComputePass(kit.Inner);
            compute.SetPipeline(kit.Compute);
            compute.SetBindGroup(0, kit.Textures);
            compute.SetBindGroup(1, kit.UniformGroup);
            compute.PushConstants((long)i, 8);
            compute.Dispatch(4, 2);
            compute.End();
            commands.PopDebugGroup();
            long frame = commands.FrameNumber;
            _ = device.SubmitFrame(commands);
            _fixture.BackendDevice.CompleteFrame((int)(frame % 2));
            if (device.TryGetPassTimings(frame, timings, out int written))
            {
                for (int t = 0; t < written; t++)
                {
                    checksum += timings[t].PassIndex + (long)Math.Round(timings[t].Milliseconds * 1e6);
                }
            }
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        return checksum;
    }
}
