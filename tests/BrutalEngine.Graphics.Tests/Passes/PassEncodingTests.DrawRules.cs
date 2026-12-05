using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <content>
/// The draw-state rules across passes and after refused calls, table-tested like <c>Rules_Table</c>: pipelines and
/// index buffers don't carry into the next pass, a refused call binds nothing, and the arguments are checked before the
/// rules.
/// </content>
public sealed partial class PassEncodingTests
{
    private static readonly Dictionary<string, Row> _drawRows = new()
    {
        // A pass starts with nothing bound, whatever the pass before it bound.
        ["Draw_PipelineOnlyInEarlierPass"] = Rule("no pipeline is set", f => f.Render = AfterBoundPass(f, index: false), f => f.Render.Draw(new DrawArguments(3)), f => f.Render.End()),
        ["SetBindGroup_PipelineOnlyInEarlierPass"] = Rule("no pipeline is set", f => f.Render = AfterBoundPass(f, index: false), f => f.Render.SetBindGroup(0, f.Kit.Textures), f => f.Render.End()),
        ["DrawIndexed_IndexBufferOnlyInEarlierPass"] = Rule("no index buffer", f => { f.Render = AfterBoundPass(f, index: true); f.Render.SetPipeline(f.Kit.Pipeline); f.Render.SetBindGroup(0, f.Kit.Textures); f.Render.SetBindGroup(1, f.Kit.UniformGroup); f.Render.SetVertexBuffer(0, f.Kit.Vertices); }, f => f.Render.DrawIndexed(new DrawIndexedArguments(3)), f => f.Render.End()),

        // A refused SetPipeline or SetIndexBuffer leaves nothing bound: the draw after it is still refused.
        ["SetPipeline_NullThenDraw"] = Misuse<ArgumentException>("pipeline", "handle is null", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.SetPipeline(default), f => f.Render.End()) with { Then = f => f.Render.Draw(new DrawArguments(3)), ThenFragment = "no pipeline is set" },
        ["SetPipeline_StaleThenDraw"] = Misuse<StaleHandleException>(null, "", f => { f.Graphics = f.Kit.Graphics(f.Kit.Layout, [TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "doomed"); f.Device.Destroy(f.Graphics); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Render.SetPipeline(f.Graphics), f => f.Render.End()) with { Then = f => f.Render.Draw(new DrawArguments(3)), ThenFragment = "no pipeline is set" },
        ["SetIndexBuffer_FormatThenDrawIndexed"] = Misuse<ArgumentOutOfRangeException>("format", "IndexFormat member", f => f.Render = Drawable(f), f => f.Render.SetIndexBuffer(f.Kit.Indices, (IndexFormat)2), f => f.Render.End()) with { Then = f => f.Render.DrawIndexed(new DrawIndexedArguments(3)), ThenFragment = "no index buffer" },
        ["SetIndexBuffer_UsageThenDrawIndexed"] = Misuse<ArgumentException>("buffer", "'vertices' lacks Index usage", f => f.Render = Drawable(f), f => f.Render.SetIndexBuffer(f.Kit.Vertices, IndexFormat.Uint16), f => f.Render.End()) with { Then = f => f.Render.DrawIndexed(new DrawIndexedArguments(3)), ThenFragment = "no index buffer" },
        ["SetIndexBuffer_StaleThenDrawIndexed"] = Misuse<StaleHandleException>(null, "", f => { f.Buffer = f.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Index }).Value; f.Device.Destroy(f.Buffer); f.Render = Drawable(f); }, f => f.Render.SetIndexBuffer(f.Buffer, IndexFormat.Uint16), f => f.Render.End()) with { Then = f => f.Render.DrawIndexed(new DrawIndexedArguments(3)), ThenFragment = "no index buffer" },

        // The arguments are checked before the rules: with no pipeline set, a bad argument still wins.
        ["SetBindGroup_NoPipelineNegativeIndex"] = Misuse<ArgumentOutOfRangeException>("index", "", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.SetBindGroup(-1, f.Kit.Textures), f => f.Render.End()),
        ["SetBindGroup_NoPipelineNull"] = Misuse<ArgumentException>("group", "handle is null", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Render.SetBindGroup(0, default), f => f.Render.End()),
    };

    public static TheoryData<string> DrawRules() => [.. _drawRows.Keys];

    [Theory]
    [MemberData(nameof(DrawRules))]
    public void DrawRules_Table(string name) => CheckRow(_drawRows[name]);

    [Fact]
    public void SetPipeline_KeepsIndexBuffer()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);

        // The index buffer is bound before the pipeline changes (to one of the same layout, which keeps the groups); the
        // indexed draw after the change is recorded.
        _ = device.BeginFrame(out CommandList commands);
        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        render.SetPipeline(kit.Pipeline);
        render.SetBindGroup(0, kit.Textures);
        render.SetBindGroup(1, kit.UniformGroup);
        render.SetVertexBuffer(0, kit.Vertices);
        render.SetIndexBuffer(kit.Indices, IndexFormat.Uint16);
        render.SetPipeline(kit.Sibling);
        render.DrawIndexed(new DrawIndexedArguments(6));
        render.End();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        Assert.Equal(new DrawIndexedArguments(6), Assert.Single(Records<DrawIndexedCommand>(CommandKind.DrawIndexed)).Arguments);
    }

    // Records a pass that sets the pipeline (and the index buffer when asked) and ends, then begins the next pass.
    private static RenderPassEncoder AfterBoundPass(Frame frame, bool index)
    {
        RenderPassEncoder earlier = frame.Commands.BeginRenderPass(frame.Kit.Pass());
        earlier.SetPipeline(frame.Kit.Pipeline);
        if (index)
        {
            earlier.SetIndexBuffer(frame.Kit.Indices, IndexFormat.Uint16);
        }

        earlier.End();
        return frame.Commands.BeginRenderPass(frame.Kit.Pass());
    }
}
