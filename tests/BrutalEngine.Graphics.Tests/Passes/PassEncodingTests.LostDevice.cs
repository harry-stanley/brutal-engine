using System;
using BrutalEngine.Core;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <content>
/// Every check still runs on a lost device (docs/design/graphics.md section 9, "Order of the checks"): each row here is
/// a check the lost-device frame must still make, with nothing reaching the backend. The render pass rows of the part
/// that added BeginRenderPass live here, a part up, for the size gate.
/// </content>
public sealed partial class PassEncodingTests
{
    [Fact]
    public void LostDevice_ChecksAttachmentsAndCopies()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        TextureHandle doomedTexture = kit.Texture(TextureFormat.Rgba8Unorm, TextureUsage.ColorTarget, "doomed");
        TextureViewHandle doomed = device.GetDefaultView(doomedTexture);
        device.Destroy(doomedTexture);
        TextureViewHandle msaaDepth = device.GetDefaultView(kit.Texture(TextureFormat.Depth32Float, TextureUsage.DepthStencilTarget, "msaa depth", 4));
        Lose(device);
        int calls = _fixture.BackendDevice.Calls.Count;
        int plans = _fixture.BackendDevice.Plans.Count;
        Assert.Equal(FrameStatus.DeviceLost, device.BeginFrame(out CommandList commands));
        ColorAttachment live = new(kit.ColorView, LoadOp.Clear, StoreOp.Store);

        // The attachment checks: a stale view after a live one, an undefined load operation, a depth clear above 1 and a
        // depth attachment whose sample count differs. None of them opens a pass.
        StaleHandleException stale = Assert.Throws<StaleHandleException>(() => commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new[] { live, new ColorAttachment(doomed, LoadOp.Clear, StoreOp.Store) } }));
        Assert.Equal(doomed.Value, stale.Handle);
        Assert.Throws<ArgumentOutOfRangeException>(() => commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new[] { live, new ColorAttachment(kit.ColorView, (LoadOp)3, StoreOp.Store) } }));
        Assert.Throws<ArgumentOutOfRangeException>(() => commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new[] { live }, Depth = new DepthAttachment(kit.DepthView, LoadOp.Clear, StoreOp.Store, 1.01f) }));
        Assert.Throws<ArgumentException>(() => commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new[] { live }, Depth = new DepthAttachment(msaaDepth, LoadOp.Clear, StoreOp.Store) }));

        // No pass opened, so a valid one begins; while it is open a copy is refused, as on a healthy device.
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        InvalidOperationException copy = Assert.Throws<InvalidOperationException>(() => commands.CopyBufferToBuffer(new BufferCopy { Source = kit.Copies, Destination = kit.Copies, DestinationOffset = 128, Size = 64 }));
        Assert.Contains("pass 0 is open", copy.Message, StringComparison.Ordinal);
        render.End();
        Assert.Equal(FrameStatus.DeviceLost, device.SubmitFrame(commands));

        Assert.Equal(calls, _fixture.BackendDevice.Calls.Count);
        Assert.Equal(plans, _fixture.BackendDevice.Plans.Count);
    }

    [Fact]
    public void LostDevice_ChecksDebugGroupsAndDispatch()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        var stale = new DebugLabel(new Handle(40, 1));
        Lose(device);
        int calls = _fixture.BackendDevice.Calls.Count;
        int plans = _fixture.BackendDevice.Plans.Count;
        Assert.Equal(FrameStatus.DeviceLost, device.BeginFrame(out CommandList commands));

        // Labels, balance and the dispatch's pipeline are still checked; each refused call leaves the state as it was.
        Assert.Throws<ArgumentException>(() => commands.PushDebugGroup(default));
        Assert.Throws<InvalidOperationException>(commands.PopDebugGroup);
        Assert.Throws<StaleHandleException>(() => commands.BeginComputePass(stale));
        commands.PushDebugGroup(kit.Label);
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        Assert.Throws<StaleHandleException>(() => render.PushDebugGroup(stale));
        Assert.Throws<InvalidOperationException>(render.PopDebugGroup);
        render.End();
        ComputePassEncoder compute = commands.BeginComputePass();
        Assert.Throws<InvalidOperationException>(() => compute.Dispatch(1));
        compute.End();
        commands.PopDebugGroup();
        Assert.Equal(FrameStatus.DeviceLost, device.SubmitFrame(commands));

        Assert.Equal(calls, _fixture.BackendDevice.Calls.Count);
        Assert.Equal(plans, _fixture.BackendDevice.Plans.Count);
    }

    [Fact]
    public void LostDevice_ChecksPipelineAndGroupRules()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        GraphicsPipelineHandle mismatched = kit.Graphics(kit.Layout, [TextureFormat.Bgra8Unorm], TextureFormat.Depth32Float, "mismatched");
        Lose(device);
        int calls = _fixture.BackendDevice.Calls.Count;
        int plans = _fixture.BackendDevice.Plans.Count;
        Assert.Equal(FrameStatus.DeviceLost, device.BeginFrame(out CommandList commands));

        // The attachment match, the group's layout, the sampling rule, the push-constant range and the declared groups.
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        Assert.Throws<InvalidOperationException>(() => render.SetPipeline(mismatched));
        render.SetPipeline(kit.Pipeline);
        Assert.Throws<InvalidOperationException>(() => render.SetBindGroup(0, kit.UniformGroup));
        Assert.Throws<InvalidOperationException>(() => render.SetBindGroup(0, kit.AttachmentGroup));
        Assert.Throws<InvalidOperationException>(() => render.PushConstants(1, 13));
        render.SetBindGroup(0, kit.Textures);
        render.SetVertexBuffer(0, kit.Vertices);
        InvalidOperationException draw = Assert.Throws<InvalidOperationException>(() => render.Draw(new DrawArguments(3)));
        Assert.Contains("index 1", draw.Message, StringComparison.Ordinal);
        render.End();
        Assert.Equal(FrameStatus.DeviceLost, device.SubmitFrame(commands));

        Assert.Equal(calls, _fixture.BackendDevice.Calls.Count);
        Assert.Equal(plans, _fixture.BackendDevice.Plans.Count);
    }

    // Loses the device through a failed Execute.
    private void Lose(GraphicsDevice device)
    {
        _fixture.Script.FailNext(FakeBackendOperation.Execute, new EngineError(ErrorKind.Unavailable, "lost"));
        _ = device.BeginFrame(out CommandList lostFrame);
        _ = device.SubmitFrame(lostFrame);
        Assert.True(device.IsLost);
    }
}
