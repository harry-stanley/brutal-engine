using System;
using System.Linq;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Gpu;

/// <summary>
/// Views prepared and recorded on a real device, and every pixel compared with one worked out by hand. A row draws into a
/// texture of its own, which it gives to <see cref="Renderer2D.Record"/> as a swapchain's image.
/// </summary>
[Trait("Category", "Gpu")]
[Collection(nameof(DriverResidency))]
public sealed class RecordGpuTests(ITestOutputHelper output)
{
    // An opaque 2 x 2 texture, by its texels from the left top: red-ish, green-ish, then below blue-ish and yellow-ish.
    private static readonly byte[] _red = [200, 40, 80, 255];
    private static readonly byte[] _green = [40, 180, 100, 255];
    private static readonly byte[] _blue = [70, 90, 220, 255];
    private static readonly byte[] _yellow = [240, 230, 30, 255];

    // Of a fake device: the real one has no window. PrepareSized doesn't look it up.
    private SwapchainHandle _swapchain;

    [Theory]
    [InlineData(TextureFormat.Rgba8UnormSrgb)]
    [InlineData(TextureFormat.Bgra8UnormSrgb)]
    public void Views_ReadBack(TextureFormat format) => OnDevice((device, renderer) =>
    {
        TextureHandle texture = GpuRig.NewTexture(device, 2, [.. _red, .. _green, .. _blue, .. _yellow]);
        TextureViewHandle texels = device.GetDefaultView(texture);
        TextureViewHandle white = renderer.WhiteTexture;

        // The left half: (x, y) is the pixel ((x - 10) * 2, (y - 20) * 2). The last sprite reaches 12 pixels into the right half.
        using FramePacket2D left = Packet(
            At(16, 26, texels), At(16, 36, texels) with { Flags = SpriteFlags.FlipX }, At(16, 46, texels) with { Flags = SpriteFlags.FlipY }, At(28, 26, white, 0xC86432FF));
        RenderView2D leftView = View(left, new Rect2D(0f, 0f, 0.5f, 1f)) with
        {
            Camera = Camera2D.Default with { Position = new Vector2(10f, 20f), Zoom = 2f },
            Clear = new ColorValue(0.25f, 0.5f, 0.125f, 0.25f),
        };

        // The right top quarter, 2 pixels a unit around (100, 50) in its middle (48, 16), and turned a quarter clockwise. So the
        // world turns the other way: (x, y) is the pixel (48 + (y - 50) * 2, 16 - (x - 100) * 2).
        using FramePacket2D top = Packet(At(102, 50, texels));
        RenderView2D topView = View(top, new Rect2D(0.5f, 0f, 0.5f, 0.5f)) with
        {
            Camera = new Camera2D { Scaling = CameraScaling.HdExpand, Position = new Vector2(100f, 50f), Rotation = MathF.PI / 2, Zoom = 1f, ReferenceSize = new Vector2(16f, 16f) },
            Clear = new ColorValue(0f, 0.25f, 1f, 1f),
        };

        // The right bottom quarter: 32 x 16 units at one pixel each, with bars of 8 pixels above and below, around (48, 48). The
        // sprite's upper half is in the upper bar.
        using FramePacket2D bottom = Packet(At(0, -8, texels));
        RenderView2D bottomView = View(bottom, new Rect2D(0.5f, 0.5f, 0.5f, 0.5f)) with
        {
            Camera = new Camera2D { Scaling = CameraScaling.HdLetterbox, Zoom = 1f, ReferenceSize = new Vector2(32f, 16f) },
            Clear = new ColorValue(0.125f, 0f, 0.5f, 0.5f),
        };

        // On top of the left half, from (0, 32), without a clear. Given first, drawn last.
        using FramePacket2D overlay = Packet(At(8, 24, white, 0x3250C8FF));
        RenderView2D overlayView = View(overlay, new Rect2D(0f, 0.5f, 0.25f, 0.5f)) with { Order = 1 };

        // Below them all, so that a clear of a part has something to replace.
        using FramePacket2D empty = Packet();
        RenderView2D whole = View(empty, default) with { Order = -1, Clear = new ColorValue(1f, 1f, 1f, 1f) };

        byte[] pixels = Draw(device, renderer, format, overlayView, leftView, topView, bottomView, whole);

        device.Destroy(texture);
        GpuRig.AssertPixels(ExpectedViews, pixels);
    });

    [Theory]
    [InlineData(TextureFormat.Rgba8UnormSrgb)]
    [InlineData(TextureFormat.Bgra8UnormSrgb)]
    public void Blending_ReadBack(TextureFormat format) => OnDevice((device, renderer) =>
    {
        const uint Red = 0xFF000080;
        const uint Green = 0x00FF0080;
        const uint Blue = 0x0000FF80;
        renderer.SetLayerSort(new RenderLayer(6), LayerSortMode.YSort);

        // Three times three sprites over the same 16 x 16 pixels, submitted in another order than they are drawn in.
        using FramePacket2D packet = Packet(
            // By layer, the first drawn first: green, blue, red.
            Tinted(8, 8, Red) with { Layer = new RenderLayer(2) },
            Tinted(8, 8, Green),
            Tinted(8, 8, Blue) with { Layer = new RenderLayer(1) },
            // By order in one layer: blue, red, green.
            Tinted(40, 8, Red) with { Layer = new RenderLayer(5) },
            Tinted(40, 8, Green) with { Layer = new RenderLayer(5), Order = 5 },
            Tinted(40, 8, Blue) with { Layer = new RenderLayer(5), Order = -5 },
            // By the y of their pivots, 10, 20 and 30, in a layer that sorts by it: red, green, blue.
            Tinted(8, 40, Blue, 30) with { Layer = new RenderLayer(6) },
            Tinted(8, 40, Green, 20) with { Layer = new RenderLayer(6) },
            Tinted(8, 40, Red, 10) with { Layer = new RenderLayer(6) });

        byte[] pixels = Draw(device, renderer, format, View(packet, default) with { Clear = new ColorValue(0f, 0f, 0f, 1f) });

        GpuRig.AssertPixels(ExpectedBlending, pixels);

        // A pivot at (0, pivotY), and the quad where the pixels are.
        Sprite2D Tinted(int x, int y, uint color, float pivotY = 0f) => At(0f, pivotY, renderer.WhiteTexture, color) with { Quad = new Rect2D(x, y - pivotY, 16f, 16f) };
    });

    // An opaque texel or colour comes back as the bytes it went in as. The clear colours are linear, encoded by the sRGB
    // transfer function (IEC 61966-2-1) times 255: 0.125 is 99.1, 0.25 is 137.0 and 0.5 is 187.5; alpha isn't encoded.
    private static byte[] ExpectedViews(int x, int y) => (x, y) switch
    {
        // The overlay, over the lower left texel of the third sprite.
        ( >= 4 and < 12, >= 52 and < 60) => [50, 80, 200, 255],

        // The left half. The first sprite as it is, (4..20, 4..20).
        ( >= 4 and < 12, >= 4 and < 12) => _red,
        ( >= 12 and < 20, >= 4 and < 12) => _green,
        ( >= 4 and < 12, >= 12 and < 20) => _blue,
        ( >= 12 and < 20, >= 12 and < 20) => _yellow,

        // The second, (4..20, 24..40), with left and right swapped.
        ( >= 4 and < 12, >= 24 and < 32) => _green,
        ( >= 12 and < 20, >= 24 and < 32) => _red,
        ( >= 4 and < 12, >= 32 and < 40) => _yellow,
        ( >= 12 and < 20, >= 32 and < 40) => _blue,

        // The third, (4..20, 44..60), with top and bottom swapped.
        ( >= 4 and < 12, >= 44 and < 52) => _blue,
        ( >= 12 and < 20, >= 44 and < 52) => _yellow,
        ( >= 12 and < 20, >= 52 and < 60) => _green,

        // The fourth, (28..44, 4..20), up to the end of its view at 32.
        ( >= 28 and < 32, >= 4 and < 20) => [200, 100, 50, 255],
        ( < 32, _) => [137, 188, 99, 64],

        // The right top quarter: x from 98 to 106 is y from 20 up to 4, and y from 46 to 54 is x from 40 to 56.
        ( >= 40 and < 48, >= 4 and < 12) => _green,
        ( >= 48 and < 56, >= 4 and < 12) => _yellow,
        ( >= 40 and < 48, >= 12 and < 20) => _red,
        ( >= 48 and < 56, >= 12 and < 20) => _blue,
        (_, < 32) => [0, 137, 255, 255],

        // The right bottom quarter: the sprite is (44..52, 36..44), of which the drawn rectangle shows y from 40.
        ( >= 44 and < 48, >= 40 and < 44) => _blue,
        ( >= 48 and < 52, >= 40 and < 44) => _yellow,
        _ => [99, 0, 188, 128],
    };

    // Each colour has one channel, and alpha a = 128 / 255 = 0.50196. Over black, in linear light, the last one drawn leaves a
    // in its channel, the one before a (1 - a) = 0.25000 and the first a (1 - a)^2 = 0.12451: encoded 187.8, 137.0 and 98.9. So
    // a channel shows its sprite's place in the order. The alpha stays 1.
    private static byte[] ExpectedBlending(int x, int y) => (x, y) switch
    {
        ( >= 8 and < 24, >= 8 and < 24) => [188, 99, 137, 255],
        ( >= 40 and < 56, >= 8 and < 24) => [137, 188, 99, 255],
        ( >= 8 and < 24, >= 40 and < 56) => [99, 137, 188, 255],
        _ => [0, 0, 0, 255],
    };

    private byte[] Draw(GraphicsDevice device, Renderer2D renderer, TextureFormat format, params RenderView2D[] views) =>
        GpuRig.ReadBack(device, format, (commands, image) =>
        {
            renderer.PrepareSized(views, [.. views.Select(_ => new TargetSize(image.Width, image.Height))]);
            Result result = renderer.Record(commands, [new SwapchainFrame2D(_swapchain, image)]);
            Assert.True(result.IsSuccess, result.ToString());
            Assert.Equal((views.Length, 0), (renderer.RecordedViews, renderer.ReplannedViews));
        });

    private RenderView2D View(FramePacket2D packet, Rect2D viewport) =>
        new() { Camera = Camera2D.Default, Target = RenderTarget2D.Swapchain(_swapchain), Packet = packet, Viewport = viewport };

    // 8 x 8 units around (x, y), with the whole texture.
    private static Sprite2D At(float x, float y, TextureViewHandle texture, uint color = 0xFFFFFFFF) => new()
    {
        Transform = Matrix3x2.CreateTranslation(x, y),
        Quad = new Rect2D(-4f, -4f, 8f, 8f),
        Uv = new Rect2D(0f, 0f, 1f, 1f),
        Texture = texture,
        Color = color,
    };

    private static FramePacket2D Packet(params ReadOnlySpan<Sprite2D> sprites)
    {
        FramePacket2D packet = new(new FramePacket2DOptions());
        sprites.CopyTo(packet.Append(sprites.Length));
        return packet;
    }

    // Runs a row's body with a renderer on a device of its own.
    private void OnDevice(Action<GraphicsDevice, Renderer2D> row) => GpuRig.OnDevice(output, (device, logger) =>
    {
        using RendererRig windows = new();
        _swapchain = windows.NewSwapchain();
        using Renderer2D renderer = Renderer2D.Create(new Renderer2DOptions { Device = device, Logger = logger, MaxInstancesPerFrame = 100 }).Value;
        row(device, renderer);
    });
}
