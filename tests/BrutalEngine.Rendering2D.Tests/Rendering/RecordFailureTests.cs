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

        // No pass for the first view: an image that no pass writes is cleared to black by the device, not left undefined.
        Assert.Equal(error, drawn.Result.Error);
        RecordedPass pass = Assert.Single(drawn.Passes);
        Assert.Equal((LoadOp.Load, 2), (pass.Target.Load, pass.Draws.Count));
        Assert.Equal((2, 0), (rig.Renderer.RecordedViews, rig.Renderer.SkippedViews));
    }

    [Theory]
    [InlineData("error")]
    [InlineData("loss")]
    [InlineData("loss, then Prepare")]
    [InlineData("loss, then Dispose")]
    public void FailedSpritesAfterTheClearQuad_KeepTheClear(string failure)
    {
        // The smallest ring holds 1,365 instances: the quad of the large view fits, and its 1,400 sprites need another buffer.
        using RendererRig rig = new(uploadRingBytes: 64 * 1024);
        rig.Options = rig.Options with { MaxInstancesPerFrame = 2_000 };
        SwapchainHandle swapchain = rig.NewSwapchain();
        Sprite2D sprite = RendererRig.At(0f, rig.Renderer.WhiteTexture);
        RenderView2D small = RendererRig.View(swapchain, rig.NewPacket(sprite)) with { Clear = _clear, Viewport = new Rect2D(0f, 0f, 0.5f, 1f) };
        RenderView2D large = small with { Packet = rig.NewPacket([.. Enumerable.Repeat(sprite, 1_400)]) };

        // Every frame slot makes its ring, so the next buffer is the one for the sprites.
        for (int frame = 0; frame < 3; frame++)
        {
            Assert.True(rig.Draw(small).Result.IsSuccess);
        }

        rig.Device.DeviceLost += (_, _) =>
        {
            if (failure.EndsWith("Prepare", StringComparison.Ordinal))
            {
                rig.Renderer.Prepare([small, small]);
            }
            else if (failure.EndsWith("Dispose", StringComparison.Ordinal))
            {
                rig.Renderer.Dispose();
                rig.DestroySwapchains();
            }
        };
        bool isLost = failure != "error";
        rig.Script.FailNext(FakeBackendOperation.CreateBuffer, new EngineError(isLost ? ErrorKind.Unavailable : ErrorKind.OutOfMemory, "no memory for the sprites"));

        RecordedFrame drawn = rig.Draw(large, small);

        // The quad alone, then the other view with both; and no pass at all on a lost device.
        (LoadOp Load, int Draws, ColorValue First)[] expected = isLost ? [] : [(LoadOp.Load, 1, _clear), (LoadOp.Load, 2, _clear)];
        Assert.Equal((isLost, "no memory for the sprites"), (rig.Device.IsLost, drawn.Result.Error.Message));
        Assert.Equal(expected, drawn.Passes.Select(pass => (pass.Target.Load, pass.Draws.Count, pass.Draws[0].Push.Color)));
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
    [InlineData("Prepare, then throw")]
    [InlineData("Dispose")]
    public void DeviceLostHandler_FindsNoPlan(string member)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RenderView2D view = RendererRig.View(swapchain, rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture)));
        RenderView2D empty = RendererRig.View(swapchain, rig.NewPacket());
        bool prepares = member.StartsWith("Prepare", StringComparison.Ordinal);
        bool throws = member.EndsWith("throw", StringComparison.Ordinal);
        int calls = 0;
        rig.Device.DeviceLost += (_, _) =>
        {
            calls++;
            Assert.Throws<InvalidOperationException>(() => rig.Renderer.Record(default, []));
            if (prepares)
            {
                rig.Renderer.Prepare([empty, empty, empty]);
            }
            else if (member == "Dispose")
            {
                rig.Renderer.Dispose();
                rig.DestroySwapchains();
            }

            if (throws)
            {
                throw new TimeoutException("the handler's own");
            }
        };
        rig.Script.FailNext(FakeBackendOperation.CreateBuffer, new EngineError(ErrorKind.Unavailable, "scripted loss"));

        if (throws)
        {
            Assert.Throws<TimeoutException>(() => rig.Draw(view, view));
        }
        else
        {
            Assert.Equal("scripted loss", rig.Draw(view, view).Result.Error.Message);
        }

        // The plan that the handler has prepared is there after the recovery, also when it threw.
        Assert.Equal(1, calls);
        Assert.True(rig.Device.Recover().IsSuccess);
        if (prepares)
        {
            Assert.Equal(3, rig.Record().Passes.Length);
        }
        else if (member == "Record")
        {
            Assert.Throws<InvalidOperationException>(() => rig.Record());
        }
    }

    [Fact]
    public void LostBindGroup_StopsReadingThePlan()
    {
        // Three batches need three bind groups, and the first one loses the device. The plan that the handler prepares takes the
        // place of theirs in memory. Its second batch has no texture, and making a bind group for that throws, lost or not.
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RenderView2D view = InBatches(rig.Renderer.WhiteTexture, rig.NewTexture().View, rig.NewTexture().View);
        RenderView2D next = InBatches(rig.Renderer.WhiteTexture, default, rig.Renderer.WhiteTexture);
        int calls = 0;
        rig.Device.DeviceLost += (_, _) =>
        {
            calls++;
            rig.Renderer.Prepare([next]);
        };
        rig.Script.FailNext(FakeBackendOperation.CreateBindGroup, new EngineError(ErrorKind.Unavailable, "scripted loss"));

        Result result = rig.Draw(view).Result;

        Assert.Equal((1, "scripted loss"), (calls, result.Error.Message));

        RenderView2D InBatches(params TextureViewHandle[] textures) => RendererRig.View(
            swapchain, rig.NewPacket([.. textures.Select((texture, i) => RendererRig.At(0f, texture) with { Order = (short)i })]));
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
