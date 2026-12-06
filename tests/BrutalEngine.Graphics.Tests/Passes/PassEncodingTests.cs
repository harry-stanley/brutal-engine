using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Tests.Backend;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <summary>
/// Render passes recorded through a <see cref="CommandList"/> (docs/design/graphics.md section 9): their commands with
/// resolved ids, in order, and every encoding rule refused at the offending call with nothing recorded.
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

    [Fact]
    public void BeginRenderPassAndEnd_Recorded()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        BackendObjectTable ids = _fixture.BackendDevice.Objects;

        _ = device.BeginFrame(out CommandList commands);
        commands.BeginRenderPass(kit.Pass()).End();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        var reader = new CommandReader(_fixture.BackendDevice.Plans[^1].Commands);
        Assert.True(reader.MoveNext());
        Assert.Equal(CommandKind.BeginRenderPass, reader.Kind);
        BeginRenderPassCommand begin = reader.Payload<BeginRenderPassCommand>();
        Assert.Equal((1, true, kit.Label, -1), (begin.ColorCount, begin.HasDepth, begin.Label, begin.TimestampQueryIndex));
        AttachmentCommand[] attachments = reader.Trailing<AttachmentCommand>().ToArray();
        Assert.Equal(2, attachments.Length);
        Assert.Equal((ids.GetId(kit.ColorView), LoadOp.Clear, StoreOp.Store, new ColorValue(0.25f, 0.5f, 0.75f, 1)), (attachments[0].View, attachments[0].Load, attachments[0].Store, attachments[0].ClearColor));
        Assert.Equal((ids.GetId(kit.DepthView), LoadOp.Clear, StoreOp.DontCare, 0.5f), (attachments[1].View, attachments[1].Load, attachments[1].Store, attachments[1].ClearDepth));
        Assert.True(reader.MoveNext());
        Assert.Equal(CommandKind.EndRenderPass, reader.Kind);
        Assert.Equal(-1, reader.Payload<EndPassCommand>().TimestampQueryIndex);
        Assert.False(reader.MoveNext());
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

        var reader = new CommandReader(_fixture.BackendDevice.Plans[^1].Commands);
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
        Assert.Throws<InvalidOperationException>(() => commands.BeginRenderPass(kit.Pass()));
        Assert.Throws<InvalidOperationException>(() => device.SubmitFrame(commands));
        render.End();
        Assert.Throws<InvalidOperationException>(render.End);
        commands.BeginRenderPass(kit.Pass()).End();
        Assert.Equal(FrameStatus.DeviceLost, device.SubmitFrame(commands));

        Assert.Equal(calls, _fixture.BackendDevice.Calls.Count);
        Assert.Equal(plans, _fixture.BackendDevice.Plans.Count);
    }

    // The payloads of every record of a kind in the last plan, in order.
    private List<T> Records<T>(CommandKind kind)
        where T : unmanaged
    {
        var records = new List<T>();
        var reader = new CommandReader(_fixture.BackendDevice.Plans[^1].Commands);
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
