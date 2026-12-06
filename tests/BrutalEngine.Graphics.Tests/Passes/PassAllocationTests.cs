using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <summary>
/// Steady frames of a representative pass sequence allocate no managed memory (docs/design/graphics.md sections 9 and
/// 14), on a lost device too. The project turns background garbage collection off, which AllocationMeasurementTests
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
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);

        Run(device, kit, Frames + WarmUpFrames, out long allocated);

        Assert.Equal(0, allocated);

        // A lost device: every call is still checked and nothing is recorded, still without allocating.
        _fixture.Script.FailNext(FakeBackendOperation.Execute, new EngineError(ErrorKind.Unavailable, "lost"));
        _ = device.BeginFrame(out CommandList lost);
        _ = device.SubmitFrame(lost);
        Assert.True(device.IsLost);
        Run(device, kit, Frames + WarmUpFrames, out allocated);

        Assert.Equal(0, allocated);
    }

    // Runs frames of the sequence, measuring the frames after the warm-up: a frame debug group around a labelled render
    // pass that uses every render command and a labelled compute pass that uses every compute command, and a frame bind
    // group made each frame.
    private static void Run(GraphicsDevice device, PassKit kit, int frames, out long allocated)
    {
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
            _ = device.SubmitFrame(commands);
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
