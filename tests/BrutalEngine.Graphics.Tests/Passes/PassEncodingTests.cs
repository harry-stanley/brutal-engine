using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Tests.Backend;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.Graphics.Tests.FrameGraph;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <summary>
/// Render and compute passes and debug groups recorded through a <see cref="CommandList"/> (docs/design/graphics.md
/// section 9): every command with resolved ids, in order; every encoding rule refused at the offending call with nothing
/// recorded; and bind groups that can't be bound any more.
/// </summary>
public sealed partial class PassEncodingTests : IDisposable
{
    private const FormatSupport AllSupport = (FormatSupport)511;

    private readonly DeviceFixture _fixture = new();

    public PassEncodingTests()
    {
        _fixture.Script.RecordPlans = true;
        // Every format supports everything, so multisampled textures and pipelines can be made.
        _fixture.Script.FormatSupport = _ => AllSupport;
    }

    public void Dispose() => _fixture.Dispose();

    public static TheoryData<CommandKind> PassKinds() =>
    [
        CommandKind.BeginRenderPass, CommandKind.EndRenderPass, CommandKind.BeginComputePass, CommandKind.EndComputePass,
        CommandKind.SetPipeline, CommandKind.SetBindGroup, CommandKind.SetVertexBuffer, CommandKind.SetIndexBuffer,
        CommandKind.SetViewport, CommandKind.SetScissor, CommandKind.PushConstants, CommandKind.Draw, CommandKind.DrawIndexed,
        CommandKind.Dispatch, CommandKind.PushDebugGroup, CommandKind.PopDebugGroup,
    ];

    [Theory]
    [MemberData(nameof(PassKinds))]
    public void EachCommand_Recorded(CommandKind kind)
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        BackendObjectTable ids = _fixture.BackendDevice.Objects;
        BindGroupHandle frameGroup = default;

        // One frame with every pass command: a frame debug group around a render pass (with a group inside) and a compute
        // pass; then the plan read back record by record.
        _ = device.BeginFrame(out CommandList commands);
        commands.PushDebugGroup(kit.Label);
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        render.SetPipeline(kit.Pipeline);
        frameGroup = kit.TextureGroup(kit.SampledView, "frame", BindGroupLifetime.Frame);
        render.SetBindGroup(0, frameGroup);
        render.SetBindGroup(1, kit.UniformGroup);
        render.SetVertexBuffer(0, kit.Vertices, 48);
        render.SetIndexBuffer(kit.Indices, IndexFormat.Uint32, 12);
        render.SetViewport(new Viewport(1, 2, 30, 20, 0.25f, 0.75f));
        render.SetScissor(new ScissorRect(3, 4, 10, 8));
        render.PushConstants(0x0102030405060708L, 8);
        render.PushDebugGroup(kit.Inner);
        render.Draw(new DrawArguments(3, 2, 1, 5));
        render.DrawIndexed(new DrawIndexedArguments(6, 1, 2, -3, 4));
        render.PopDebugGroup();
        render.End();
        ComputePassEncoder compute = commands.BeginComputePass(kit.Inner);
        compute.SetPipeline(kit.Compute);
        compute.SetBindGroup(0, kit.Textures);
        compute.SetBindGroup(1, kit.UniformGroup);
        compute.PushConstants(7, 4);
        compute.Dispatch(8, 4, 2);
        compute.End();
        commands.PopDebugGroup();
        ulong frameGroupId = ids.GetId(frameGroup);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        var reader = new CommandReader(PlanStream.WithoutBarriers(_fixture.BackendDevice.Plans[^1].Commands));
        CommandKind[] expected =
        [
            CommandKind.PushDebugGroup, CommandKind.BeginRenderPass, CommandKind.SetPipeline, CommandKind.SetBindGroup,
            CommandKind.SetBindGroup, CommandKind.SetVertexBuffer, CommandKind.SetIndexBuffer, CommandKind.SetViewport,
            CommandKind.SetScissor, CommandKind.PushConstants, CommandKind.PushDebugGroup, CommandKind.Draw,
            CommandKind.DrawIndexed, CommandKind.PopDebugGroup, CommandKind.EndRenderPass, CommandKind.BeginComputePass,
            CommandKind.SetPipeline, CommandKind.SetBindGroup, CommandKind.SetBindGroup, CommandKind.PushConstants,
            CommandKind.Dispatch, CommandKind.EndComputePass, CommandKind.PopDebugGroup,
        ];
        int checkedRecords = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(reader.MoveNext());
            Assert.Equal(expected[i], reader.Kind);
            if (reader.Kind != kind)
            {
                continue;
            }

            checkedRecords++;
            bool inRender = i < 15;
            switch (kind)
            {
                case CommandKind.BeginRenderPass:
                    BeginRenderPassCommand begin = reader.Payload<BeginRenderPassCommand>();
                    Assert.Equal((1, true, kit.Label, -1), (begin.ColorCount, begin.HasDepth, begin.Label, begin.TimestampQueryIndex));
                    AttachmentCommand[] attachments = reader.Trailing<AttachmentCommand>().ToArray();
                    Assert.Equal(2, attachments.Length);
                    Assert.Equal((ids.GetId(kit.ColorView), LoadOp.Clear, StoreOp.Store, new ColorValue(0.25f, 0.5f, 0.75f, 1)), (attachments[0].View, attachments[0].Load, attachments[0].Store, attachments[0].ClearColor));
                    Assert.Equal((ids.GetId(kit.DepthView), LoadOp.Clear, StoreOp.DontCare, 0.5f), (attachments[1].View, attachments[1].Load, attachments[1].Store, attachments[1].ClearDepth));
                    break;
                case CommandKind.EndRenderPass or CommandKind.EndComputePass:
                    Assert.Equal(-1, reader.Payload<EndPassCommand>().TimestampQueryIndex);
                    break;
                case CommandKind.BeginComputePass:
                    Assert.Equal((kit.Inner, -1), (reader.Payload<BeginComputePassCommand>().Label, reader.Payload<BeginComputePassCommand>().TimestampQueryIndex));
                    break;
                case CommandKind.SetPipeline:
                    SetPipelineCommand pipeline = reader.Payload<SetPipelineCommand>();
                    Assert.Equal(inRender ? (ids.GetId(kit.Pipeline), false) : (ids.GetId(kit.Compute), true), (pipeline.Pipeline, pipeline.IsCompute));
                    break;
                case CommandKind.SetBindGroup:
                    SetBindGroupCommand group = reader.Payload<SetBindGroupCommand>();
                    ulong first = inRender ? frameGroupId : ids.GetId(kit.Textures);
                    Assert.Equal(group.Index == 0 ? first : ids.GetId(kit.UniformGroup), group.BindGroup);
                    Assert.Equal(expected[i - 1] == CommandKind.SetBindGroup ? 1 : 0, group.Index);
                    break;
                case CommandKind.SetVertexBuffer:
                    SetVertexBufferCommand vertices = reader.Payload<SetVertexBufferCommand>();
                    Assert.Equal((0, ids.GetId(kit.Vertices), 48L), (vertices.Slot, vertices.Buffer, vertices.Offset));
                    break;
                case CommandKind.SetIndexBuffer:
                    SetIndexBufferCommand indices = reader.Payload<SetIndexBufferCommand>();
                    Assert.Equal((IndexFormat.Uint32, ids.GetId(kit.Indices), 12L), (indices.Format, indices.Buffer, indices.Offset));
                    break;
                case CommandKind.SetViewport:
                    Assert.Equal(new Viewport(1, 2, 30, 20, 0.25f, 0.75f), reader.Payload<SetViewportCommand>().Viewport);
                    break;
                case CommandKind.SetScissor:
                    Assert.Equal(new ScissorRect(3, 4, 10, 8), reader.Payload<SetScissorCommand>().Scissor);
                    break;
                case CommandKind.PushConstants:
                    PushConstantsCommand push = reader.Payload<PushConstantsCommand>();
                    Assert.Equal((ShaderStages.Vertex | ShaderStages.Fragment, inRender ? 8 : 4, inRender ? 8 : 4), (push.Stages, push.Offset, push.Size));
                    byte[] bytes = inRender ? BitConverter.GetBytes(0x0102030405060708L) : BitConverter.GetBytes(7);
                    Assert.Equal(bytes, reader.Trailing<byte>().ToArray());
                    break;
                case CommandKind.Draw:
                    Assert.Equal(new DrawArguments(3, 2, 1, 5), reader.Payload<DrawCommand>().Arguments);
                    break;
                case CommandKind.DrawIndexed:
                    Assert.Equal(new DrawIndexedArguments(6, 1, 2, -3, 4), reader.Payload<DrawIndexedCommand>().Arguments);
                    break;
                case CommandKind.Dispatch:
                    DispatchCommand dispatch = reader.Payload<DispatchCommand>();
                    Assert.Equal((8, 4, 2), (dispatch.GroupCountX, dispatch.GroupCountY, dispatch.GroupCountZ));
                    break;
                default:
                    // A push names the group it opens; a pop the innermost open one: the inner group first, then the frame's.
                    DebugLabel expectedLabel = kind == CommandKind.PushDebugGroup ? (i == 0 ? kit.Label : kit.Inner) : (i == 13 ? kit.Inner : kit.Label);
                    Assert.Equal(expectedLabel, reader.Payload<DebugGroupCommand>().Label);
                    break;
            }
        }

        Assert.False(reader.MoveNext());
        Assert.True(checkedRecords > 0);
    }

    [Fact]
    public void PushConstants_ExactFit_Recorded()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        _ = device.BeginFrame(out CommandList commands);
        RenderPassEncoder pass = kit.BeginDrawable(commands);

        // The range's last bytes and the whole range: inclusive at the end.
        pass.PushConstants(1L, PassKit.PushBytes - 8);
        pass.PushConstants((1L, 2L));
        pass.End();
        _ = device.SubmitFrame(commands);

        Assert.Equal([(8, 8), (0, 16)], Records<PushConstantsCommand>(CommandKind.PushConstants).Select(push => (push.Offset, push.Size)));
    }

    [Fact]
    public void SetPipeline_SameLayout_KeepsGroups()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        _ = device.BeginFrame(out CommandList commands);
        RenderPassEncoder render = kit.BeginDrawable(commands);

        // A pipeline with the same layout handle keeps the bound groups, so it draws without binding them again.
        render.SetPipeline(kit.Sibling);
        render.Draw(new DrawArguments(3));
        render.End();
        ComputePassEncoder compute = kit.BeginDispatchable(commands);
        compute.SetPipeline(kit.Compute);
        compute.Dispatch(1);
        compute.End();
        _ = device.SubmitFrame(commands);

        Assert.Single(Records<DrawCommand>(CommandKind.Draw));
        Assert.Single(Records<DispatchCommand>(CommandKind.Dispatch));
    }

    [Fact]
    public void BeginRenderPass_EdgeValues_Recorded()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        var colors = new ColorAttachment[8];
        for (int i = 0; i < colors.Length; i++)
        {
            colors[i] = new ColorAttachment(device.GetDefaultView(kit.Texture(TextureFormat.Rgba8Unorm, TextureUsage.ColorTarget, "target")), (LoadOp)(i % 3), (StoreOp)(i % 2));
        }

        // As many colors as MaxColorTargets (8 on the fake); a depth-only pass; clear depths 0 and 1.
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = colors }).End();
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [], Depth = new DepthAttachment(kit.DepthView, LoadOp.Clear, StoreOp.Store, 0) }).End();
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [], Depth = new DepthAttachment(kit.DepthView, LoadOp.Clear, StoreOp.Store) }).End();
        _ = device.SubmitFrame(commands);

        var reader = new CommandReader(PlanStream.WithoutBarriers(_fixture.BackendDevice.Plans[^1].Commands));
        Assert.True(reader.MoveNext());
        Assert.Equal((8, false), (reader.Payload<BeginRenderPassCommand>().ColorCount, reader.Payload<BeginRenderPassCommand>().HasDepth));
        Assert.Equal(colors.Select(color => (_fixture.BackendDevice.Objects.GetId(color.View), color.Load, color.Store)), reader.Trailing<AttachmentCommand>().ToArray().Select(a => (a.View, a.Load, a.Store)));
        Assert.True(reader.MoveNext() && reader.MoveNext());
        Assert.Equal((0, true), (reader.Payload<BeginRenderPassCommand>().ColorCount, reader.Payload<BeginRenderPassCommand>().HasDepth));
        Assert.Equal(0f, reader.Trailing<AttachmentCommand>()[0].ClearDepth);
        Assert.True(reader.MoveNext() && reader.MoveNext());
        Assert.Equal(1f, reader.Trailing<AttachmentCommand>()[0].ClearDepth);
    }

    [Fact]
    public void DestroyedResourceInGroup_ThrowsStale()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription { DebugName = "doomed sampler" }).Value;
        // The destroyed resource is the group's second entry, after a live view.
        BindGroupHandle group = device.CreateBindGroup(new BindGroupDescription
        {
            Layout = kit.TextureLayout,
            Entries = new[] { BindGroupEntry.FromTexture(0, kit.SampledView), BindGroupEntry.FromSampler(1, sampler) },
            DebugName = "doomed group",
        }).Value;
        device.Destroy(sampler);
        _ = device.BeginFrame(out CommandList commands);
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        render.SetPipeline(kit.Pipeline);

        StaleHandleException stale = Assert.Throws<StaleHandleException>(() => render.SetBindGroup(0, group));
        ComputePassEncoder compute = default;
        render.End();
        compute = commands.BeginComputePass();
        compute.SetPipeline(kit.Compute);
        StaleHandleException staleCompute = Assert.Throws<StaleHandleException>(() => compute.SetBindGroup(0, group));
        compute.End();
        _ = device.SubmitFrame(commands);

        Assert.Contains("doomed group", stale.Message, StringComparison.Ordinal);
        Assert.Contains("doomed sampler", stale.Message, StringComparison.Ordinal);
        Assert.Equal(stale.Message, staleCompute.Message);
        Assert.Empty(Records<SetBindGroupCommand>(CommandKind.SetBindGroup));
    }

    [Fact]
    public void FrameGroupOfSubmittedFrame_ThrowsStale()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        _ = device.BeginFrame(out CommandList first);
        BindGroupHandle group = kit.TextureGroup(kit.SampledView, "frame", BindGroupLifetime.Frame);
        _ = device.SubmitFrame(first);
        _ = device.BeginFrame(out CommandList commands);
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        render.SetPipeline(kit.Pipeline);

        StaleHandleException stale = Assert.Throws<StaleHandleException>(() => render.SetBindGroup(0, group));

        Assert.Equal(group.Value, stale.Handle);
        render.End();
        _ = device.SubmitFrame(commands);
        Assert.Empty(Records<SetBindGroupCommand>(CommandKind.SetBindGroup));
    }

    [Fact]
    public void RenderPassOnAcquiredImage_NotCleared()
    {
        FakeWindow window = Swapchains.SwapchainTestKit.Window(64, 32);
        GraphicsDevice device = Swapchains.SwapchainTestKit.NewDevice(_fixture, window);
        SwapchainHandle a = device.CreateSwapchain(window, new SwapchainOptions()).Value;
        SwapchainHandle b = device.CreateSwapchain(Swapchains.SwapchainTestKit.Window(64, 32), new SwapchainOptions()).Value;
        TextureHandle depth = device.CreateTexture(new TextureDescription { Format = TextureFormat.Depth32Float, Width = 64, Height = 32, Usage = TextureUsage.DepthStencilTarget }).Value;

        // Image b is the pass's second color attachment, after a's; a is the first attachment of an earlier pass, so each
        // is found after another record. Neither gets a clear. Then a frame where only b is rendered to clears only a.
        _ = device.BeginFrame(out CommandList commands);
        Assert.Equal(AcquireStatus.Acquired, commands.AcquireSwapchainImage(a, out SwapchainImage imageA));
        Assert.Equal(AcquireStatus.Acquired, commands.AcquireSwapchainImage(b, out SwapchainImage imageB));
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [], Depth = new DepthAttachment(device.GetDefaultView(depth), LoadOp.Clear, StoreOp.Store) }).End();
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new(imageA.View, LoadOp.Clear, StoreOp.Store), new(imageB.View, LoadOp.Clear, StoreOp.Store)] }).End();
        _ = device.SubmitFrame(commands);
        Assert.Empty(Records<ClearSwapchainImageCommand>(CommandKind.ClearSwapchainImage));

        _ = device.BeginFrame(out commands);
        Assert.Equal(AcquireStatus.Acquired, commands.AcquireSwapchainImage(a, out _));
        Assert.Equal(AcquireStatus.Acquired, commands.AcquireSwapchainImage(b, out imageB));
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new(imageB.View, LoadOp.Clear, StoreOp.Store)] }).End();
        _ = device.SubmitFrame(commands);
        Assert.Equal([0], Records<ClearSwapchainImageCommand>(CommandKind.ClearSwapchainImage).Select(clear => clear.AcquiredIndex));
        device.Destroy(depth);
    }

    [Fact]
    public void LostDevice_ChecksRulesAndRecordsNothing()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        _fixture.Script.FailNext(FakeBackendOperation.Execute, new EngineError(ErrorKind.Unavailable, "lost"));
        _ = device.BeginFrame(out CommandList lostFrame);
        _ = device.SubmitFrame(lostFrame);
        Assert.True(device.IsLost);
        int calls = _fixture.BackendDevice.Calls.Count;
        int plans = _fixture.BackendDevice.Plans.Count;

        // Misuse throws before the lost refusal; valid calls move the state on (a pass opens and ends) without recording.
        Assert.Equal(FrameStatus.DeviceLost, device.BeginFrame(out CommandList commands));
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        Assert.Throws<InvalidOperationException>(() => render.Draw(new DrawArguments(3)));
        Assert.Throws<InvalidOperationException>(() => commands.BeginComputePass());
        Assert.Throws<InvalidOperationException>(() => render.SetBindGroup(0, kit.Textures));
        Assert.Throws<StaleHandleException>(() => render.SetPipeline(new GraphicsPipelineHandle(new Handle(40, 1))));
        render.SetPipeline(kit.Pipeline);
        render.PushDebugGroup(kit.Inner);
        Assert.Throws<InvalidOperationException>(render.End);
        render.PopDebugGroup();
        render.End();
        Assert.Throws<InvalidOperationException>(render.End);
        ComputePassEncoder compute = commands.BeginComputePass(kit.Label);
        Assert.Throws<InvalidOperationException>(() => device.SubmitFrame(commands));
        compute.End();
        commands.PushDebugGroup(kit.Label);
        Assert.Throws<InvalidOperationException>(() => device.SubmitFrame(commands));
        commands.PopDebugGroup();
        Assert.Equal(FrameStatus.DeviceLost, device.SubmitFrame(commands));

        Assert.Equal(calls, _fixture.BackendDevice.Calls.Count);
        Assert.Equal(plans, _fixture.BackendDevice.Plans.Count);
    }

    // The payloads of every record of a kind in the last plan, in order.
    private List<T> Records<T>(CommandKind kind)
        where T : unmanaged
    {
        var records = new List<T>();
        var reader = new CommandReader(PlanStream.WithoutBarriers(_fixture.BackendDevice.Plans[^1].Commands));
        while (reader.MoveNext())
        {
            if (reader.Kind == kind)
            {
                records.Add(reader.Payload<T>());
            }
        }

        return records;
    }
}
