using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Tests.Device;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <content>
/// The guards every pass and debug-group member checks before its arguments and rules: the owner thread, disposal, a
/// <c>default</c> list or encoder, and a list or encoder of a submitted frame. Each row passes arguments the member would
/// reject, so the guards are shown to come first.
/// </content>
public sealed partial class PassEncodingTests
{
    public static TheoryData<string> GuardedMembers() =>
    [
        "RenderPassEncoder.SetPipeline", "RenderPassEncoder.SetBindGroup", "RenderPassEncoder.SetVertexBuffer",
        "RenderPassEncoder.SetIndexBuffer", "RenderPassEncoder.SetViewport", "RenderPassEncoder.SetScissor",
        "RenderPassEncoder.PushConstants", "RenderPassEncoder.Draw", "RenderPassEncoder.DrawIndexed",
        "RenderPassEncoder.PushDebugGroup", "RenderPassEncoder.PopDebugGroup", "RenderPassEncoder.End",
        "ComputePassEncoder.SetPipeline", "ComputePassEncoder.SetBindGroup", "ComputePassEncoder.PushConstants",
        "ComputePassEncoder.Dispatch", "ComputePassEncoder.End",
        "CommandList.BeginRenderPass", "CommandList.BeginComputePass", "CommandList.PushDebugGroup", "CommandList.PopDebugGroup",
    ];

    [Theory]
    [MemberData(nameof(GuardedMembers))]
    public void OtherThread_ThrowsBeforeArguments(string member)
    {
        GraphicsDevice device = _fixture.Create();
        _ = device.BeginFrame(out CommandList commands);
        (RenderPassEncoder render, ComputePassEncoder compute) = Open(commands, member);

        Exception? thrown = GraphicsDeviceThreadTests.OnOtherThread(() => CallInvalid(member, commands, render, compute));

        WrongThreadException wrongThread = Assert.IsType<WrongThreadException>(thrown);
        Assert.Equal(member, wrongThread.ApiName);
        // The pass is still open and usable on the owner thread.
        Close(render, compute);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
    }

    [Theory]
    [MemberData(nameof(GuardedMembers))]
    public void AfterDispose_ThrowsBeforeArguments(string member)
    {
        GraphicsDevice device = _fixture.Create();
        _ = device.BeginFrame(out CommandList commands);
        (RenderPassEncoder render, ComputePassEncoder compute) = Open(commands, member);
        device.Dispose();

        ObjectDisposedException disposed = Assert.Throws<ObjectDisposedException>(() => CallInvalid(member, commands, render, compute));

        Assert.Equal(typeof(GraphicsDevice).FullName, disposed.ObjectName);
    }

    [Theory]
    [MemberData(nameof(GuardedMembers))]
    public void Default_Throws(string member)
    {
        GraphicsDevice device = _fixture.Create();
        _ = device.BeginFrame(out CommandList commands);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => CallInvalid(member, default, default, default));

        Assert.Contains(member, thrown.Message, StringComparison.Ordinal);
        Assert.Contains("default", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
    }

    [Theory]
    [MemberData(nameof(GuardedMembers))]
    public void SubmittedFrame_ThrowsBeforeArguments(string member)
    {
        GraphicsDevice device = _fixture.Create();
        _ = device.BeginFrame(out CommandList earlier);
        (RenderPassEncoder render, ComputePassEncoder compute) = Open(earlier, member);
        Close(render, compute);
        _ = device.SubmitFrame(earlier);
        _ = device.BeginFrame(out CommandList commands);
        // The open frame has a pass of the same index open, so only the frame check can refuse the old encoder.
        (RenderPassEncoder open, ComputePassEncoder openCompute) = Open(commands, member);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => CallInvalid(member, earlier, render, compute));

        Assert.Contains("belongs to frame 0", thrown.Message, StringComparison.Ordinal);
        Close(open, openCompute);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
    }

    // Opens the pass a member needs: a render pass for the render encoder, a compute pass for the compute encoder.
    private static (RenderPassEncoder Render, ComputePassEncoder Compute) Open(CommandList commands, string member)
    {
        TextureHandle target = commands.Device!.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 4, Height = 4, Usage = TextureUsage.ColorTarget }).Value;
        return member.Split('.')[0] switch
        {
            nameof(RenderPassEncoder) => (commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new ColorAttachment[] { new(commands.Device.GetDefaultView(target), LoadOp.Clear, StoreOp.Store) } }), default),
            nameof(ComputePassEncoder) => (default, commands.BeginComputePass()),
            _ => (default, default),
        };
    }

    private static void Close(RenderPassEncoder render, ComputePassEncoder compute)
    {
        if (render.Device is not null)
        {
            render.End();
        }

        if (compute.Device is not null)
        {
            compute.End();
        }
    }

    // Calls a member with arguments it would reject: null or stale handles, negative numbers, undefined enum values, an
    // empty pass, and unbalanced debug groups.
    private static void CallInvalid(string member, CommandList commands, RenderPassEncoder render, ComputePassEncoder compute)
    {
        var stale = new DebugLabel(new Handle(40, 1));
        Action call = member switch
        {
            "RenderPassEncoder.SetPipeline" => () => render.SetPipeline(default),
            "RenderPassEncoder.SetBindGroup" => () => render.SetBindGroup(-1, default),
            "RenderPassEncoder.SetVertexBuffer" => () => render.SetVertexBuffer(-1, default, -1),
            "RenderPassEncoder.SetIndexBuffer" => () => render.SetIndexBuffer(default, (IndexFormat)9),
            "RenderPassEncoder.SetViewport" => () => render.SetViewport(new Viewport(0, 0, -1, -1)),
            "RenderPassEncoder.SetScissor" => () => render.SetScissor(new ScissorRect(-1, -1, -1, -1)),
            "RenderPassEncoder.PushConstants" => () => render.PushConstants(1, -1),
            "RenderPassEncoder.Draw" => () => render.Draw(new DrawArguments(3)),
            "RenderPassEncoder.DrawIndexed" => () => render.DrawIndexed(new DrawIndexedArguments(3)),
            "RenderPassEncoder.PushDebugGroup" => () => render.PushDebugGroup(default),
            "RenderPassEncoder.PopDebugGroup" => () => render.PopDebugGroup(),
            "RenderPassEncoder.End" => () => render.End(),
            "ComputePassEncoder.SetPipeline" => () => compute.SetPipeline(default),
            "ComputePassEncoder.SetBindGroup" => () => compute.SetBindGroup(-1, default),
            "ComputePassEncoder.PushConstants" => () => compute.PushConstants(1, -1),
            "ComputePassEncoder.Dispatch" => () => compute.Dispatch(1),
            "ComputePassEncoder.End" => () => compute.End(),
            "CommandList.BeginRenderPass" => () => commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [] }),
            "CommandList.BeginComputePass" => () => commands.BeginComputePass(stale),
            "CommandList.PushDebugGroup" => () => commands.PushDebugGroup(default),
            _ => () => commands.PopDebugGroup(),
        };
        call();
    }
}
