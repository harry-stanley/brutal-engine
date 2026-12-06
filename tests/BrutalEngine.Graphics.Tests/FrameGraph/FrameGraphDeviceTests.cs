using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using BrutalEngine.Graphics.Tests.Backend;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.Graphics.Tests.Passes;
using BrutalEngine.Graphics.Tests.Swapchains;
using BrutalEngine.TestUtilities;
using Xunit;
using Op = BrutalEngine.TestUtilities.FakeBackendOperation;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>
/// The device's planner plumbing (docs/design/graphics.md section 10): what it registers at creation, when a destroyed
/// object's entry goes, the refusal of a subresource in two states, and recovery.
/// </summary>
public sealed class FrameGraphDeviceTests : IDisposable
{
    private readonly DeviceFixture _fixture = new();
    private readonly GraphicsDevice _device;
    private readonly PassKit _kit;

    public FrameGraphDeviceTests()
    {
        _fixture.Script.RecordPlans = true;
        _device = _fixture.Create();
        _kit = new PassKit(_device);
    }

    public void Dispose()
    {
        _device.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void Submit_RecordedPass_PlanHasItsBarrier()
    {
        _ = _device.BeginFrame(out CommandList commands);
        RenderPassEncoder pass = _kit.BeginDrawable(commands);
        pass.Draw(new DrawArguments(3));
        pass.End();

        Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));

        List<string> plan = TransitionText.Lines(_fixture.BackendDevice.Plans[^1].Commands);
        Assert.Equal(
            $"Barrier: t{Id(_kit.Color)}[m0+1,l0+1] Undefined>ColorTarget; t{Id(_kit.Depth)}[m0+1,l0+1] Undefined>DepthReadWrite; t{Id(_kit.Sampled)}[m0+1,l0+1] Undefined>SampledRead@F; b{Id(_kit.Uniforms)} Undefined>UniformRead@V; b{Id(_kit.Vertices)} Undefined>VertexBuffer",
            plan[0]);
        Assert.Equal("BeginRenderPass", plan[1]);
    }

    [Fact]
    public void SubmitFrame_CopyWithinOneSubresource_ThrowsAndFrameStaysOpen()
    {
        TextureHandle texture = _device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 8, Height = 8, Usage = TextureUsage.CopySource | TextureUsage.CopyDestination, DebugName = "atlas" }).Value;
        _ = _device.BeginFrame(out CommandList commands);
        BindGroupHandle frameGroup = _kit.TextureGroup(_kit.SampledView, "frame", BindGroupLifetime.Frame);
        commands.CopyTextureToTexture(new TextureCopy
        {
            Source = new TextureLocation(texture),
            SourceRegion = new TextureRegion(0, 0, 4, 4),
            Destination = new TextureLocation(texture),
            DestinationX = 4,
        });
        int executed = _fixture.BackendDevice.Plans.Count;

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _device.SubmitFrame(commands));

        Assert.Contains("a CopyTextureToTexture record uses texture 'atlas' (mip 0, layer 0) as both CopySource and CopyDestination", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, _device.FrameNumber);
        Assert.Equal(executed, _fixture.BackendDevice.Plans.Count);
        Assert.False(_device.IsLost);
        Assert.Contains("is already open", Assert.Throws<InvalidOperationException>(() => _device.BeginFrame(out _)).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => _device.SubmitFrame(commands));

        // The open frame's bind groups stay usable after the refused plan.
        ComputePassEncoder compute = _kit.BeginDispatchable(commands);
        compute.SetBindGroup(0, frameGroup);
        compute.End();
    }

    [Fact]
    public void CreateTexture_DefaultViewFails_DropsTheTextureState()
    {
        _fixture.Script.FailNext(Op.CreateTextureView, new EngineError(ErrorKind.OutOfMemory, "no view", 1));

        Assert.True(_device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 8, Height = 8, Usage = TextureUsage.Sampled }).IsFailure);

        Assert.Null(_device.Planner.States.Committed(true, SwapchainTestKit.LastId(_fixture.BackendDevice, Op.CreateTexture)));
    }

    [Fact]
    public void DestroySwapchain_ImagesLeaveThePlanner()
    {
        using var fixture = new DeviceFixture();
        FakeWindow window = SwapchainTestKit.Window();
        GraphicsDevice device = SwapchainTestKit.NewDevice(fixture, window);
        SwapchainHandle swapchain = device.CreateSwapchain(window, new SwapchainOptions()).Value;

        // The fake numbers each image's texture and view after the swapchain's id: the last image's pair is checked.
        ulong texture = SwapchainTestKit.LastId(fixture.BackendDevice, Op.CreateSwapchain) + (2 * (ulong)device.GetSwapchainInfo(swapchain).ImageCount) - 1;
        Assert.NotNull(device.Planner.States.Committed(true, texture));
        device.Destroy(swapchain);

        Assert.Null(device.Planner.States.Committed(true, texture));
        Assert.Throws<InvalidOperationException>(() => device.Planner.Uses.GetView(texture + 1, out _, out _));
    }

    [Fact]
    public void CreateSwapchain_TablesCannotGrow_NoImageKeepsAPlannerEntry()
    {
        using var fixture = new DeviceFixture();
        FakeWindow window = SwapchainTestKit.Window();
        GraphicsDevice device = SwapchainTestKit.NewDevice(fixture, window);
        // More images than the texture table holds, and the table can't grow: registering a later image throws.
        const int images = BackendObjectTable.InitialCapacity + 4;
        fixture.Script.SwapchainInfo = request => FakeBackendScript.DefaultSwapchainInfo(request) with { ImageCount = images };
        fixture.BackendDevice.Objects.BeforeGrowth = kind =>
        {
            if (kind == BackendObjectKind.Texture)
            {
                throw new InsufficientMemoryException("Simulated: the texture table can't grow.");
            }
        };

        _ = Assert.Throws<InsufficientMemoryException>(() => device.CreateSwapchain(window, new SwapchainOptions()));

        // The fake numbers image i's texture after the swapchain's id: id + 1 + 2i.
        ulong swapchain = SwapchainTestKit.LastId(fixture.BackendDevice, Op.CreateSwapchain);
        for (int i = 0; i < images; i++)
        {
            ulong texture = swapchain + 1 + (2 * (ulong)i);
            Assert.True(device.Planner.States.Committed(true, texture) is null, $"image {i} (texture {texture}) kept a planner entry");
        }
    }

    [Fact]
    public void Destroy_InOpenFrame_PlannedThenForgotten()
    {
        TextureHandle target = _device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 8, Height = 8, Usage = TextureUsage.ColorTarget }).Value;
        ulong textureId = Id(target);
        ulong viewId = _fixture.BackendDevice.Objects.GetId(_device.GetDefaultView(target));
        _ = _device.BeginFrame(out CommandList commands);
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new[] { new ColorAttachment(_device.GetDefaultView(target), LoadOp.Clear, StoreOp.Store, default) } }).End();

        _device.Destroy(target);

        Assert.NotNull(_device.Planner.States.Committed(true, textureId));
        Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));
        Assert.Equal($"Barrier: t{textureId}[m0+1,l0+1] Undefined>ColorTarget", TransitionText.Lines(_fixture.BackendDevice.Plans[^1].Commands)[0]);
        Assert.Null(_device.Planner.States.Committed(true, textureId));
        Assert.Throws<InvalidOperationException>(() => _device.Planner.Uses.GetView(viewId, out _, out _));
    }

    [Fact]
    public void Destroy_BetweenFrames_ForgottenAtOnce()
    {
        RunFrame();
        ulong id = Id(_kit.Copies);
        ulong groupId = _fixture.BackendDevice.Objects.GetId(_kit.UniformGroup);

        _device.Destroy(_kit.Copies);
        _device.Destroy(_kit.UniformGroup);

        Assert.Null(_device.Planner.States.Committed(false, id));
        Assert.Throws<InvalidOperationException>(() => _device.Planner.Uses.Groups.Get(groupId).Length);
    }

    [Fact]
    public void Destroy_BetweenFramesWithPendingWrite_ForgottenAfterNextPlan()
    {
        RunFrame();
        ulong id = Id(_kit.Copies);
        Assert.True(_device.WriteBuffer(_kit.Copies, 0, [1, 2, 3, 4]).IsSuccess);

        _device.Destroy(_kit.Copies);

        Assert.NotNull(_device.Planner.States.Committed(false, id));
        RunFrame();
        Assert.Contains($"b{id} Undefined>CopyDestination", TransitionText.Lines(_fixture.BackendDevice.Plans[^1].Commands)[0], StringComparison.Ordinal);
        Assert.Null(_device.Planner.States.Committed(false, id));
    }

    [Fact]
    public void CreateTextureView_RegistersItsRange()
    {
        TextureHandle texture = _device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 8, Height = 8, MipLevels = 3, ArrayLayers = 4, Usage = TextureUsage.Sampled }).Value;

        TextureViewHandle view = _device.CreateTextureView(new TextureViewDescription { Texture = texture, Dimension = TextureViewDimension.Texture2DArray, BaseMipLevel = 1, MipLevelCount = 2, BaseArrayLayer = 2, ArrayLayerCount = 2 }).Value;

        _device.Planner.Uses.GetView(_fixture.BackendDevice.Objects.GetId(view), out ulong textureId, out SubresourceRange range);
        _device.Planner.Uses.GetView(_fixture.BackendDevice.Objects.GetId(_device.GetDefaultView(texture)), out _, out SubresourceRange whole);
        Assert.Equal((Id(texture), new SubresourceRange(1, 2, 2, 2)), (textureId, range));
        Assert.Equal(new SubresourceRange(0, 3, 0, 4), whole);
        Assert.NotNull(_device.Planner.States.Committed(true, textureId, 2, 3));
    }

    [Fact]
    public void FrameGroup_RegisteredUntilSubmit()
    {
        int persistent = _device.Planner.Uses.Groups.Count;
        _ = _device.BeginFrame(out CommandList commands);
        BindGroupHandle group = _kit.TextureGroup(_kit.SampledView, "frame", BindGroupLifetime.Frame);
        ulong id = _fixture.BackendDevice.Objects.GetId(group);

        Assert.Equal($"t{Id(_kit.Sampled)}[m0+1,l0+1] SampledRead@FC", TransitionText.Text(_device.Planner.Uses.Groups.Get(id)[0]));
        Assert.Equal(persistent + 1, _device.Planner.Uses.Groups.Count);
        _ = _device.SubmitFrame(commands);
        Assert.Equal(persistent, _device.Planner.Uses.Groups.Count);
    }

    [Fact]
    public void CreateBindGroup_TwentyEmptyFrameGroupsInOneFrame_EachBindsAndFrameEnds()
    {
        BindGroupLayoutHandle empty = _device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = Array.Empty<BindGroupLayoutEntry>() }).Value;
        PipelineLayoutHandle layout = _device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { empty } }).Value;
        ComputePipelineHandle pipeline = _device.CreateComputePipeline(new ComputePipelineDescription { Layout = layout, Compute = new(_kit.Module, "main") }).Value;
        int persistent = _device.Planner.Uses.Groups.Count;
        _ = _device.BeginFrame(out CommandList commands);

        // Past the frame-group list's initial room of 16: every frame group reserves its place, with no entries too.
        var groups = new List<BindGroupHandle>();
        for (int i = 0; i < 20; i++)
        {
            groups.Add(_device.CreateBindGroup(new BindGroupDescription { Layout = empty, Entries = [], Lifetime = BindGroupLifetime.Frame }).Value);
        }

        Assert.Equal(persistent + 20, _device.Planner.Uses.Groups.Count);
        ComputePassEncoder pass = commands.BeginComputePass();
        pass.SetPipeline(pipeline);
        foreach (BindGroupHandle group in groups)
        {
            pass.SetBindGroup(0, group);
            pass.Dispatch(1);
        }

        pass.End();
        Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));
        Assert.Equal(persistent, _device.Planner.Uses.Groups.Count);
    }

    [Fact]
    public void FrameGroup_DeviceLostInFrame_StillReleasedAtSubmit()
    {
        int persistent = _device.Planner.Uses.Groups.Count;
        _ = _device.BeginFrame(out CommandList commands);
        _ = _kit.TextureGroup(_kit.SampledView, "frame", BindGroupLifetime.Frame);
        _fixture.Script.FailNext(Op.CreateBuffer, new EngineError(ErrorKind.Unavailable, "lost", 1));
        Assert.True(_device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex }).IsFailure);
        Assert.True(_device.IsLost);
        int plans = _fixture.BackendDevice.Plans.Count;

        Assert.Equal(FrameStatus.DeviceLost, _device.SubmitFrame(commands));

        Assert.Equal(plans, _fixture.BackendDevice.Plans.Count);
        Assert.Equal(persistent, _device.Planner.Uses.Groups.Count);
    }

    [Fact]
    public void TransientBuffer_TrackedInFrameAndDroppedAtSubmit()
    {
        _ = _device.BeginFrame(out CommandList commands);
        Assert.True(commands.AllocateTransient(64, TransientUsage.Vertex, out TransientAllocation allocation).IsSuccess);
        ulong block = _fixture.BackendDevice.Objects.GetId(allocation.Buffer);
        RenderPassEncoder pass = commands.BeginRenderPass(_kit.Pass());
        pass.SetPipeline(_kit.Pipeline);
        pass.SetVertexBuffer(0, allocation.Buffer);
        pass.End();

        _ = _device.SubmitFrame(commands);

        Assert.Contains($"b{block} Undefined>VertexBuffer", TransitionText.Lines(_fixture.BackendDevice.Plans[^1].Commands)[0], StringComparison.Ordinal);
        Assert.Null(_device.Planner.States.Committed(false, block));
    }

    [Fact]
    public void Recover_ClearsPlannerAndRegistersAnew()
    {
        BufferHandle buffer = _device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.CopyDestination | BufferUsage.CopySource }).Value;
        ulong old = Id(buffer);
        _fixture.Script.FailNext(Op.WaitForFrame, new EngineError(ErrorKind.Unavailable, "lost", 1));
        _ = _device.BeginFrame(out CommandList lost);
        _ = _device.SubmitFrame(lost);

        Assert.True(_device.Recover().IsSuccess);

        Assert.Null(_device.Planner.States.Committed(false, old));
        Assert.Equal(0, _device.Planner.Uses.Groups.Count);
        BufferHandle remade = _device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.CopyDestination }).Value;
        Assert.NotNull(_device.Planner.States.Committed(false, Id(remade)));
    }

    private ulong Id(BufferHandle buffer) => _fixture.BackendDevice.Objects.GetId(buffer);

    private ulong Id(TextureHandle texture) => _fixture.BackendDevice.Objects.GetId(texture);

    private void RunFrame()
    {
        _ = _device.BeginFrame(out CommandList commands);
        Assert.Equal(FrameStatus.Ready, _device.SubmitFrame(commands));
    }
}
