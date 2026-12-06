using System;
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
