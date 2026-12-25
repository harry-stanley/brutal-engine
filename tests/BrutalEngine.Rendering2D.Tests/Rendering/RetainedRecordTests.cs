using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary><see cref="Renderer2D.Prepare"/> and <see cref="Renderer2D.Record"/> with retained draws, on the fake device.</summary>
public sealed class RetainedRecordTests
{
    private static readonly ColorValue _white = new(1, 1, 1, 1);

    [Fact]
    public void Commands_AreExact()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        (TextureViewHandle white, TextureViewHandle other) = (rig.Renderer.WhiteTexture, rig.NewTexture().View);
        Sprite2D[] sprites = [.. Enumerable.Range(1, 4).Select(i => RendererRig.At(10f * i, i == 3 ? other : white) with { MaterialData = 5, Order = (short)(i < 3 ? 0 : i) })];
        Sprite2D[] three = [.. Enumerable.Range(0, 3).Select(i => RendererRig.At(i, default) with { Color = 0x11223344, Flags = SpriteFlags.FlipX })];
        (RetainedBatch2D first, RetainedBatch2D second) = (rig.NewBatch(three), rig.NewBatch(RendererRig.At(7f, white)));
        Matrix3x2 turned = new(0f, 2f, -3f, 0f, 60f, 20f);
        FramePacket2D packet = rig.NewPacket(sprites[0], sprites[1]);
        packet.AddRetained(first, new RetainedDraw2D { Texture = other, Transform = turned, Color = 0x000000FF, Order = 1 });
        packet.AddRetained(second, new RetainedDraw2D { Texture = other, Transform = Matrix3x2.Identity, Order = 2 });
        packet.Add(sprites[2]);
        packet.Add(sprites[3]);
        Camera2D camera = Camera2D.Default with { Position = new Vector2(3f, 5f), Zoom = 2f };

        RecordedFrame drawn = rig.Draw(RendererRig.View(swapchain, packet) with { Camera = camera });

        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        CommandKind[] draw = [CommandKind.SetBindGroup, CommandKind.Draw];
        CommandKind[] bind = [CommandKind.SetVertexBuffer, CommandKind.PushConstants];
        Assert.Equal(
            [
                CommandKind.BeginRenderPass, CommandKind.SetPipeline, CommandKind.SetViewport, CommandKind.SetScissor,
                .. bind, .. draw, .. bind, .. draw, .. bind, CommandKind.Draw, .. bind, CommandKind.Draw, .. draw, CommandKind.EndRenderPass,
            ],
            Kinds(rig));
        List<RecordedDraw> draws = Assert.Single(drawn.Passes).Draws;
        Matrix3x2 clip = draws[0].Push.WorldToClip;
        ulong own = draws[0].Buffer;
        Assert.Equal(
            [
                (own, white, Matrix3x2.Identity, _white, new DrawArguments(6, 2, 0, 0)),
                (Id(rig, first), other, turned, new ColorValue(0, 0, 0, 1), new DrawArguments(6, 3, 0, 0)),
                (Id(rig, second), other, Matrix3x2.Identity, _white, new DrawArguments(6, 1, 0, 0)),
                (own, other, Matrix3x2.Identity, _white, new DrawArguments(6, 1, 0, 2)),
                (own, white, Matrix3x2.Identity, _white, new DrawArguments(6, 1, 0, 3)),
            ],
            draws.Select(each => (each.Buffer, each.Texture, each.Push.Model, each.Push.Color, each.Arguments)));
        Assert.All(draws, each => Assert.Equal((clip, draws[0].Pipeline), (each.Push.WorldToClip, each.Pipeline)));
        Assert.Equal(
            Instances([sprites[0], sprites[1], .. three, RendererRig.At(7f, white), sprites[2], sprites[3]]), draws.SelectMany(each => each.Instances));
        Assert.Equal(2, rig.Recorder.BindGroups.Count);
    }

    // The view covers the right half and shows 160 x 100 units, so bars of 50 pixels are above and below them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyRetained_SetsTheViewsState(bool clears)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RenderView2D view = RendererRig.View(swapchain, Packet(rig, rig.NewBatch(RendererRig.At(1f, default)))) with
        {
            Camera = new Camera2D { Scaling = CameraScaling.HdLetterbox, Zoom = 1f, ReferenceSize = new Vector2(160f, 100f) },
            Viewport = new Rect2D(0.5f, 0f, 0.5f, 1f),
            Clear = clears ? _white : null,
        };
        FramePacket2D sprite = rig.NewPacket(RendererRig.At(1f, rig.Renderer.WhiteTexture));

        RecordedFrame drawn = rig.Draw(view, view with { Packet = sprite });

        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        Assert.Equal(clears ? [2, 2] : [1, 1], drawn.Passes.Select(pass => pass.Draws.Count));
        (RecordedDraw retained, RecordedDraw same) = (drawn.Passes[0].Draws[^1], drawn.Passes[1].Draws[^1]);
        Assert.Equal((new Viewport(160, 50, 160, 100), new ScissorRect(160, 50, 160, 100)), (retained.Viewport, retained.Scissor));
        Assert.Equal(same.Instances, retained.Instances);
        Assert.Equal(same with { Buffer = retained.Buffer, Instances = retained.Instances }, retained);
    }

    // From the sRGB formula, worked out in another language: linear, times the alpha, rounded once.
    [Theory]
    [InlineData(0u, 1f, 1f, 1f, 1f)]
    [InlineData(0xFFFFFFFFu, 1f, 1f, 1f, 1f)]
    [InlineData(0x80808080u, 0.108353506f, 0.108353506f, 0.108353506f, 0.5019607843f)]
    [InlineData(0xC86432FFu, 0.577580440f, 0.127437680f, 0.031896033f, 1f)]
    // 10 lies below the threshold of the formula's straight part, and 11 above it.
    [InlineData(0x0A0BFF40u, 0.000761793214f, 0.000839914858f, 0.2509803922f, 0.2509803922f)]
    [InlineData(0xFFFFFF00u, 0f, 0f, 0f, 0f)]
    public void Color_IsLinearAndPremultiplied(uint color, float r, float g, float b, float a)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();

        RecordedFrame drawn = rig.Draw(RendererRig.View(swapchain, Packet(rig, rig.NewBatch(RendererRig.At(0f, default)), color)));

        ColorValue push = Assert.Single(Assert.Single(drawn.Passes).Draws).Push.Color;
        Assert.Equal(new ColorValue(r, g, b, a), push);
    }

    // A batch of 4 with room for 6. The first view draws it twice and the second once.
    [Theory]
    [InlineData("nothing", 0, 0)]
    [InlineData("one", 2, 1)]
    [InlineData("two", 1, 3)]
    [InlineData("all, the same", 0, 4)]
    [InlineData("more", 0, 6)]
    [InlineData("fewer", 0, 2)]
    public void Uploads_OnlyWhatChanged(string change, int first, int count)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        Sprite2D[] sprites = [.. Enumerable.Range(0, 6).Select(i => RendererRig.At(i, default))];
        RetainedBatch2D batch = rig.NewBatch(sprites.AsSpan(0, 4));
        FramePacket2D twice = Packet(rig, batch);
        twice.AddRetained(batch, twice.Retained[0].Draw);
        RenderView2D[] views = [RendererRig.View(swapchain, twice), RendererRig.View(swapchain, Packet(rig, batch))];
        Assert.True(batch.IsDirty);
        AssertFrame(sprites[..4], new RecordedUpload(Id(rig, batch), 0, 4 * 48));
        AssertFrame(sprites[..4]);

        Sprite2D[] now = sprites[..4];
        switch (change)
        {
            case "one":
                batch.SetInstance(2, now[2] = RendererRig.At(20f, default));
                break;
            case "two":
                batch.SetInstance(3, now[3] = RendererRig.At(20f, default));
                batch.SetInstance(1, now[1] = RendererRig.At(30f, default));
                break;
            case "nothing":
                break;
            default:
                now = change == "more" ? sprites : change == "fewer" ? sprites[2..4] : now;
                batch.SetInstances(now);
                break;
        }

        AssertFrame(now, count == 0 ? [] : [new RecordedUpload(Id(rig, batch), first * 48L, count * 48L)]);
        AssertFrame(now);

        void AssertFrame(Sprite2D[] expected, params RecordedUpload[] uploads)
        {
            RecordedFrame drawn = rig.Draw(views);
            Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
            Assert.Equal(uploads, drawn.Uploads);
            Assert.Equal((uploads.Sum(upload => upload.Size), false), (rig.Renderer.RetainedUploadBytes, batch.IsDirty));
            Assert.Equal([2, 1], drawn.Passes.Select(pass => pass.Draws.Count));
            Assert.All(drawn.Passes.SelectMany(pass => pass.Draws), draw => Assert.Equal(Instances(expected), draw.Instances));
        }
    }

    [Theory]
    [InlineData("culled")]
    [InlineData("no image")]
    [InlineData("empty area")]
    [InlineData("no texture")]
    public void NotDrawn_IsNotUploaded(string why)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RetainedBatch2D batch = rig.NewBatch(RendererRig.At(0f, default));
        RenderView2D view = RendererRig.View(swapchain, Packet(rig, batch));
        FramePacket2D untextured = rig.NewPacket();
        untextured.AddRetained(batch, new RetainedDraw2D { Texture = default, Transform = Matrix3x2.Identity });
        rig.Renderer.Prepare([why switch
        {
            "culled" => view with { Camera = view.Camera with { Position = new Vector2(1_000f, 0f) } },
            "empty area" => view with { Viewport = new Rect2D(0f, 0f, 0.001f, 1f) },
            "no texture" => view with { Packet = untextured },
            _ => view,
        }]);

        if (why == "no texture")
        {
            Assert.Throws<ArgumentException>(() => rig.Record());
            Assert.Empty(rig.LastPasses());
        }
        else
        {
            RecordedFrame drawn = rig.Record(why == "no image" ? [] : null);
            Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
            Assert.Empty(drawn.Uploads);
        }

        Assert.Equal((0, true), (rig.Renderer.RetainedUploadBytes, batch.IsDirty));
        Assert.Equal(48, Assert.Single(rig.Draw(view).Uploads).Size);
    }

    // Two batches in one view with a sprite: the first fits the frame's memory, and the second needs a buffer of its own, which
    // fails once. A view with a sprite follows, and one that draws the second batch again, or not.
    [Theory]
    [InlineData("error", false)]
    [InlineData("error", true)]
    [InlineData("exception", false)]
    public void FailedUpload_IsTriedAgain(string failure, bool sameFrame)
    {
        using RendererRig rig = new(uploadRingBytes: 64 * 1024);
        rig.Options = rig.Options with { Allocator = null };
        SwapchainHandle swapchain = rig.NewSwapchain();
        FramePacket2D sprite = rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture));
        RenderView2D simple = RendererRig.View(swapchain, sprite) with { Clear = _white };
        Assert.All(Enumerable.Range(0, 3), _ => Assert.True(rig.Draw(simple).Result.IsSuccess));
        RetainedBatch2D small = rig.NewBatch(RendererRig.At(0f, default));
        RetainedBatch2D large = rig.NewBatch([.. Enumerable.Repeat(RendererRig.At(1f, default), 1_400)]);
        FramePacket2D both = Packet(rig, small);
        both.AddRetained(large, both.Retained[0].Draw);
        both.Add(sprite.Sprites[0]);
        RenderView2D[] views = [simple with { Packet = both }, simple, simple with { Packet = sameFrame ? Packet(rig, large) : sprite }];
        rig.Recorder.FailAt = rig.Recorder.Created.Count;
        rig.Recorder.Exception = failure == "exception" ? new TimeoutException("Not one the contract names.") : null;

        if (failure == "exception")
        {
            Assert.Throws<TimeoutException>(() => rig.Draw(views));
            Assert.Empty(rig.LastPasses());
        }
        else
        {
            RecordedFrame drawn = rig.Draw(views);
            Assert.Equal(rig.Recorder.Error, drawn.Result.Error);
            Assert.Equal([(LoadOp.Clear, 0), (LoadOp.Clear, 1), (LoadOp.Clear, 1)], drawn.Passes.Select(pass => (pass.Target.Load, pass.Draws.Count)));
        }

        Assert.Equal((false, !sameFrame), (small.IsDirty, large.IsDirty));
        Assert.Equal((sameFrame ? 1_401 : 1) * 48, rig.Renderer.RetainedUploadBytes);

        RecordedFrame next = rig.Draw(views);
        Assert.True(next.Result.IsSuccess, next.Result.ToString());
        Assert.Equal(sameFrame ? [] : [new RecordedUpload(Id(rig, large), 0, 1_400 * 48)], next.Uploads);
        Assert.Equal([1, 1_400, 1], next.Passes[0].Draws.Select(draw => draw.Instances.Length));
        Assert.Equal(large.Instances, next.Passes[0].Draws[1].Instances);
    }

    // The uploads come behind the bind groups and before the memory of the sprites.
    [Theory]
    [InlineData(FakeBackendOperation.CreateBindGroup, true)]
    [InlineData(FakeBackendOperation.CreateBuffer, false)]
    public void OtherFailure_UploadsOrNot(FakeBackendOperation operation, bool staysDirty)
    {
        using RendererRig rig = new(uploadRingBytes: 64 * 1024);
        rig.Options = rig.Options with { MaxInstancesPerFrame = 2_000 };
        SwapchainHandle swapchain = rig.NewSwapchain();
        RetainedBatch2D batch = rig.NewBatch(RendererRig.At(0f, default));
        FramePacket2D packet = Packet(rig, batch);
        RenderView2D view = RendererRig.View(swapchain, packet);
        Sprite2D[] sprites = [.. Enumerable.Repeat(RendererRig.At(0f, rig.Renderer.WhiteTexture), 1_400)];
        FramePacket2D fitting = rig.NewPacket(sprites.AsSpan(0, 1_300));

        // Every frame slot makes its memory for the sprites, which has no room for 1,400 of them.
        Assert.All(Enumerable.Range(0, 3), _ => Assert.True(rig.Draw(view, view with { Packet = fitting }).Result.IsSuccess));
        sprites.AsSpan().CopyTo(packet.Append(1_400));
        batch.SetInstance(0, RendererRig.At(1f, default));
        EngineError error = new(ErrorKind.OutOfMemory, "Scripted by the test.");
        rig.Script.FailNext(operation, error);

        RecordedFrame drawn = rig.Draw(view);

        Assert.Equal(error, drawn.Result.Error);
        Assert.Empty(Assert.Single(drawn.Passes).Draws);
        Assert.Equal((staysDirty, staysDirty ? 0 : 48), (batch.IsDirty, rig.Renderer.RetainedUploadBytes));
        RecordedFrame next = rig.Draw(view);
        Assert.Equal((staysDirty ? 1 : 0, 2), (next.Uploads.Length, Assert.Single(next.Passes).Draws.Count));
        Assert.Equal(1f, Assert.Single(next.Passes[0].Draws[0].Instances).Row2.X);
    }

    [Fact]
    public void LostUpload_StopsReadingThePlan()
    {
        // The handler disposes the renderer with both batches, so nothing of the plan or the second batch can be read.
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        FramePacket2D packet = Packet(rig, rig.NewBatch(RendererRig.At(0f, default)));
        packet.AddRetained(rig.NewBatch(RendererRig.At(0f, default)), packet.Retained[0].Draw);
        RenderView2D view = RendererRig.View(swapchain, packet);
        rig.Device.DeviceLost += (_, _) => rig.Renderer.Dispose();
        rig.Script.FailNext(FakeBackendOperation.CreateBuffer, new EngineError(ErrorKind.Unavailable, "scripted loss"));

        RecordedFrame drawn = rig.Draw(view, view);

        Assert.Equal((true, "scripted loss"), (rig.Device.IsLost, drawn.Result.Error.Message));
    }

    [Theory]
    [InlineData("edited", 48, new[] { 5f, 1f })]
    [InlineData("more", 3 * 48, new[] { 5f, 6f, 7f })]
    [InlineData("emptied", 0, new float[0])]
    // Out of the view, but the plan has it.
    [InlineData("moved out", 48, new[] { 5_000f, 1f })]
    [InlineData("disposed", 0, null)]
    [InlineData("disposed, not drawn", 0, null)]
    [InlineData("disposed, device lost", 0, null)]
    public void EditOrDispose_AfterPrepare(string change, int uploaded, float[]? drawnAt)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        Sprite2D[] sprites = [RendererRig.At(10f, rig.Renderer.WhiteTexture), RendererRig.At(20f, rig.Renderer.WhiteTexture)];
        RetainedBatch2D good = rig.NewBatch(RendererRig.At(40f, default));
        RetainedBatch2D batch = rig.NewBatch(RendererRig.At(0f, default), RendererRig.At(1f, default));
        FramePacket2D packet = rig.NewPacket(sprites[0]);
        RetainedDraw2D draw = new() { Texture = sprites[0].Texture, Transform = Matrix3x2.Identity };
        packet.AddRetained(good, draw);
        packet.AddRetained(batch, change == "disposed, not drawn" ? draw with { Transform = default } : draw);
        packet.Add(sprites[1]);
        RenderView2D[] views = [RendererRig.View(swapchain, rig.NewPacket(sprites[0])), RendererRig.View(swapchain, packet)];
        Assert.True(rig.Draw(views).Result.IsSuccess);
        rig.Renderer.Prepare(views);

        if (drawnAt is null)
        {
            batch.Dispose();
            if (change == "disposed, device lost")
            {
                rig.LoseDevice();
            }

            ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => rig.Record());

            Assert.Equal(typeof(RetainedBatch2D).FullName, e.ObjectName);
            Assert.Contains("Renderer2D.Record: the batch of retained draw 1 of packet 'World' was disposed after Prepare.", e.Message, StringComparison.Ordinal);
            Assert.Contains("there is no plan", Assert.Throws<InvalidOperationException>(() => rig.Record()).Message, StringComparison.Ordinal);
            if (!rig.Device.IsLost)
            {
                // Checked before the first pass. Without the draw, the next frame is whole.
                Assert.Empty(rig.LastPasses());
                packet.Clear();
                packet.AddRetained(good, draw);
                Assert.Equal([1, 1], rig.Draw(views).Passes.Select(pass => pass.Draws.Count));
            }

            return;
        }

        if (change is "edited" or "moved out")
        {
            batch.SetInstance(0, RendererRig.At(drawnAt[0], default));
        }
        else
        {
            batch.SetInstances([.. drawnAt.Select(x => RendererRig.At(x, default))]);
        }

        RecordedFrame drawn = rig.Record();

        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        Assert.Equal(uploaded, rig.Renderer.RetainedUploadBytes);
        float[][] expected = [[10f], [40f], drawnAt, [20f]];
        Assert.Equal(expected.Where(xs => xs.Length > 0), drawn.Passes[1].Draws.Select(each => each.Instances.Select(instance => instance.Row2.X).ToArray()));
    }

    // The checks go view by view, and in each the packet comes before its batches.
    [Theory]
    [InlineData("first batch, second packet", "the batch of retained draw 0")]
    [InlineData("second batch, second packet", "the packet 'World' was changed")]
    [InlineData("disposed packet and batch", "FramePacket2D")]
    public void SeveralMistakes_AfterPrepare_NameTheFirst(string mistakes, string message)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RetainedBatch2D[] batches = [rig.NewBatch(RendererRig.At(0f, default)), rig.NewBatch(RendererRig.At(0f, default))];
        FramePacket2D[] packets = [Packet(rig, batches[0]), Packet(rig, batches[1])];
        rig.Renderer.Prepare([RendererRig.View(swapchain, packets[1]) with { Order = 1 }, RendererRig.View(swapchain, packets[0])]);
        batches[mistakes.StartsWith("first", StringComparison.Ordinal) ? 0 : 1].Dispose();
        if (mistakes.StartsWith("disposed", StringComparison.Ordinal))
        {
            packets[1].Dispose();
        }
        else
        {
            packets[1].Clear();
        }

        InvalidOperationException e = Assert.ThrowsAny<InvalidOperationException>(() => rig.Record());

        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        Assert.Empty(rig.LastPasses());
    }

    // The batch of another renderer counts last, after what the plan checks in any view, and also when the draw isn't visible.
    [Theory]
    [InlineData("another", typeof(ArgumentException), "views[1]: the batch of retained draw 1 of packet 'World' belongs to another renderer.")]
    [InlineData("no renderer", typeof(ArgumentException), "views[1]: the batch of retained draw 1 of packet 'World' belongs to another renderer.")]
    [InlineData("and disposed", typeof(ObjectDisposedException), "views[1]: the batch of retained draw 1 of packet 'World' is disposed.")]
    [InlineData("and too many sprites", typeof(InvalidOperationException), "MaxInstancesPerFrame")]
    [InlineData("twice", typeof(ArgumentException), "views[1]: the batch of retained draw 1 of packet 'World' belongs to another renderer.")]
    public void OtherRenderer_Throws(string what, Type exception, string message)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        Renderer2D other = rig.Create(rig.Options).Value;
        RetainedBatch2DOptions options = new() { Capacity = 1 };
        using RetainedBatch2D foreign = what == "no renderer" ? new RetainedBatch2D(options, rig.RendererMemory) : other.CreateRetainedBatch(options).Value;
        RetainedBatch2D own = rig.NewBatch(RendererRig.At(0f, default));
        FramePacket2D good = Packet(rig, own);
        FramePacket2D bad = Packet(rig, own);
        bad.AddRetained(foreign, default);
        FramePacket2D last = Packet(rig, what == "twice" ? foreign : own);
        if (what == "and too many sprites")
        {
            last = rig.NewPacket([.. Enumerable.Repeat(RendererRig.At(0f, rig.Renderer.WhiteTexture), 1_001)]);
        }
        else if (what == "and disposed")
        {
            foreign.Dispose();
        }

        Exception e = Assert.ThrowsAny<Exception>(() => rig.Renderer.Prepare([.. new[] { good, bad, last }.Select((packet, i) => RendererRig.View(swapchain, packet) with { Order = -i })]));

        Assert.Equal(exception, e.GetType());
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        Assert.Contains("there is no plan", Assert.Throws<InvalidOperationException>(() => rig.Record()).Message, StringComparison.Ordinal);
        Assert.Single(Assert.Single(rig.Draw(RendererRig.View(swapchain, good)).Passes).Draws);
    }

    // One frame of the device with two Record calls, an edit after the first, and the batch disposed before the frame is submitted.
    [Fact]
    public void EditBetweenTwoRecords_ShowsInBoth()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RetainedBatch2D batch = rig.NewBatch(RendererRig.At(0f, default));
        RenderView2D view = RendererRig.View(swapchain, Packet(rig, batch));
        _ = rig.Device.BeginFrame(out CommandList commands);
        _ = commands.AcquireSwapchainImage(swapchain, out SwapchainImage image);
        for (int call = 0; call < 2; call++)
        {
            batch.SetInstance(0, RendererRig.At(5f + call, default));
            rig.Renderer.Prepare([view]);
            Assert.True(rig.Renderer.Record(commands, [new SwapchainFrame2D(swapchain, image)]).IsSuccess);
            Assert.Equal(48, rig.Renderer.RetainedUploadBytes);
        }

        batch.Dispose();
        Assert.Equal(FrameStatus.Ready, rig.Device.SubmitFrame(commands));

        Assert.Equal([6f, 6f], rig.LastPasses().Select(pass => Assert.Single(Assert.Single(pass.Draws).Instances).Row2.X));
    }

    // Until a recovery makes the buffers again, a batch from before it is refused, and nothing else is.
    [Fact]
    public void Record_AfterARecovery_RefusesAnOlderBatch()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RetainedBatch2D old = rig.NewBatch(RendererRig.At(0f, default), RendererRig.At(1f, default));
        Assert.True(rig.Draw(RendererRig.View(swapchain, Packet(rig, old))).Result.IsSuccess);
        rig.LoseDevice();
        Assert.True(rig.Device.Recover().IsSuccess);
        Assert.Equal((2, true), (old.Count, old.IsDirty));

        ArgumentException e = Assert.Throws<ArgumentException>(() => rig.Draw(RendererRig.View(swapchain, Packet(rig, old))));

        Assert.Equal("buffer", e.ParamName);
        Assert.Empty(rig.LastPasses());
        old.Dispose();
        RecordedFrame next = rig.Draw(RendererRig.View(swapchain, Packet(rig, rig.NewBatch(RendererRig.At(3f, default)))));
        Assert.Equal(3f, Assert.Single(Assert.Single(Assert.Single(next.Passes).Draws).Instances).Row2.X);
    }

    [Fact]
    public void Frames_DoNotAllocate()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        Sprite2D[] sprites = [.. Enumerable.Range(0, 32).Select(i => RendererRig.At(i, default))];
        RetainedBatch2D[] batches = [.. Enumerable.Range(0, 101).Select(_ => rig.NewBatch(sprites))];
        RetainedDraw2D draw = new() { Texture = rig.Renderer.WhiteTexture, Transform = Matrix3x2.Identity, Color = 0x80808080 };
        FramePacket2D packet = rig.NewPacket(RendererRig.At(0f, draw.Texture));
        RenderView2D[] views = [RendererRig.View(swapchain, packet)];
        (rig.Script.RecordCalls, rig.Script.RecordPlans) = (false, false);

        // One frame for each of the device's frame slots.
        _ = Frames(new GraphicsDeviceOptions { Logger = rig.Options.Logger }.FramesInFlight);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long uploaded = Frames(1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(1_000 * 48, uploaded);

        [MethodImpl(MethodImplOptions.NoInlining)]
        long Frames(int count)
        {
            long bytes = 0;
            for (int frame = 0; frame < count; frame++)
            {
                packet.Clear();
                foreach (RetainedBatch2D batch in batches)
                {
                    packet.AddRetained(batch, draw);
                }

                packet.Append(1)[0] = sprites[0] with { Texture = draw.Texture };
                batches[50].SetInstance(frame % 32, sprites[frame % 7]);
                rig.Renderer.Prepare(views);
                _ = rig.Device.BeginFrame(out CommandList commands);
                _ = commands.AcquireSwapchainImage(swapchain, out SwapchainImage image);
                SwapchainFrame2D target = new(swapchain, image);
                bool isRecorded = rig.Renderer.Record(commands, new ReadOnlySpan<SwapchainFrame2D>(in target)).IsSuccess;
                _ = rig.Device.SubmitFrame(commands);
                bytes += isRecorded ? rig.Renderer.RetainedUploadBytes : long.MinValue;
            }

            return bytes;
        }
    }

    // A packet that draws a batch where its instances are, with the white texture.
    private static FramePacket2D Packet(RendererRig rig, RetainedBatch2D batch, uint color = 0)
    {
        FramePacket2D packet = rig.NewPacket();
        packet.AddRetained(batch, new RetainedDraw2D { Texture = rig.Renderer.WhiteTexture, Transform = Matrix3x2.Identity, Color = color });
        return packet;
    }

    private static IEnumerable<SpriteInstance> Instances(IEnumerable<Sprite2D> sprites) => sprites.Select(sprite => SpriteInstance.Create(sprite, 0));

    // The buffer's id on the device, by which the recorded commands name it.
    private static ulong Id(RendererRig rig, RetainedBatch2D batch) => rig.Backend.LastDevice!.Objects.GetId(batch.Buffer);

    // The commands of the last frame from its first pass on.
    private static List<CommandKind> Kinds(RendererRig rig)
    {
        List<CommandKind> kinds = [];
        for (var reader = new CommandReader(rig.Backend.LastDevice!.Plans[^1].Commands); reader.MoveNext();)
        {
            kinds.Add(reader.Kind);
        }

        int begin = kinds.IndexOf(CommandKind.BeginRenderPass);
        return kinds[begin..(kinds.LastIndexOf(CommandKind.EndRenderPass) + 1)];
    }
}
