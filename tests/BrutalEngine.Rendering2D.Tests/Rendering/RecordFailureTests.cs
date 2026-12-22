using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary><see cref="Renderer2D.Record"/> when the device fails, is lost or refuses a sprite's texture.</summary>
public sealed class RecordFailureTests
{
    private static readonly ColorValue _clear = new(0f, 0f, 1f, 1f);

    [Fact]
    public void FailedAllocation_OthersDraw()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RenderView2D view = RendererRig.View(swapchain, rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture))) with { Clear = _clear };

        // The first view gets no bind group and the second, which makes one, no memory: the device can't make its ring.
        EngineError first = new(ErrorKind.OutOfMemory, "no bind group", 1);
        rig.Script.FailNext(FakeBackendOperation.CreateBindGroup, first);
        rig.Script.FailNext(FakeBackendOperation.CreateBuffer, new EngineError(ErrorKind.OutOfMemory, "no memory", 2));

        RecordedFrame drawn = rig.Draw(view, view, view);

        Assert.Equal(first, drawn.Result.Error);
        Assert.Equal([0, 0, 1], drawn.Passes.Select(pass => pass.Draws.Count));
        Assert.All(drawn.Passes, pass => Assert.Equal((LoadOp.Clear, _clear), (pass.Target.Load, pass.Target.ClearColor)));
        Assert.Equal(3, rig.Renderer.RecordedViews);

        // Nothing of it stays.
        RecordedFrame next = rig.Draw(view, view, view);
        Assert.True(next.Result.IsSuccess);
        Assert.Equal([1, 1, 1], next.Passes.Select(pass => pass.Draws.Count));
    }

    [Theory]
    [InlineData(FakeBackendOperation.CreateBindGroup)]
    [InlineData(FakeBackendOperation.CreateBuffer)]
    public void FailedClearQuad_LeavesTheViewOut(FakeBackendOperation operation)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RenderView2D view = RendererRig.View(swapchain, rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture))) with { Clear = _clear, Viewport = new Rect2D(0f, 0f, 0.5f, 1f) };
        EngineError error = new(ErrorKind.OutOfMemory, "no quad");
        rig.Script.FailNext(operation, error);

        RecordedFrame drawn = rig.Draw(view, view);

        Assert.Equal(error, drawn.Result.Error);
        Assert.Equal([(LoadOp.Load, 0), (LoadOp.Load, 2)], drawn.Passes.Select(pass => (pass.Target.Load, pass.Draws.Count)));
    }

    [Theory]
    [InlineData("before", false)]
    [InlineData("before", true)]
    [InlineData("bind group", false)]
    [InlineData("memory", false)]
    [InlineData("after an error", false)]
    public void LostDevice_RecoversNextFrame(string when, bool empty)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        EngineError loss = new(ErrorKind.Unavailable, "scripted loss", -4);
        rig.Renderer.Prepare([Fresh(), Fresh()]);
        rig.Script.FailNext(when == "before" ? FakeBackendOperation.BeginFrame : when == "bind group" ? FakeBackendOperation.CreateBindGroup : FakeBackendOperation.CreateBuffer, loss);
        if (when == "after an error")
        {
            // The first view fails without a loss, and the second loses the device.
            rig.Script.FailNext(FakeBackendOperation.CreateBindGroup, new EngineError(ErrorKind.OutOfMemory, "no bind group"));
        }

        RecordedFrame lost = rig.Record();

        Assert.True(rig.Device.IsLost);
        Assert.Equal(ErrorKind.Unavailable, lost.Result.Error.Kind);
        Assert.Equal(when is "bind group" or "memory" ? "scripted loss" : "Renderer2D.Record: the device is lost.", lost.Result.Error.Message);

        // Preparing works while it is lost, and recording says so again.
        rig.Renderer.Prepare([Fresh()]);
        Assert.Equal(ErrorKind.Unavailable, rig.Record().Result.Error.Kind);

        Assert.True(rig.Device.Recover().IsSuccess);
        RecordedFrame drawn = rig.Draw(Fresh(), Fresh());
        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        Assert.Equal(empty ? [0, 0] : [1, 1], drawn.Passes.Select(pass => pass.Draws.Count));

        // The white texture is another one after the recovery, and the null handle before it.
        RenderView2D Fresh() => RendererRig.View(
            swapchain, empty || rig.Device.IsLost ? rig.NewPacket() : rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture)));
    }

    [Theory]
    [InlineData("Record")]
    [InlineData("Prepare")]
    [InlineData("Dispose")]
    public void DeviceLostHandler_FindsNoPlan(string member)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RenderView2D view = RendererRig.View(swapchain, rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture)));
        RenderView2D empty = RendererRig.View(swapchain, rig.NewPacket());
        int calls = 0;
        rig.Device.DeviceLost += (_, _) =>
        {
            calls++;
            Assert.Throws<InvalidOperationException>(() => rig.Renderer.Record(default, []));
            if (member == "Prepare")
            {
                rig.Renderer.Prepare([empty, empty, empty]);
            }
            else if (member == "Dispose")
            {
                rig.Renderer.Dispose();
                rig.DestroySwapchains();
            }
        };
        rig.Script.FailNext(FakeBackendOperation.CreateBuffer, new EngineError(ErrorKind.Unavailable, "scripted loss"));

        Assert.Equal("scripted loss", rig.Draw(view, view).Result.Error.Message);

        Assert.Equal(1, calls);
        Assert.True(rig.Device.Recover().IsSuccess);
        if (member == "Prepare")
        {
            Assert.Equal(3, rig.Record().Passes.Length);
        }
        else if (member == "Record")
        {
            Assert.Throws<InvalidOperationException>(() => rig.Record());
        }
    }

    [Fact]
    public void StaleTexture_EndsThePass()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RenderView2D stale = RendererRig.View(swapchain, rig.NewPacket(RendererRig.At(0f, rig.NewTexture().View)));
        RenderView2D good = RendererRig.View(swapchain, rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture)));
        rig.DestroyTextures();

        // The rig submits the frame, which the device refuses while a pass is open. The view before is in it.
        Assert.Throws<StaleHandleException>(() => rig.Draw(good, stale, good));
        Assert.Single(Assert.Single(rig.LastPasses()).Draws);

        RecordedFrame next = rig.Draw(good, good);
        Assert.True(next.Result.IsSuccess);
        Assert.Equal([1, 1], next.Passes.Select(pass => pass.Draws.Count));
    }

    [Theory]
    [InlineData("the target", typeof(InvalidOperationException), 1)]
    [InlineData("none", typeof(ArgumentException), 0)]
    [InlineData("format", typeof(ArgumentOutOfRangeException), 0)]
    [InlineData("no image", typeof(ArgumentException), 0)]
    public void RefusedDraw_LeavesNoPassOpen(string fault, Type exception, int passes)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        SwapchainImage image = rig.NewTexture(TextureUsage.Sampled | TextureUsage.ColorTarget, 320, 200);
        rig.Renderer.Prepare([RendererRig.View(swapchain, rig.NewPacket(RendererRig.At(0f, fault == "none" ? default : image.View)))]);

        image = fault == "format" ? image with { Format = TextureFormat.Bgra8Unorm } : fault == "no image" ? default : image;
        Exception e = Assert.ThrowsAny<Exception>(() => rig.Record([new SwapchainFrame2D(swapchain, image)]));

        // The device finds the target among the sprites' textures only inside the pass.
        Assert.Equal(exception, e.GetType());
        Assert.Equal(passes, rig.LastPasses().Length);
    }
}
