using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <content>
/// The pipeline, bind group and push-constant rules past the fixed kit's shape: a bad entry after a good one in every
/// list a rule walks, refused calls that leave the bound state as it was, per-pass resets, the argument-before-rule
/// order, overflow, and the lists' growth past their first capacity.
/// </content>
public sealed partial class PassEncodingTests
{
    private const int ManyFrameGroups = 40;
    private const int ManyVertexSlots = 20;

    private static readonly Dictionary<string, Row> _pipelineRows = new()
    {
        // Each list a rule walks: the bad entry comes after a good one.
        ["Draw_SecondVertexBufferMissing"] = Rule("no vertex buffer is set at slot 1", f => { f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); f.Render.SetPipeline(f.Kit.TwoVertexPipeline); f.Render.SetBindGroup(0, f.Kit.Textures); f.Render.SetBindGroup(1, f.Kit.UniformGroup); f.Render.SetVertexBuffer(0, f.Kit.Vertices); }, f => f.Render.Draw(new DrawArguments(3)), f => f.Render.End()),
        ["SetPipeline_SecondColorFormatDiffers"] = Rule("targets color [Rgba8Unorm, Bgra8Unorm]", f => { f.Graphics = f.Kit.Graphics(f.Kit.Layout, [TextureFormat.Rgba8Unorm, TextureFormat.Bgra8Unorm], TextureFormat.Depth32Float, "second differs"); f.Render = f.Commands.BeginRenderPass(TwoColors(f)); }, f => f.Render.SetPipeline(f.Graphics), f => f.Render.End()),
        ["SetBindGroup_SecondTextureIsAttachment"] = Rule("binds texture 'color'", f => { f.Group = DualGroup(f, BindGroupLifetime.Persistent); f.Render = DualPass(f); }, f => f.Render.SetBindGroup(0, f.Group), f => f.Render.End()),
        ["SetBindGroup_FrameGroupSecondTextureIsAttachment"] = Rule("binds texture 'color'", f => { f.Group = DualGroup(f, BindGroupLifetime.Frame); f.Render = DualPass(f); }, f => f.Render.SetBindGroup(0, f.Group), f => f.Render.End()),

        // A refused SetPipeline or SetBindGroup leaves the bound state as it was.
        ["SetPipeline_MismatchKeepsPipelineAndGroups"] = Rule("targets color [Bgra8Unorm]", f => { f.Graphics = Mismatched(f); f.Render = Drawable(f); }, f => f.Render.SetPipeline(f.Graphics), f => f.Render.End()) with { Then = f => f.Render.Draw(new DrawArguments(3)) },
        ["SetPipeline_MismatchLeavesNoPipeline"] = Rule("targets color [Bgra8Unorm]", f => { f.Graphics = Mismatched(f); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Render.SetPipeline(f.Graphics), f => f.Render.End()) with { Then = f => f.Render.Draw(new DrawArguments(3)), ThenFragment = "no pipeline is set" },
        ["SetBindGroup_SamplingRefusedLeavesIndexUnbound"] = Rule("binds texture 'color'", f => f.Render = Drawable(f), f => f.Render.SetBindGroup(0, f.Kit.AttachmentGroup), f => f.Render.End(), groups: [1]) with { Then = f => f.Render.Draw(new DrawArguments(3)), ThenFragment = "index 0" },

        // Vertex slots don't carry into the next pass.
        ["Draw_VertexSlotOnlyInEarlierPass"] = Rule("no vertex buffer is set at slot 0", f => { RenderPassEncoder earlier = Drawable(f); earlier.Draw(new DrawArguments(3)); earlier.End(); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); f.Render.SetPipeline(f.Kit.Pipeline); f.Render.SetBindGroup(0, f.Kit.Textures); f.Render.SetBindGroup(1, f.Kit.UniformGroup); }, f => f.Render.Draw(new DrawArguments(3)), f => f.Render.End()),

        // Push constants: the offset is checked before the no-pipeline rule, and the range check can't overflow.
        ["PushConstants_NoPipelineNegativeOffset"] = Misuse<ArgumentOutOfRangeException>("offset", "", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.PushConstants(1, -1), f => f.Render.End()),
        ["ComputePushConstants_NoPipelineNegativeOffset"] = Misuse<ArgumentOutOfRangeException>("offset", "", f => f.Compute = f.Commands.BeginComputePass(), f => f.Compute.PushConstants(1, -1), f => f.Compute.End()),
        ["PushConstants_OffsetOverflows"] = Rule("don't lie inside", f => f.Render = Drawable(f), f => f.Render.PushConstants(1, int.MaxValue), f => f.Render.End()),
    };

    public static TheoryData<string> PipelineRules() => [.. _pipelineRows.Keys];

    [Theory]
    [MemberData(nameof(PipelineRules))]
    public void PipelineRules_Table(string name) => CheckRow(_pipelineRows[name]);

    [Fact]
    public void ManyFrameGroups_LastSamplingAttachment_Refused()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);

        // Frame groups past the frame-texture list's first capacity, each bound; the last one samples the attachment.
        _ = device.BeginFrame(out CommandList commands);
        RenderPassEncoder render = kit.BeginDrawable(commands);
        for (int i = 1; i < ManyFrameGroups; i++)
        {
            render.SetBindGroup(0, kit.TextureGroup(kit.SampledView, "", BindGroupLifetime.Frame));
        }

        BindGroupHandle last = kit.TextureGroup(kit.ColorView, "", BindGroupLifetime.Frame);
        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => render.SetBindGroup(0, last));
        render.End();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        Assert.Contains("binds texture 'color'", thrown.Message, StringComparison.Ordinal);
        // BeginDrawable's two groups and the frame groups before the last; nothing for the refused one.
        Assert.Equal(ManyFrameGroups + 1, Records<SetBindGroupCommand>(CommandKind.SetBindGroup).Count);
    }

    [Fact]
    public void ComputePass_SamplesEarlierRenderPassAttachment()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);

        // The render pass on ColorView has ended, so a compute pass may sample it.
        _ = device.BeginFrame(out CommandList commands);
        commands.BeginRenderPass(kit.Pass()).End();
        ComputePassEncoder compute = commands.BeginComputePass();
        compute.SetPipeline(kit.Compute);
        compute.SetBindGroup(0, kit.AttachmentGroup);
        compute.SetBindGroup(1, kit.UniformGroup);
        compute.Dispatch(1);
        compute.End();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        Assert.Single(Records<DispatchCommand>(CommandKind.Dispatch));
    }

    [Fact]
    public void ManyVertexSlots_Draw()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);

        _ = device.BeginFrame(out CommandList commands);
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        render.SetPipeline(kit.Pipeline);
        render.SetBindGroup(0, kit.Textures);
        render.SetBindGroup(1, kit.UniformGroup);
        for (int slot = ManyVertexSlots - 1; slot >= 0; slot--)
        {
            render.SetVertexBuffer(slot, kit.Vertices);
        }

        render.Draw(new DrawArguments(3));
        render.End();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        Assert.Equal(Enumerable.Range(0, ManyVertexSlots).Reverse(), Records<SetVertexBufferCommand>(CommandKind.SetVertexBuffer).Select(record => record.Slot));
        Assert.Single(Records<DrawCommand>(CommandKind.Draw));
    }

    [Fact]
    public void WiderLayout_BindsEveryGroup()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);

        // A two-group pipeline first, then a three-group one: the third index is bound and the draw is recorded.
        _ = device.BeginFrame(out CommandList commands);
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        render.SetPipeline(kit.Pipeline);
        render.SetPipeline(kit.WidePipeline);
        render.SetBindGroup(0, kit.Textures);
        render.SetBindGroup(1, kit.UniformGroup);
        render.SetBindGroup(2, kit.UniformGroup);
        render.SetVertexBuffer(0, kit.Vertices);
        render.Draw(new DrawArguments(3));
        render.End();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        Assert.Equal(Enumerable.Range(0, 3), Records<SetBindGroupCommand>(CommandKind.SetBindGroup).Select(record => record.Index));
        Assert.Single(Records<DrawCommand>(CommandKind.Draw));
    }

    // A pass with two color attachments of the same format, ColorView first, and the depth attachment.
    private static RenderPassDescription TwoColors(Frame frame) => new()
    {
        ColorAttachments = new ColorAttachment[] { new(frame.Kit.ColorView, LoadOp.Clear, StoreOp.Store), new(frame.Kit.SecondColorView, LoadOp.Clear, StoreOp.Store) },
        Depth = new DepthAttachment(frame.Kit.DepthView, LoadOp.Clear, StoreOp.Store),
    };

    // A pipeline on the other layout whose color format doesn't match the main pass.
    private static GraphicsPipelineHandle Mismatched(Frame frame) =>
        frame.Kit.Graphics(frame.Kit.OtherLayout, [TextureFormat.Bgra8Unorm], TextureFormat.Depth32Float, "mismatched");

    // A group of the two-texture layout: a sampled texture, then the main pass's color attachment.
    private static BindGroupHandle DualGroup(Frame frame, BindGroupLifetime lifetime) =>
        frame.Device.CreateBindGroup(new BindGroupDescription
        {
            Layout = frame.Kit.DualTextureLayout,
            Entries = new[] { BindGroupEntry.FromTexture(0, frame.Kit.SampledView), BindGroupEntry.FromTexture(1, frame.Kit.ColorView) },
            Lifetime = lifetime,
            DebugName = lifetime == BindGroupLifetime.Persistent ? "dual group" : null,
        }).Value;

    private static RenderPassEncoder DualPass(Frame frame)
    {
        RenderPassEncoder pass = frame.Commands.BeginRenderPass(frame.Kit.Pass());
        pass.SetPipeline(frame.Kit.DualPipeline);
        return pass;
    }

}
