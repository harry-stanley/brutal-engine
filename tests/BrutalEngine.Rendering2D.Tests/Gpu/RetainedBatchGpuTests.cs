using System;
using System.Linq;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Gpu;

/// <summary>Retained batches uploaded and drawn on a real device, beside the same sprites from a packet.</summary>
[Trait("Category", "Gpu")]
[Collection(nameof(DriverResidency))]
public sealed class RetainedBatchGpuTests(ITestOutputHelper output)
{
    // A quarter turn clockwise at twice the size, with the batch's origin at (48, 20): (x, y) goes to (48 - 2y, 20 + 2x).
    private static readonly Matrix3x2 _turned = new(0f, 2f, -2f, 0f, 48f, 20f);

    private static readonly byte[] _black = [0, 0, 0, 255];

    // Four quads of 8 x 8, a block from the batch's origin: red, green to its right, blue below, and white with half its alpha.
    [Theory]
    [InlineData("as it is")]
    [InlineData("moved")]
    [InlineData("coloured")]
    [InlineData("edited")]
    public void Batch_MatchesSprites(string how) => GpuRig.OnDevice(output, (device, logger) =>
    {
        // Of a fake device: the real one has no window. PrepareSized doesn't look it up.
        using RendererRig windows = new();
        SwapchainHandle swapchain = windows.NewSwapchain();
        using Renderer2D renderer = Renderer2D.Create(new Renderer2DOptions { Device = device, Logger = logger, MaxInstancesPerFrame = 100 }).Value;
        Sprite2D[] quads = [At(0f, 0f, 0xFF0000FF), At(8f, 0f, 0x00FF00FF), At(0f, 8f, 0x0000FFFF), At(8f, 8f, 0xFFFFFF80)];
        RetainedDraw2D draw = new()
        {
            Texture = renderer.WhiteTexture,
            Transform = how == "moved" ? _turned : Matrix3x2.Identity,
            Color = how == "coloured" ? 0x80C86480u : 0u,
        };
        using RetainedBatch2D batch = renderer.CreateRetainedBatch(new RetainedBatch2DOptions { Capacity = 6, DebugName = "Quads" }).Value;
        batch.SetInstances(quads);
        using FramePacket2D retained = new(new FramePacket2DOptions());
        retained.AddRetained(batch, draw);

        byte[] drawn = Draw(retained);
        if (how == "edited")
        {
            GpuRig.AssertPixels(Expected, drawn);
            quads[1] = At(24f, 0f, 0x00FF00FF);
            batch.SetInstance(1, quads[1]);
            drawn = Draw(retained);
        }

        // The same as sprites. Every quad has a channel at 0 or 255, so the product of the colours is as exact as 8 bits allow.
        using FramePacket2D sprites = new(new FramePacket2DOptions());
        uint[] colors = how == "coloured" ? [0x80000080, 0x00C80080, 0x00006480, 0x80C86440] : [.. quads.Select(quad => quad.Color)];
        Sprite2D[] same = [.. quads.Select((quad, i) => quad with { Transform = quad.Transform * draw.Transform, Texture = draw.Texture, Color = colors[i] })];
        same.AsSpan().CopyTo(sprites.Append(4));
        byte[] fromPacket = Draw(sprites);

        GpuRig.AssertPixels((x, y) => Expected(x, y, how), drawn);
        GpuRig.AssertPixels((x, y) => fromPacket[(((y * GpuRig.Size) + x) * 4)..][..4], drawn);

        byte[] Draw(FramePacket2D packet) => GpuRig.ReadBack(device, TextureFormat.Bgra8UnormSrgb, (commands, image) =>
        {
            RenderView2D view = new() { Camera = Camera2D.Default, Target = RenderTarget2D.Swapchain(swapchain), Packet = packet, Clear = new ColorValue(0f, 0f, 0f, 1f) };
            renderer.PrepareSized([view], [new TargetSize(image.Width, image.Height)]);
            Result result = renderer.Record(commands, [new SwapchainFrame2D(swapchain, image)]);
            Assert.True(result.IsSuccess, result.ToString());
        });
    });

    private static byte[] Expected(int x, int y) => Expected(x, y, "as it is");

    // Worked out by hand. Alpha a = 128 / 255 over black, in linear light: white is encoded as 187.8, the channels 128, 200 and
    // 100 of the draw's colour as 92.5, 146.6 and 71.5, and with a squared for the last quad as 65.9, 106.5 and 50.2.
    private static byte[] Expected(int x, int y, string how) => (how, x, y) switch
    {
        ("moved", >= 32 and < 48, >= 20 and < 36) => [255, 0, 0, 255],
        ("moved", >= 32 and < 48, >= 36 and < 52) => [0, 255, 0, 255],
        ("moved", >= 16 and < 32, >= 20 and < 36) => [0, 0, 255, 255],
        ("moved", >= 16 and < 32, >= 36 and < 52) => [188, 188, 188, 255],
        ("moved", _, _) => _black,
        ("coloured", < 8, < 8) => [93, 0, 0, 255],
        ("coloured", < 16, < 8) => [0, 147, 0, 255],
        ("coloured", < 8, < 16) => [0, 0, 72, 255],
        ("coloured", < 16, < 16) => [66, 106, 50, 255],
        ("edited", >= 24 and < 32, < 8) => [0, 255, 0, 255],
        ("edited", >= 8, < 8) => _black,
        (_, < 8, < 8) => [255, 0, 0, 255],
        (_, < 16, < 8) => [0, 255, 0, 255],
        (_, < 8, < 16) => [0, 0, 255, 255],
        (_, < 16, < 16) => [188, 188, 188, 255],
        _ => _black,
    };

    private static Sprite2D At(float x, float y, uint color) => new()
    {
        Transform = Matrix3x2.CreateTranslation(x, y),
        Quad = new Rect2D(0f, 0f, 8f, 8f),
        Uv = new Rect2D(0f, 0f, 1f, 1f),
        Color = color,
    };
}
