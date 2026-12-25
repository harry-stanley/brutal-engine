using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary><see cref="Renderer2D.Prepare"/> and <see cref="Renderer2D.Record"/> on the fake device: what a frame draws.</summary>
public sealed class RecordTests
{
    // A 320 x 200 target and a camera at (10, 20) with 160 x 200 or 160 x 50 reference units and zoom 2. Worked out by hand:
    // the drawn rectangle, then the clip coordinates of a world point (x, y), as x * ScaleX + MoveX and y * ScaleY + MoveY. The
    // row with a viewport has no clear.
    [Theory]
    [InlineData(CameraScaling.Screen, 200, false, new[] { 0, 0, 320, 200 }, new[] { 0.0125f, -1.125f, -0.02f, 1.4f }, TextureFormat.Bgra8UnormSrgb, Filter.Nearest)]
    [InlineData(CameraScaling.HdLetterbox, 200, false, new[] { 80, 0, 160, 200 }, new[] { 0.025f, -0.25f, -0.02f, 0.4f }, TextureFormat.Rgba8UnormSrgb, Filter.Linear)]
    [InlineData(CameraScaling.HdLetterbox, 50, false, new[] { 0, 50, 320, 100 }, new[] { 0.025f, -0.25f, -0.08f, 1.6f }, TextureFormat.Rgba8UnormSrgb, Filter.Linear)]
    [InlineData(CameraScaling.HdCrop, 200, false, new[] { 0, 0, 320, 200 }, new[] { 0.025f, -0.25f, -0.04f, 0.8f }, TextureFormat.Bgra8UnormSrgb, Filter.Linear)]
    [InlineData(CameraScaling.HdExpand, 200, false, new[] { 0, 0, 320, 200 }, new[] { 0.0125f, -0.125f, -0.02f, 0.4f }, TextureFormat.Rgba8UnormSrgb, Filter.Nearest)]
    [InlineData(CameraScaling.Screen, 200, true, new[] { 80, 100, 160, 50 }, new[] { 0.025f, -1.25f, -0.08f, 2.6f }, TextureFormat.Bgra8UnormSrgb, Filter.Nearest)]
    public void View_SetsPassAndCamera(
        CameraScaling scaling, int referenceHeight, bool hasViewport, int[] rectangle, float[] clipScaleAndMove, TextureFormat format, Filter filter)
    {
        using RendererRig rig = new();
        rig.Options = rig.Options with { SpriteFilter = filter };
        rig.Script.SwapchainInfo = _ => new SwapchainInfo(320, 200, format, PresentMode.Fifo, 3, true);
        SwapchainHandle swapchain = rig.NewSwapchain();
        Sprite2D sprite = RendererRig.At(0f, rig.Renderer.WhiteTexture) with { Transform = Matrix3x2.CreateTranslation(10f, 20f) };
        ColorValue clear = new(0.25f, 0.5f, 0.75f, 0.5f);
        DebugLabel label = rig.Device.CreateDebugLabel("World view");

        RecordedFrame drawn = rig.Draw(RendererRig.View(swapchain, rig.NewPacket(sprite)) with
        {
            Camera = new Camera2D { Scaling = scaling, Position = new Vector2(10f, 20f), Zoom = 2f, ReferenceSize = new Vector2(160f, referenceHeight) },
            Viewport = hasViewport ? new Rect2D(0.25f, 0.5f, 0.5f, 0.25f) : default,
            Clear = hasViewport ? null : clear,
            Label = label,
        });

        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        RecordedPass pass = Assert.Single(drawn.Passes);
        Assert.Equal(rig.Backend.LastDevice!.Objects.GetId(rig.Images[0].Image.View), pass.Target.View);
        Assert.Equal(
            (hasViewport ? LoadOp.Load : LoadOp.Clear, StoreOp.Store, hasViewport ? default : clear, label),
            (pass.Target.Load, pass.Target.Store, pass.Target.ClearColor, pass.Label));
        RecordedDraw draw = Assert.Single(pass.Draws);
        (int x, int y, int width, int height) = (rectangle[0], rectangle[1], rectangle[2], rectangle[3]);
        Assert.Equal((new Viewport(x, y, width, height), new ScissorRect(x, y, width, height)), (draw.Viewport, draw.Scissor));
        Assert.Equal((Matrix3x2.Identity, new ColorValue(1, 1, 1, 1)), (draw.Push.Model, draw.Push.Color));
        Matrix3x2 clip = draw.Push.WorldToClip;
        float[] expected = [clipScaleAndMove[0], 0f, 0f, clipScaleAndMove[2], clipScaleAndMove[1], clipScaleAndMove[3]];
        Assert.All(new[] { clip.M11, clip.M12, clip.M21, clip.M22, clip.M31, clip.M32 }, (value, i) => Assert.Equal(expected[i], value, 1e-6f));
        Assert.Equal((new ColorTargetState(format, BlendState.PremultipliedAlpha), filter), (draw.Pipeline, draw.Filter));
        Assert.Equal((1, 0), (rig.Renderer.RecordedViews, rig.Renderer.SkippedViews));
    }

    [Fact]
    public void Batches_BecomeDraws()
    {
        using RendererRig rig = new();
        SwapchainHandle first = rig.NewSwapchain();
        SwapchainHandle second = rig.NewSwapchain(100, 100);
        (TextureViewHandle white, TextureViewHandle other) = (rig.Renderer.WhiteTexture, rig.NewTexture().View);

        // Drawn by their order values: white, white, other, white. The one at x = 200 is outside the second view.
        Sprite2D[] sprites =
        [
            RendererRig.At(200f, white) with { Order = 4, Color = 0xFF0000FF, MaterialData = 7 },
            RendererRig.At(20f, white) with { Order = 2, Uv = new Rect2D(0.25f, 0.5f, 0.5f, 0.25f) },
            RendererRig.At(30f, other) with { Order = 3, Flags = SpriteFlags.FlipX },
            RendererRig.At(10f, white) with { Order = 1 },
        ];
        FramePacket2D packet = rig.NewPacket(sprites);
        for (int frame = 1; frame <= 3; frame++)
        {
            RecordedFrame drawn = rig.Draw(RendererRig.View(first, packet), RendererRig.View(second, packet));

            Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
            Assert.Equal(2, drawn.Passes.Length);
            AssertDraws(drawn.Passes[0], (white, 0, 2, [3, 1]), (other, 2, 1, [2]), (white, 3, 1, [0]));
            AssertDraws(drawn.Passes[1], (white, 0, 2, [3, 1]), (other, 2, 1, [2]));

            // One group for each texture, for both views together. The next frame makes its own.
            Assert.Equal(2 * frame, rig.Recorder.BindGroups.Count);
            Assert.Equal(2, drawn.Passes.SelectMany(pass => pass.Draws).Select(draw => draw.BindGroup).Distinct().Count());
        }

        void AssertDraws(RecordedPass pass, params (TextureViewHandle Texture, int First, int Count, int[] Entries)[] expected)
        {
            Assert.Equal(expected.Select(draw => (draw.Texture, new DrawArguments(6, draw.Count, 0, draw.First))), pass.Draws.Select(draw => (draw.Texture, draw.Arguments)));
            Assert.Equal(
                expected.SelectMany(draw => draw.Entries).Select(entry => SpriteInstance.Create(sprites[entry], 0)),
                pass.Draws.SelectMany(draw => draw.Instances));
        }
    }

    [Fact]
    public void RetainedDraws_AreLeftOut()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        (TextureViewHandle white, TextureViewHandle other) = (rig.Renderer.WhiteTexture, rig.NewTexture().View);
        using RetainedBatch2D batch = new(new RetainedBatch2DOptions { Capacity = 1 }, new HeapAllocator());
        batch.SetInstances([RendererRig.At(0f, white)]);
        Sprite2D[] sprites = [RendererRig.At(10f, white), RendererRig.At(20f, white), RendererRig.At(30f, white)];
        FramePacket2D packet = rig.NewPacket(sprites[0], sprites[1]);
        packet.AddRetained(batch, new RetainedDraw2D { Texture = white, Transform = Matrix3x2.Identity });
        packet.AddRetained(batch, new RetainedDraw2D { Texture = other, Transform = Matrix3x2.Identity });
        packet.Add(sprites[2]);

        RecordedFrame drawn = rig.Draw(RendererRig.View(swapchain, packet));

        // The two runs of sprites the draws stand between, whole and once, and a bind group for their texture only.
        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        RecordedPass pass = Assert.Single(drawn.Passes);
        Assert.Equal([new DrawArguments(6, 2, 0, 0), new DrawArguments(6, 1, 0, 2)], pass.Draws.Select(draw => draw.Arguments));
        Assert.Equal(sprites.Select(sprite => SpriteInstance.Create(sprite, 0)), pass.Draws.SelectMany(draw => draw.Instances));
        Assert.Equal([white], rig.Recorder.BindGroups.Select(group => group.Texture));

        // With nothing but retained draws, the pass is empty.
        packet.Clear();
        packet.AddRetained(batch, new RetainedDraw2D { Texture = other, Transform = Matrix3x2.Identity });
        drawn = rig.Draw(RendererRig.View(swapchain, packet));
        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        Assert.Empty(Assert.Single(drawn.Passes).Draws);
        _ = Assert.Single(rig.Recorder.BindGroups);
    }

    [Fact]
    public void NothingToDraw_StillClears()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        FramePacket2D empty = rig.NewPacket();
        RenderView2D view = RendererRig.View(swapchain, empty);

        // No view at all, then: a clear, neither a clear nor a sprite, and an area that rounds to no pixel.
        Assert.Empty(rig.Draw().Passes);
        RecordedFrame drawn = rig.Draw(
            view with { Clear = new ColorValue(1, 0, 0, 1) }, view, view with { Viewport = new Rect2D(0f, 0f, 0.001f, 1f) });

        Assert.True(drawn.Result.IsSuccess);
        Assert.Equal([LoadOp.Clear, LoadOp.Load], drawn.Passes.Select(pass => pass.Target.Load));
        Assert.All(drawn.Passes, pass => Assert.Empty(pass.Draws));
        Assert.Empty(rig.Recorder.BindGroups);
        Assert.Equal((3, 0), (rig.Renderer.RecordedViews, rig.Renderer.SkippedViews));
    }

    // A letterboxed view of 160 x 100 units on a 320 x 200 target. The drawn rectangle is inside the area by hand: in the
    // right half, 160 pixels wide, the fit is 1, which leaves bars of 50 pixels above and below.
    [Theory]
    [InlineData("whole", true, 0, 0, 320, 200)]
    [InlineData("whole, given", true, 0, 0, 320, 200)]
    [InlineData("right half", true, 160, 50, 160, 100)]
    [InlineData("right half", false, 160, 50, 160, 100)]
    [InlineData("right half, empty", true, 160, 50, 160, 100)]
    public void Clear_WholeOrPart(string area, bool clears, int x, int y, int width, int height)
    {
        using RendererRig rig = new();
        ColorValue clear = new(0.25f, 0.5f, 0.75f, 0.5f);
        bool isPart = area.StartsWith("right", StringComparison.Ordinal);
        bool isEmpty = area.EndsWith("empty", StringComparison.Ordinal);
        SwapchainHandle swapchain = rig.NewSwapchain();
        RenderView2D view = RendererRig.View(swapchain, isEmpty ? rig.NewPacket() : rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture))) with
        {
            Camera = new Camera2D { Scaling = CameraScaling.HdLetterbox, Zoom = 1f, ReferenceSize = new Vector2(160f, 100f) },
            Viewport = area == "whole" ? default : new Rect2D(isPart ? 0.5f : 0f, 0f, isPart ? 0.5f : 1f, 1f),
            Clear = clears ? clear : null,
        };

        RecordedFrame drawn = rig.Draw(view);

        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        RecordedPass pass = Assert.Single(drawn.Passes);
        Assert.Equal(clears && !isPart ? LoadOp.Clear : LoadOp.Load, pass.Target.Load);
        if (clears && !isPart)
        {
            Assert.Equal(clear, pass.Target.ClearColor);
        }

        bool hasQuad = clears && isPart;
        Assert.Equal((hasQuad ? 1 : 0) + (isEmpty ? 0 : 1), pass.Draws.Count);
        if (hasQuad)
        {
            // Opaque, in the clear colour as it is, and over the whole area: its corners are those of the viewport.
            RecordedDraw quad = pass.Draws[0];
            Assert.Equal((new Viewport(160, 0, 160, 200), new ScissorRect(160, 0, 160, 200)), (quad.Viewport, quad.Scissor));
            Assert.Equal((new ColorTargetState(TextureFormat.Bgra8UnormSrgb, null), rig.Renderer.WhiteTexture), (quad.Pipeline, quad.Texture));
            Assert.Equal((clear, 0xFFFFFFFF, 6), (quad.Push.Color, Assert.Single(quad.Instances).Color, quad.Arguments.VertexCount));
            Assert.Equal((new Vector2(-1f, -1f), new Vector2(1f, 1f)), (Corner(quad, 0f), Corner(quad, 1f)));
        }

        if (!isEmpty)
        {
            RecordedDraw sprite = pass.Draws[^1];
            Assert.Equal((new Viewport(x, y, width, height), new ScissorRect(x, y, width, height)), (sprite.Viewport, sprite.Scissor));
            Assert.Equal((new ColorTargetState(TextureFormat.Bgra8UnormSrgb, BlendState.PremultipliedAlpha), new ColorValue(1, 1, 1, 1)), (sprite.Pipeline, sprite.Push.Color));
        }

        static Vector2 Corner(RecordedDraw draw, float at) => Vector2.Transform(
            Vector2.Transform((at * (draw.Instances[0].Row0 + draw.Instances[0].Row1)) + draw.Instances[0].Row2, draw.Push.Model), draw.Push.WorldToClip);
    }

    [Fact]
    public void Views_InOrder()
    {
        using RendererRig rig = new();
        SwapchainHandle[] swapchains = [rig.NewSwapchain(), rig.NewSwapchain()];

        // View i draws one sprite at x = i. Orders 5, -1, 5, 0: the views 1, 3, 0, 2, on the swapchains 1, 1, 0, 0.
        int[] orders = [5, -1, 5, 0];
        RecordedFrame drawn = rig.Draw([.. orders.Select((order, i) =>
            RendererRig.View(swapchains[i % 2], rig.NewPacket(RendererRig.At(i, rig.Renderer.WhiteTexture))) with { Order = order })]);

        Assert.True(drawn.Result.IsSuccess);
        Assert.Equal([1f, 3f, 0f, 2f], drawn.Passes.Select(pass => pass.Draws.Single().Instances.Single().Row2.X));
        ulong[] images = [.. rig.Images.Select(image => rig.Backend.LastDevice!.Objects.GetId(image.Image.View))];
        Assert.Equal([images[1], images[1], images[0], images[0]], drawn.Passes.Select(pass => pass.Target.View));
    }

    [Theory]
    [InlineData(640, 400)]
    [InlineData(40, 30)]
    [InlineData(320, 400)]
    public void ResizedImage_IsReplanned(int width, int height)
    {
        using RendererRig rig = new();
        SwapchainHandle[] swapchains = [rig.NewSwapchain(), rig.NewSwapchain()];
        TextureViewHandle[] textures = [rig.Renderer.WhiteTexture, rig.NewTexture().View, rig.NewTexture().View];
        FramePacket2D packet = rig.NewPacket([.. Enumerable.Range(0, 60).Select(i => RendererRig.At(i * 10f, textures[i / 7 % 3]))]);

        // Four views, the second and the third given on the window that is resized; one of them fits its camera to it.
        RenderView2D first = RendererRig.View(swapchains[0], packet);
        RenderView2D second = RendererRig.View(swapchains[1], packet);
        RenderView2D[] views =
        [
            first with { Order = 3 },
            second,
            second with { Order = 1, Clear = default(ColorValue), Viewport = new Rect2D(0f, 0f, 0.5f, 1f), Camera = new Camera2D { Scaling = CameraScaling.HdLetterbox, Zoom = 1f, ReferenceSize = new Vector2(100f, 100f) } },
            first with { Order = 2, Clear = default(ColorValue) },
        ];
        Assert.True(rig.Draw(views).Result.IsSuccess);
        Assert.Equal(0, rig.Renderer.ReplannedViews);

        rig.Renderer.Prepare(views);
        rig.Resize(swapchains[1], width, height);
        RecordedFrame resized = rig.Record();

        Assert.True(resized.Result.IsSuccess, resized.Result.ToString());
        Assert.Equal((width, height), (rig.Images[1].Image.Width, rig.Images[1].Image.Height));
        Assert.Equal((4, 2), (rig.Renderer.RecordedViews, rig.Renderer.ReplannedViews));

        // Prepare knows the new size now, so this frame has a fresh plan.
        RecordedFrame fresh = rig.Draw(views);
        Assert.Equal((4, 0), (rig.Renderer.RecordedViews, rig.Renderer.ReplannedViews));
        Assert.Equal(fresh.Passes.Select(What), resized.Passes.Select(What));

        // Everything but the ids of the image and of the frame's bind groups.
        static string What(RecordedPass pass) => $"{pass.Target.Load} " + string.Join("; ", pass.Draws.Select(draw =>
            $"{draw.Texture} {draw.Viewport} {draw.Scissor} {draw.Push} {draw.Arguments} {string.Join(" ", draw.Instances)}"));
    }

    [Fact]
    public void ResizedImage_PastTheSpriteLimit_Throws()
    {
        // The first view draws one sprite and the second one more at each 10 units, up to the limit of 33 at 320 pixels.
        using RendererRig rig = new();
        rig.Options = rig.Options with { MaxInstancesPerFrame = 33 };
        SwapchainHandle[] swapchains = [rig.NewSwapchain(), rig.NewSwapchain()];
        RenderView2D one = RendererRig.View(swapchains[0], rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture)));
        RenderView2D many = RendererRig.View(
            swapchains[1], rig.NewPacket([.. Enumerable.Range(0, 60).Select(i => RendererRig.At(i * 10f, rig.Renderer.WhiteTexture))]));
        rig.Renderer.Prepare([one, many]);
        rig.Resize(swapchains[1], 321, 200);

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => rig.Record());

        // The rig has submitted the frame, with the view before it.
        Assert.Contains("Renderer2DOptions.MaxInstancesPerFrame, which is 33", e.Message, StringComparison.Ordinal);
        Assert.Single(Assert.Single(rig.LastPasses()).Draws);
        rig.Resize(swapchains[1], 320, 200);
        rig.Renderer.Prepare([one]);
        Assert.Single(rig.Record().Passes);
        Assert.Equal([1, 32], rig.Draw(one, many).Passes.Select(pass => pass.Draws.Single().Instances.Length));
    }

    [Fact]
    public void MissingImage_SkipsTheView()
    {
        using RendererRig rig = new();
        SwapchainHandle[] swapchains = [rig.NewSwapchain(), rig.NewSwapchain(), rig.NewSwapchain()];
        rig.Renderer.Prepare([.. swapchains.Select((swapchain, i) => RendererRig.View(swapchain, rig.NewPacket(RendererRig.At(i, rig.Renderer.WhiteTexture))))]);
        rig.Swapchains.Remove(swapchains[1]);

        RecordedFrame drawn = rig.Record();

        Assert.True(drawn.Result.IsSuccess);
        Assert.Equal([0f, 2f], drawn.Passes.Select(pass => pass.Draws.Single().Instances.Single().Row2.X));
        Assert.Equal((2, 1), (rig.Renderer.RecordedViews, rig.Renderer.SkippedViews));
    }

    [Theory]
    [InlineData("no Prepare", "there is no plan")]
    [InlineData("twice", "there is no plan")]
    [InlineData("changed packet", "the packet 'World' was changed")]
    [InlineData("disposed packet", "FramePacket2D")]
    public void WrongOrderOfCalls_Throws(string mistake, string message)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        SwapchainHandle other = rig.NewSwapchain();
        FramePacket2D good = rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture));
        FramePacket2D changed = rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture));
        if (mistake != "no Prepare")
        {
            // The view of the changed packet is given first and drawn last.
            rig.Renderer.Prepare([RendererRig.View(other, changed) with { Order = 1 }, RendererRig.View(swapchain, good)]);
        }

        switch (mistake)
        {
            case "twice":
                Assert.Equal(2, rig.Record().Passes.Length);
                break;
            case "changed packet":
                changed.Clear();
                break;
            case "disposed packet":
                changed.Dispose();
                break;
            default:
                break;
        }

        InvalidOperationException e = Assert.ThrowsAny<InvalidOperationException>(() => rig.Record());

        Assert.Equal(mistake == "disposed packet", e is ObjectDisposedException);
        Assert.Contains(message, e.Message, StringComparison.Ordinal);

        // Checked before the first pass.
        Assert.Empty(rig.LastPasses());

        // It took the plan with it, and the next frame draws.
        Assert.Contains("there is no plan", Assert.Throws<InvalidOperationException>(() => rig.Record()).Message, StringComparison.Ordinal);
        Assert.Single(Assert.Single(rig.Draw(RendererRig.View(swapchain, good)).Passes).Draws);
    }

    [Fact]
    public void Prepare_Again_ReplacesThePlan()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        FramePacket2D dropped = rig.NewPacket(RendererRig.At(1f, rig.Renderer.WhiteTexture));
        rig.Renderer.Prepare([RendererRig.View(swapchain, dropped), RendererRig.View(swapchain, dropped)]);

        // The first packet is no longer planned, so changing it is fine. The sort mode is the one of the second call.
        rig.Renderer.SetLayerSort(default, LayerSortMode.YSort);
        FramePacket2D packet = rig.NewPacket(Low(5f), Low(3f), Low(4f));
        rig.Renderer.Prepare([RendererRig.View(swapchain, packet)]);
        dropped.Clear();
        rig.Renderer.SetLayerSort(default, LayerSortMode.Batched);

        RecordedPass pass = Assert.Single(rig.Record().Passes);
        Assert.Equal([3f, 4f, 5f], Assert.Single(pass.Draws).Instances.Select(instance => instance.Row2.Y));

        Sprite2D Low(float y) => RendererRig.At(0f, rig.Renderer.WhiteTexture) with { Transform = Matrix3x2.CreateTranslation(0f, y) };
    }

    [Theory]
    [InlineData("unorm", typeof(InvalidOperationException), "views[1]: sprites can't be drawn into a swapchain of the format Bgra8Unorm. Create it with SwapchainFormat.Srgb.")]
    [InlineData("pixel perfect", typeof(NotSupportedException), "views[1]: the renderer can't draw CameraScaling.PixelPerfect yet.")]
    [InlineData("no target", typeof(ArgumentException), "views[1]: it has no target.")]
    // The targets and modes of all views come before the packet of the first, in the order given.
    [InlineData("several", typeof(NotSupportedException), "views[1]: the renderer can't draw CameraScaling.PixelPerfect yet.")]
    [InlineData("stale target", typeof(StaleHandleException), "Handle(9:9) is stale")]
    [InlineData("too many", typeof(InvalidOperationException), "Renderer2DOptions.MaxViews is 32")]
    [InlineData("too many sprites", typeof(InvalidOperationException), "Renderer2DOptions.MaxInstancesPerFrame, which is 1000")]
    public void Prepare_Refuses(string fault, Type exception, string message)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RenderView2D view = RendererRig.View(swapchain, rig.NewPacket(RendererRig.At(0f, rig.Renderer.WhiteTexture)));
        rig.Renderer.Prepare([view]);
        RenderView2D pixelPerfect = view with { Camera = new Camera2D { Scaling = CameraScaling.PixelPerfect, Zoom = 1f, ReferenceSize = new Vector2(320f, 200f), PixelsPerUnit = 1f } };
        RenderView2D unorm = view with { Target = RenderTarget2D.Swapchain(rig.NewSwapchain(format: SwapchainFormat.Unorm)) };
        RenderView2D[] views = fault switch
        {
            "unorm" => [view, unorm],
            "pixel perfect" => [view, pixelPerfect],
            "no target" => [view, view with { Target = default }],
            "several" => [view with { Packet = null! }, pixelPerfect, unorm],
            "stale target" => [view, view with { Target = RenderTarget2D.Swapchain(Unsafe.BitCast<ulong, SwapchainHandle>(0x9_0000_0009)) }],
            "too many" => [.. Enumerable.Repeat(view, 33)],
            _ => [view, view with { Packet = rig.NewPacket([.. Enumerable.Repeat(view.Packet.Sprites[0], 1_000)]) }],
        };

        Exception e = Assert.ThrowsAny<Exception>(() => rig.Renderer.Prepare(views));

        Assert.Equal(exception, e.GetType());
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => rig.Record());
        Assert.Empty(rig.LastPasses());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Record_LetsGoOfThePackets(bool throws)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();

        WeakReference packet = PrepareAPacket();
        Collect();
        Assert.True(packet.IsAlive);

        RecordAndDispose();
        Collect();
        Assert.False(packet.IsAlive);

        [MethodImpl(MethodImplOptions.NoInlining)]
        WeakReference PrepareAPacket()
        {
            FramePacket2D made = new(new FramePacket2DOptions { Allocator = rig.RendererMemory });
            rig.Renderer.Prepare([RendererRig.View(swapchain, made)]);
            return new WeakReference(made);
        }

        // Holds the packet until it is disposed. The renderer does so only until Record, and a collection after that, which any
        // other test can cause, would take the packet and leak its memory.
        [MethodImpl(MethodImplOptions.NoInlining)]
        void RecordAndDispose()
        {
            var held = (FramePacket2D)packet.Target!;
            if (throws)
            {
                held.Dispose();
                Assert.Throws<ObjectDisposedException>(() => rig.Record());
            }
            else
            {
                Assert.True(rig.Record().Result.IsSuccess);
                held.Dispose();
            }
        }

        static void Collect()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    [Fact]
    public void SteadyFrames_DoNotAllocate()
    {
        using RendererRig rig = new();
        rig.Options = rig.Options with { MaxInstancesPerFrame = 10_000 };
        Renderer2D renderer = rig.Renderer;
        SwapchainHandle swapchain = rig.NewSwapchain();
        TextureViewHandle[] textures = [renderer.WhiteTexture, rig.NewTexture().View];

        // 5,000 sprites in each of two views, in 50 batches; the second needs a quad to clear its half. The packet is filled
        // again each frame.
        Sprite2D[] sprites = [.. Enumerable.Range(0, 5_000).Select(i => RendererRig.At(i % 300, textures[i / 100 % 2]) with { Order = (short)(i / 100) })];
        FramePacket2D packet = rig.NewPacket(sprites);
        RenderView2D view = RendererRig.View(swapchain, packet);
        RenderView2D[] views = [view with { Clear = new ColorValue(0, 0, 0, 1) }, view with { Clear = default(ColorValue), Viewport = new Rect2D(0f, 0f, 1f, 0.5f) }];
        (rig.Script.RecordCalls, rig.Script.RecordPlans) = (false, false);

        // One frame for each of the device's frame slots.
        _ = Frames(new GraphicsDeviceOptions { Logger = rig.Options.Logger }.FramesInFlight);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        int drawn = Frames(1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(2_000, drawn);
        (rig.Script.RecordCalls, rig.Script.RecordPlans) = (true, true);
        RecordedPass[] passes = rig.Draw(views).Passes;
        Assert.Equal([(50, 5_000), (51, 5_001)], passes.Select(pass => (pass.Draws.Count, pass.Draws.Sum(draw => draw.Arguments.InstanceCount))));

        [MethodImpl(MethodImplOptions.NoInlining)]
        int Frames(int count)
        {
            int recorded = 0;
            for (int frame = 0; frame < count; frame++)
            {
                packet.Clear();
                sprites.CopyTo(packet.Append(sprites.Length));
                renderer.Prepare(views);
                _ = rig.Device.BeginFrame(out CommandList commands);
                _ = commands.AcquireSwapchainImage(swapchain, out SwapchainImage image);
                SwapchainFrame2D target = new(swapchain, image);
                Result result = renderer.Record(commands, new ReadOnlySpan<SwapchainFrame2D>(in target));
                _ = rig.Device.SubmitFrame(commands);
                recorded += result.IsSuccess ? renderer.RecordedViews : 0;
            }

            return recorded;
        }
    }
}
