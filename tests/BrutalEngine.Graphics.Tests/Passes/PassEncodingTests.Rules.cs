using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Tests.FrameGraph;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <content>
/// The encoding rules and argument checks, table-tested: each row records a valid frame, then the same frame with one
/// offending call added, which must throw at that call, and both frames' command streams must be byte-identical.
/// </content>
public sealed partial class PassEncodingTests
{
    // Each row: the exception's type, a fragment of its message, the parameter it names (or null), and the calls before,
    // the offending call, and the calls after it that close the frame.
    private static readonly Dictionary<string, Row> _rows = new()
    {
        // One pass at a time, and End before the next pass, a copy or SubmitFrame.
        ["BeginRenderPass_WhileRenderPassOpen"] = Rule("pass 0 is open", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.End()),
        ["BeginComputePass_WhileRenderPassOpen"] = Rule("pass 0 is open", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Commands.BeginComputePass(), f => f.Render.End()),
        ["BeginRenderPass_WhileComputePassOpen"] = Rule("pass 0 is open", f => f.Compute = f.Commands.BeginComputePass(), f => f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Compute.End()),
        ["Copy_WhilePassOpen"] = Rule("pass 0 is open", f => f.Compute = f.Commands.BeginComputePass(), f => f.Commands.CopyBufferToBuffer(new BufferCopy { Source = f.Kit.Copies, Destination = f.Kit.Copies, DestinationOffset = 128, Size = 64 }), f => f.Compute.End()),
        ["SubmitFrame_WhilePassOpen"] = Rule("pass 1 is open", f => { f.Commands.BeginComputePass().End(); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Device.SubmitFrame(f.Commands), f => f.Render.End()),
        ["EndedEncoder_Used"] = Rule("pass 0 has ended", f => { f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); f.Render.End(); f.Compute = f.Commands.BeginComputePass(); }, f => f.Render.SetViewport(new Viewport(0, 0, 1, 1)), f => f.Compute.End()),
        ["EndedEncoder_EndedAgain"] = Rule("pass 0 has ended", f => { f.Compute = f.Commands.BeginComputePass(); f.Compute.End(); }, f => f.Compute.End(), f => { }),
        ["EndedComputeEncoder_UsedInLaterPass"] = Rule("pass 0 has ended", f => { f.Compute = f.Commands.BeginComputePass(); f.Compute.End(); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Compute.Dispatch(1), f => f.Render.End()),

        // Draws and dispatches need a pipeline, every group its layout declares, and (draws) its vertex buffers.
        ["Draw_NoPipeline"] = Rule("no pipeline is set", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.Draw(new DrawArguments(3)), f => f.Render.End()),
        ["DrawIndexed_NoPipeline"] = Rule("no pipeline is set", f => { f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); f.Render.SetIndexBuffer(f.Kit.Indices, IndexFormat.Uint16); }, f => f.Render.DrawIndexed(new DrawIndexedArguments(3)), f => f.Render.End()),
        ["Dispatch_NoPipeline"] = Rule("no pipeline is set", f => f.Compute = f.Commands.BeginComputePass(), f => f.Compute.Dispatch(1), f => f.Compute.End()),
        ["Draw_SecondGroupMissing"] = Rule("index 1", f => f.Render = Drawable(f), f => f.Render.Draw(new DrawArguments(3)), f => f.Render.End(), groups: [0]),
        ["Draw_FirstGroupMissing"] = Rule("index 0", f => f.Render = Drawable(f), f => f.Render.Draw(new DrawArguments(3)), f => f.Render.End(), groups: [1]),
        ["Dispatch_SecondGroupMissing"] = Rule("index 1", f => f.Compute = Dispatchable(f), f => f.Compute.Dispatch(1), f => f.Compute.End(), groups: [0]),
        ["Draw_VertexBufferMissing"] = Rule("slot 0", f => f.Render = Drawable(f, vertexSlot: 1), f => f.Render.Draw(new DrawArguments(3)), f => f.Render.End()),
        ["DrawIndexed_NoIndexBuffer"] = Rule("no index buffer", f => f.Render = Drawable(f), f => f.Render.DrawIndexed(new DrawIndexedArguments(3)), f => f.Render.End()),
        ["Draw_AfterLayoutChange"] = Rule("index 0", f => { f.Render = Drawable(f); f.Render.SetPipeline(f.Kit.Stranger); }, f => f.Render.Draw(new DrawArguments(3)), f => f.Render.End()),
        ["Dispatch_AfterLayoutChange"] = Rule("index 0", f => { f.Compute = Dispatchable(f); f.Compute.SetPipeline(f.Kit.OtherCompute); }, f => f.Compute.Dispatch(1), f => f.Compute.End()),

        // Bind groups need a pipeline and must match its layout's group at that index; no attachment may be sampled.
        ["SetBindGroup_BeforePipeline"] = Rule("no pipeline is set", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.SetBindGroup(0, f.Kit.Textures), f => f.Render.End()),
        ["ComputeSetBindGroup_BeforePipeline"] = Rule("no pipeline is set", f => f.Compute = f.Commands.BeginComputePass(), f => f.Compute.SetBindGroup(0, f.Kit.Textures), f => f.Compute.End()),
        ["SetBindGroup_IndexPastLayout"] = Rule("at index 2 (it has 2 group(s))", f => f.Render = Drawable(f), f => f.Render.SetBindGroup(2, f.Kit.UniformGroup), f => f.Render.End()),
        ["SetBindGroup_OtherLayoutsGroup"] = Rule("'uniform group' wasn't created", f => f.Render = Drawable(f), f => f.Render.SetBindGroup(0, f.Kit.UniformGroup), f => f.Render.End()),
        ["ComputeSetBindGroup_OtherLayoutsGroup"] = Rule("'textures' wasn't created", f => f.Compute = Dispatchable(f), f => f.Compute.SetBindGroup(1, f.Kit.Textures), f => f.Compute.End()),
        ["SetBindGroup_SamplesColorAttachment"] = Rule("binds texture 'color'", f => { f.Group = f.Kit.TextureGroup(f.Kit.ColorView, "samples color"); f.Render = Drawable(f); }, f => f.Render.SetBindGroup(0, f.Group), f => f.Render.End()),
        ["SetBindGroup_SamplesDepthAttachment"] = Rule("binds texture 'depth'", f => { f.Group = f.Kit.TextureGroup(f.Kit.DepthView, "samples depth"); f.Render = Drawable(f); }, f => f.Render.SetBindGroup(0, f.Group), f => f.Render.End()),
        ["SetBindGroup_FrameGroupSamplesAttachment"] = Rule("binds texture 'depth'", f => { _ = f.Kit.TextureGroup(f.Kit.SampledView, "first", BindGroupLifetime.Frame); f.Group = f.Kit.TextureGroup(f.Kit.DepthView, "second", BindGroupLifetime.Frame); f.Render = Drawable(f); }, f => f.Render.SetBindGroup(0, f.Group), f => f.Render.End()),

        // A pipeline must target exactly the pass's attachments.
        ["SetPipeline_ColorFormatDiffers"] = Rule("color [Bgra8Unorm]", f => { f.Graphics = f.Kit.Graphics(f.Kit.Layout, [TextureFormat.Bgra8Unorm], TextureFormat.Depth32Float, "bgra"); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Render.SetPipeline(f.Graphics), f => f.Render.End()),
        ["SetPipeline_ColorCountDiffers"] = Rule("color [Rgba8Unorm, Rgba8Unorm]", f => { f.Graphics = f.Kit.Graphics(f.Kit.Layout, [TextureFormat.Rgba8Unorm, TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "two"); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Render.SetPipeline(f.Graphics), f => f.Render.End()),
        ["SetPipeline_DepthDiffers"] = Rule("depth Undefined", f => { f.Graphics = f.Kit.Graphics(f.Kit.Layout, [TextureFormat.Rgba8Unorm], TextureFormat.Undefined, "no depth"); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Render.SetPipeline(f.Graphics), f => f.Render.End()),
        ["SetPipeline_SampleCountDiffers"] = Rule("4 sample(s)", f => { f.Graphics = f.Kit.Graphics(f.Kit.Layout, [TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "msaa", samples: 4); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Render.SetPipeline(f.Graphics), f => f.Render.End()),

        // Push constants need a pipeline and must lie inside its layout's range.
        ["PushConstants_NoPipeline"] = Rule("no pipeline is set", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.PushConstants(1), f => f.Render.End()),
        ["PushConstants_PastRange"] = Rule("4 byte(s) at offset 13", f => f.Render = Drawable(f), f => f.Render.PushConstants(1, 13), f => f.Render.End()),
        ["PushConstants_LargerThanRange"] = Rule("24 byte(s) at offset 0", f => f.Render = Drawable(f), f => f.Render.PushConstants((1L, 2L, 3L)), f => f.Render.End()),
        ["ComputePushConstants_NoPipeline"] = Rule("no pipeline is set", f => f.Compute = f.Commands.BeginComputePass(), f => f.Compute.PushConstants(1), f => f.Compute.End()),
        ["ComputePushConstants_PastRange"] = Rule("8 byte(s) at offset 12", f => f.Compute = Dispatchable(f), f => f.Compute.PushConstants(1L, 12), f => f.Compute.End()),

        // Debug groups balance within a pass and within the frame.
        ["PopDebugGroup_NoneInFrame"] = Rule("no debug group pushed in the frame", f => { }, f => f.Commands.PopDebugGroup(), f => { }),
        ["PopDebugGroup_FrameGroupInsidePass"] = Rule("no debug group pushed in the pass", f => { f.Commands.PushDebugGroup(f.Kit.Label); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Render.PopDebugGroup(), f => { f.Render.End(); f.Commands.PopDebugGroup(); }),
        ["End_PassGroupOpen"] = Rule("1 debug group(s) pushed in the pass", f => { f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); f.Render.PushDebugGroup(f.Kit.Inner); }, f => f.Render.End(), f => { f.Render.PopDebugGroup(); f.Render.End(); }),
        ["SubmitFrame_FrameGroupOpen"] = Rule("2 debug group(s) pushed in the frame", f => { f.Commands.PushDebugGroup(f.Kit.Label); f.Commands.PushDebugGroup(f.Kit.Inner); }, f => f.Device.SubmitFrame(f.Commands), f => { f.Commands.PopDebugGroup(); f.Commands.PopDebugGroup(); }),
        ["CommandListPush_WhilePassOpen"] = Rule("pass 0 is open", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Commands.PushDebugGroup(f.Kit.Inner), f => f.Render.End()),
        ["CommandListPop_WhilePassOpen"] = Rule("pass 0 is open", f => { f.Commands.PushDebugGroup(f.Kit.Label); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Commands.PopDebugGroup(), f => { f.Render.End(); f.Commands.PopDebugGroup(); }),
        ["EncoderPush_EndedPass"] = Rule("pass 0 has ended", f => { f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); f.Render.End(); }, f => f.Render.PushDebugGroup(f.Kit.Inner), f => { }),
        ["EncoderPop_EndedPass"] = Rule("pass 0 has ended", f => { f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); f.Render.End(); f.Commands.PushDebugGroup(f.Kit.Label); }, f => f.Render.PopDebugGroup(), f => f.Commands.PopDebugGroup()),

        // Argument checks.
        ["BeginRenderPass_TooManyColors"] = Misuse<ArgumentOutOfRangeException>("description", "9 color attachments", f => { }, f => f.Commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new ColorAttachment[9] }), f => { }),
        ["BeginRenderPass_NoAttachment"] = Misuse<ArgumentException>("description", "at least one", f => { }, f => f.Commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [] }), f => { }),
        ["BeginRenderPass_NullView"] = Misuse<ArgumentException>("description", "handle is null", f => { }, f => f.Commands.BeginRenderPass(Colors(f, f.Kit.ColorView, default)), f => { }),
        ["BeginRenderPass_StaleView"] = Misuse<StaleHandleException>(null, "", f => f.View = Doomed(f), f => f.Commands.BeginRenderPass(Colors(f, f.Kit.ColorView, f.View)), f => { }) with { Stale = f => f.View.Value },
        ["BeginRenderPass_ColorLacksUsage"] = Misuse<ArgumentException>("description", "color attachment 1 is a view of texture 'sampled'", f => { }, f => f.Commands.BeginRenderPass(Colors(f, f.Kit.ColorView, f.Kit.SampledView)), f => { }),
        ["BeginRenderPass_DepthLacksUsage"] = Misuse<ArgumentException>("description", "the depth attachment is a view of texture 'color'", f => { }, f => f.Commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [], Depth = new DepthAttachment(f.Kit.ColorView, LoadOp.Clear, StoreOp.Store) }), f => { }),
        ["BeginRenderPass_SampleCountsDiffer"] = Misuse<ArgumentException>("description", "color attachment 1 has 4 sample(s)", f => f.View = f.Device.GetDefaultView(f.Kit.Texture(TextureFormat.Rgba8Unorm, TextureUsage.ColorTarget, "msaa", 4)), f => f.Commands.BeginRenderPass(Colors(f, f.Kit.ColorView, f.View)), f => { }),
        ["BeginRenderPass_DepthSampleCountDiffers"] = Misuse<ArgumentException>("description", "the depth attachment has 4 sample(s)", f => f.View = f.Device.GetDefaultView(f.Kit.Texture(TextureFormat.Depth32Float, TextureUsage.DepthStencilTarget, "msaa depth", 4)), f => f.Commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new ColorAttachment[] { new(f.Kit.ColorView, LoadOp.Clear, StoreOp.Store) }, Depth = new DepthAttachment(f.View, LoadOp.Clear, StoreOp.Store) }), f => { }),
        ["BeginRenderPass_LoadBelow"] = Misuse<ArgumentOutOfRangeException>("description", "load or store", f => { }, f => f.Commands.BeginRenderPass(Ops(f, (LoadOp)(-1), StoreOp.Store)), f => { }),
        ["BeginRenderPass_LoadAbove"] = Misuse<ArgumentOutOfRangeException>("description", "load or store", f => { }, f => f.Commands.BeginRenderPass(Ops(f, (LoadOp)3, StoreOp.Store)), f => { }),
        ["BeginRenderPass_StoreBelow"] = Misuse<ArgumentOutOfRangeException>("description", "load or store", f => { }, f => f.Commands.BeginRenderPass(Ops(f, LoadOp.Load, (StoreOp)(-1))), f => { }),
        ["BeginRenderPass_StoreAbove"] = Misuse<ArgumentOutOfRangeException>("description", "load or store", f => { }, f => f.Commands.BeginRenderPass(Ops(f, LoadOp.Load, (StoreOp)2)), f => { }),
        ["BeginRenderPass_DepthOpsAbove"] = Misuse<ArgumentOutOfRangeException>("description", "the depth attachment's load or store", f => { }, f => f.Commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [], Depth = new DepthAttachment(f.Kit.DepthView, (LoadOp)3, StoreOp.Store) }), f => { }),
        ["BeginRenderPass_DepthClearBelow"] = Misuse<ArgumentOutOfRangeException>("description", "clear depth -0.01", f => { }, f => f.Commands.BeginRenderPass(Depth(f, -0.01f)), f => { }),
        ["BeginRenderPass_DepthClearAbove"] = Misuse<ArgumentOutOfRangeException>("description", "clear depth 1.01", f => { }, f => f.Commands.BeginRenderPass(Depth(f, 1.01f)), f => { }),
        ["BeginRenderPass_DepthClearNaN"] = Misuse<ArgumentOutOfRangeException>("description", "clear depth NaN", f => { }, f => f.Commands.BeginRenderPass(Depth(f, float.NaN)), f => { }),
        ["BeginRenderPass_StaleLabel"] = Misuse<StaleHandleException>(null, "", f => { }, f => f.Commands.BeginRenderPass(f.Kit.Pass() with { Label = new DebugLabel(new Handle(40, 1)) }), f => { }) with { Stale = _ => new Handle(40, 1) },
        ["BeginComputePass_StaleLabel"] = Misuse<StaleHandleException>(null, "", f => { }, f => f.Commands.BeginComputePass(new DebugLabel(new Handle(40, 1))), f => { }),
        ["SetPipeline_Null"] = Misuse<ArgumentException>("pipeline", "handle is null", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.SetPipeline(default), f => f.Render.End()),
        ["SetPipeline_Stale"] = Misuse<StaleHandleException>(null, "", f => { f.Graphics = f.Kit.Graphics(f.Kit.Layout, [TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "doomed"); f.Device.Destroy(f.Graphics); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Render.SetPipeline(f.Graphics), f => f.Render.End()),
        ["ComputeSetPipeline_Null"] = Misuse<ArgumentException>("pipeline", "handle is null", f => f.Compute = f.Commands.BeginComputePass(), f => f.Compute.SetPipeline(default), f => f.Compute.End()),
        ["SetBindGroup_NegativeIndex"] = Misuse<ArgumentOutOfRangeException>("index", "", f => f.Render = Drawable(f), f => f.Render.SetBindGroup(-1, f.Kit.Textures), f => f.Render.End()),
        ["SetBindGroup_Null"] = Misuse<ArgumentException>("group", "handle is null", f => f.Render = Drawable(f), f => f.Render.SetBindGroup(0, default), f => f.Render.End()),
        ["ComputeSetBindGroup_NegativeIndex"] = Misuse<ArgumentOutOfRangeException>("index", "", f => f.Compute = Dispatchable(f), f => f.Compute.SetBindGroup(-1, f.Kit.Textures), f => f.Compute.End()),
        ["SetVertexBuffer_NegativeSlot"] = Misuse<ArgumentOutOfRangeException>("slot", "", f => f.Render = Drawable(f), f => f.Render.SetVertexBuffer(-1, f.Kit.Vertices), f => f.Render.End()),
        ["SetVertexBuffer_NegativeOffset"] = Misuse<ArgumentOutOfRangeException>("offset", "", f => f.Render = Drawable(f), f => f.Render.SetVertexBuffer(0, f.Kit.Vertices, -1), f => f.Render.End()),
        ["SetVertexBuffer_Null"] = Misuse<ArgumentException>("buffer", "handle is null", f => f.Render = Drawable(f), f => f.Render.SetVertexBuffer(0, default), f => f.Render.End()),
        ["SetVertexBuffer_LacksUsage"] = Misuse<ArgumentException>("buffer", "'indices' lacks Vertex usage", f => f.Render = Drawable(f), f => f.Render.SetVertexBuffer(0, f.Kit.Indices), f => f.Render.End()),
        ["SetIndexBuffer_FormatBelow"] = Misuse<ArgumentOutOfRangeException>("format", "IndexFormat member", f => f.Render = Drawable(f), f => f.Render.SetIndexBuffer(f.Kit.Indices, (IndexFormat)(-1)), f => f.Render.End()),
        ["SetIndexBuffer_FormatAbove"] = Misuse<ArgumentOutOfRangeException>("format", "IndexFormat member", f => f.Render = Drawable(f), f => f.Render.SetIndexBuffer(f.Kit.Indices, (IndexFormat)2), f => f.Render.End()),
        ["SetIndexBuffer_LacksUsage"] = Misuse<ArgumentException>("buffer", "'vertices' lacks Index usage", f => f.Render = Drawable(f), f => f.Render.SetIndexBuffer(f.Kit.Vertices, IndexFormat.Uint16), f => f.Render.End()),
        ["SetIndexBuffer_Stale"] = Misuse<StaleHandleException>(null, "", f => { f.Buffer = f.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Index }).Value; f.Device.Destroy(f.Buffer); f.Render = Drawable(f); }, f => f.Render.SetIndexBuffer(f.Buffer, IndexFormat.Uint16), f => f.Render.End()),
        ["PushConstants_NegativeOffset"] = Misuse<ArgumentOutOfRangeException>("offset", "", f => f.Render = Drawable(f), f => f.Render.PushConstants(1, -1), f => f.Render.End()),
        ["ComputePushConstants_NegativeOffset"] = Misuse<ArgumentOutOfRangeException>("offset", "", f => f.Compute = Dispatchable(f), f => f.Compute.PushConstants(1, -1), f => f.Compute.End()),
        ["PushDebugGroup_NullLabel"] = Misuse<ArgumentException>("label", "needs a label", f => { }, f => f.Commands.PushDebugGroup(default), f => { }),
        ["PushDebugGroup_StaleLabel"] = Misuse<StaleHandleException>(null, "", f => { }, f => f.Commands.PushDebugGroup(new DebugLabel(new Handle(40, 1))), f => { }),
        ["EncoderPushDebugGroup_NullLabel"] = Misuse<ArgumentException>("label", "needs a label", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.PushDebugGroup(default), f => f.Render.End()),
        ["EncoderPushDebugGroup_StaleLabel"] = Misuse<StaleHandleException>(null, "", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.PushDebugGroup(new DebugLabel(new Handle(40, 1))), f => f.Render.End()),
    };

    public static TheoryData<string> Rules() => [.. _rows.Keys];

    [Theory]
    [MemberData(nameof(Rules))]
    public void Rules_Table(string name) => CheckRow(_rows[name]);

    // Records the row's valid frame, then the same calls with the offending one in the middle, and checks what the
    // offending call threw, what the row's follow-up call did in both frames, and that both streams are byte-identical.
    private void CheckRow(Row row)
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);

        var validFrame = new Frame(device, kit);
        byte[] valid = RecordFrame(validFrame, row, offend: false);
        var frame = new Frame(device, kit);
        byte[] refused = RecordFrame(frame, row, offend: true);

        Assert.NotNull(frame.Thrown);
        Assert.IsType(row.Expected, frame.Thrown);
        Assert.Contains(row.Fragment, frame.Thrown.Message, StringComparison.Ordinal);
        if (row.ParamName is not null)
        {
            Assert.Equal(row.ParamName, ((ArgumentException)frame.Thrown).ParamName);
        }

        if (row.Stale is not null)
        {
            Assert.Equal(row.Stale(frame), ((StaleHandleException)frame.Thrown).Handle);
        }

        // The refused call left the state as it was: the follow-up call behaves the same in both frames.
        foreach (Frame recorded in new[] { validFrame, frame })
        {
            if (row.ThenFragment is null)
            {
                Assert.Null(recorded.ThenThrown);
            }
            else
            {
                Assert.IsType<InvalidOperationException>(recorded.ThenThrown);
                Assert.Contains(row.ThenFragment, recorded.ThenThrown.Message, StringComparison.Ordinal);
            }
        }

        Assert.Equal(valid, refused);
    }

    private static Row Rule(string fragment, Action<Frame> before, Action<Frame> offend, Action<Frame> after, int[]? groups = null) =>
        new(typeof(InvalidOperationException), null, fragment, before, offend, after, groups);

    private static Row Misuse<TException>(string? paramName, string fragment, Action<Frame> before, Action<Frame> offend, Action<Frame> after)
        where TException : Exception => new(typeof(TException), paramName, fragment, before, offend, after, null);

    // The main pass with the pipeline and the vertex buffer at a slot; the row's group indices are bound (both by default).
    private static RenderPassEncoder Drawable(Frame frame, int vertexSlot = 0)
    {
        RenderPassEncoder pass = frame.Commands.BeginRenderPass(frame.Kit.Pass());
        pass.SetPipeline(frame.Kit.Pipeline);
        foreach (int index in frame.Groups)
        {
            pass.SetBindGroup(index, index == 0 ? frame.Kit.Textures : frame.Kit.UniformGroup);
        }

        pass.SetVertexBuffer(vertexSlot, frame.Kit.Vertices);
        return pass;
    }

    private static ComputePassEncoder Dispatchable(Frame frame)
    {
        ComputePassEncoder pass = frame.Commands.BeginComputePass();
        pass.SetPipeline(frame.Kit.Compute);
        foreach (int index in frame.Groups)
        {
            pass.SetBindGroup(index, index == 0 ? frame.Kit.Textures : frame.Kit.UniformGroup);
        }

        return pass;
    }

    private static RenderPassDescription Colors(Frame frame, TextureViewHandle first, TextureViewHandle second) =>
        new() { ColorAttachments = new ColorAttachment[] { new(first, LoadOp.Clear, StoreOp.Store), new(second, LoadOp.Clear, StoreOp.Store) }, Label = frame.Kit.Label };

    private static RenderPassDescription Ops(Frame frame, LoadOp load, StoreOp store) =>
        new() { ColorAttachments = new ColorAttachment[] { new(frame.Kit.ColorView, LoadOp.Clear, StoreOp.Store), new(frame.Kit.ColorView, load, store) } };

    private static RenderPassDescription Depth(Frame frame, float clear) =>
        new() { ColorAttachments = new ColorAttachment[] { new(frame.Kit.ColorView, LoadOp.Clear, StoreOp.Store) }, Depth = new DepthAttachment(frame.Kit.DepthView, LoadOp.Clear, StoreOp.Store, clear) };

    private static TextureViewHandle Doomed(Frame frame)
    {
        TextureHandle texture = frame.Kit.Texture(TextureFormat.Rgba8Unorm, TextureUsage.ColorTarget, "doomed");
        TextureViewHandle view = frame.Device.GetDefaultView(texture);
        frame.Device.Destroy(texture);
        return view;
    }

    // Records one frame: the row's calls before, the offending call when asked (catching what it throws), the calls after.
    private byte[] RecordFrame(Frame frame, Row row, bool offend)
    {
        frame.Groups = row.Groups ?? [0, 1];
        _ = frame.Device.BeginFrame(out CommandList commands);
        frame.Commands = commands;
        row.Before(frame);
        if (offend)
        {
            frame.Thrown = Record.Exception(() => row.Offend(frame));
        }

        if (row.Then is not null)
        {
            frame.ThenThrown = Record.Exception(() => row.Then(frame));
        }

        row.After(frame);
        Assert.Equal(FrameStatus.Ready, frame.Device.SubmitFrame(commands));
        return PlanStream.WithoutBarriers(_fixture.BackendDevice.Plans[^1].Commands);
    }

    private sealed record Row(Type Expected, string? ParamName, string Fragment, Action<Frame> Before, Action<Frame> Offend, Action<Frame> After, int[]? Groups)
    {
        /// <summary>The handle a <see cref="StaleHandleException"/> must name, for a stale-handle row.</summary>
        public Func<Frame, Handle>? Stale { get; init; }

        /// <summary>A call made after the offending one in both frames, before <see cref="After"/>.</summary>
        public Action<Frame>? Then { get; init; }

        /// <summary>A fragment of the message <see cref="Then"/> must throw in both frames; null when it must succeed.</summary>
        public string? ThenFragment { get; init; }
    }

    /// <summary>One recorded frame's list, encoders and objects, which a row's calls share.</summary>
    private sealed partial class Frame(GraphicsDevice device, PassKit kit)
    {
        public GraphicsDevice Device { get; } = device;

        public PassKit Kit { get; } = kit;

        public CommandList Commands { get; set; }

        public RenderPassEncoder Render { get; set; }

        public ComputePassEncoder Compute { get; set; }

        public GraphicsPipelineHandle Graphics { get; set; }

        public BindGroupHandle Group { get; set; }

        public TextureViewHandle View { get; set; }

        public BufferHandle Buffer { get; set; }

        public int[] Groups { get; set; } = [0, 1];

        public Exception? Thrown { get; set; }

        public Exception? ThenThrown { get; set; }
    }
}
