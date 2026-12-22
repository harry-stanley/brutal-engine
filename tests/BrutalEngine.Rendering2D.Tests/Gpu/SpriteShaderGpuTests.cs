using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Internal.Rendering;
using BrutalEngine.Rendering2D.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Gpu;

/// <summary>
/// The sprite shader and its pipelines on a real device: validation on, no window, a 64 x 64 target read back. Each row
/// has a device of its own and records its own pass with the objects' handles.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class SpriteShaderGpuTests(ITestOutputHelper output)
{
    private const int Size = 64;
    private const int Pitch = Size * 4;

    // World units are pixels, y down: (0, 0) is the target's top left and (64, 64) its bottom right.
    private static readonly SpritePushData _pixels = new(
        new Matrix3x2(2f / Size, 0, 0, -2f / Size, -1, 1), Matrix3x2.Identity, new ColorValue(1, 1, 1, 1));

    // The clear colour of Instances_ReadBack, linear.
    private static readonly ColorValue _clear = new(0.25f, 0.5f, 0.125f, 0.25f);

    // A 4 x 4 sprite texture (sRGB, premultiplied). The four texels in the middle are a region, all different; texel
    // (0, 0) is white; the others are no part of any sprite.
    private static readonly byte[] _texels =
    [
        255, 255, 255, 255, .. Outside, .. Outside, .. Outside,
        .. Outside, 200, 40, 80, 255, 40, 180, 100, 255, .. Outside,
        .. Outside, 70, 90, 220, 255, 100, 60, 20, 204, .. Outside,
        .. Outside, .. Outside, .. Outside, .. Outside,
    ];

    private static ReadOnlySpan<byte> Outside => [1, 2, 3, 255];

    [Theory]
    [InlineData(TextureFormat.Rgba8UnormSrgb)]
    [InlineData(TextureFormat.Bgra8UnormSrgb)]
    public void Instances_ReadBack(TextureFormat format) => OnDevice((device, objects) =>
    {
        // The draw's matrix takes (x, y) to the pixel (y + 4, 2x + 2), so a sprite's x runs down the image. MaterialData
        // is set, and must change nothing.
        SpritePushData push = _pixels with { Model = new Matrix3x2(0, 2, 1, 0, 4, 2) };
        SpriteInstance[] instances =
        [
            // The region's four texels, with U from right to left: x 2 to 10 and y 4 to 20, the pixels (8..24, 6..22).
            new(new Vector2(8, 0), new Vector2(0, 16), new Vector2(2, 4), new Vector4(0.75f, 0.25f, 0.25f, 0.75f), 0xFFFFFFFF, 7),

            // The white texel, a quarter turn, stretched 6:1: x 2 to 6 and y 28 to 52, the pixels (32..56, 6..14).
            new(new Vector2(0, 24), new Vector2(4, 0), new Vector2(2, 28), new Vector4(0, 0, 0.25f, 0.25f), 0xC86432FF, 7),

            // The white texel, half transparent: x 14 to 22 and y 32 to 48, the pixels (36..52, 30..46).
            new(new Vector2(8, 0), new Vector2(0, 16), new Vector2(14, 32), new Vector4(0, 0, 0.25f, 0.25f), 0xFF804080, 7),

            // The translucent texel (100, 60, 20, 204) in the same colour: x 14 to 22 and y 4 to 20, the pixels (8..24, 30..46).
            new(new Vector2(8, 0), new Vector2(0, 16), new Vector2(14, 4), new Vector4(0.5f, 0.5f, 0.75f, 0.75f), 0xFF804080, 7),
        ];
        TextureHandle texture = device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8UnormSrgb, Width = 4, Height = 4, Usage = TextureUsage.Sampled | TextureUsage.CopyDestination }).Value;
        Assert.True(device.WriteTexture(new TextureWrite { Target = new TextureLocation(texture), Region = new TextureRegion(0, 0, 4, 4) }, _texels).IsSuccess);

        byte[] pixels = Render(device, objects, format, _clear, new Draw(objects.GetPipeline(format, opaque: false), device.GetDefaultView(texture), push, instances));

        device.Destroy(texture);
        List<string> wrong = [];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                byte[] expected = ExpectedInstances(x, y);
                byte[] actual = pixels[((y * Pitch) + (x * 4))..][..4];

                // Within 1: Vulkan allows the sRGB transfer functions and the conversion to 8 bits an error below one step.
                if (expected.Zip(actual).Any(channel => Math.Abs(channel.First - channel.Second) > 1))
                {
                    wrong.Add($"({x}, {y}) is ({string.Join(", ", actual)}), expected ({string.Join(", ", expected)})");
                }
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} pixels are wrong: {string.Join("; ", wrong.Take(8))}");
    });

    // Exactly equal, with one exception. A red of 0.5 encodes to 187.516, so close to the rounding step that lavapipe
    // clears to 188 but stores 187 for any shader that writes 0.5, a constant included; Vulkan allows both. On a CPU
    // adapter that colour may be off by 1. A red of 0.3 encodes to 148.88, and must be equal everywhere.
    [Theory]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 0.5f, 1)]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 0.3f, 0)]
    [InlineData(TextureFormat.Bgra8UnormSrgb, 0.5f, 1)]
    [InlineData(TextureFormat.Bgra8UnormSrgb, 0.3f, 0)]
    public void Multiplier_EqualsAClear(TextureFormat format, float red, int cpuTolerance) => OnDevice((device, objects) =>
    {
        ColorValue color = new(red, 0.25f, 0.125f, 0.5f);
        SpriteInstance everything = new(new Vector2(Size, 0), new Vector2(0, Size), Vector2.Zero, new Vector4(0, 0, 1, 1), 0xFFFFFFFF, 0);
        Draw draw = new(objects.GetPipeline(format, opaque: true), objects.WhiteTexture, _pixels with { Color = color }, [everything]);

        byte[] drawn = Render(device, objects, format, new ColorValue(1, 0, 1, 1), draw);
        byte[] cleared = Render(device, objects, format, color, draw: null);

        int tolerance = device.Adapter.Type == AdapterType.Cpu ? cpuTolerance : 0;
        int worst = drawn.Zip(cleared).Max(channel => Math.Abs(channel.First - channel.Second));
        Assert.True(worst <= tolerance, $"The draw is off by {worst}: ({string.Join(", ", drawn[..4])}), cleared ({string.Join(", ", cleared[..4])}).");
    });

    // Each pixel of Instances_ReadBack, R, G, B, A. Encoding is the sRGB transfer function (IEC 61966-2-1) times 255;
    // alpha is stored as it is. An opaque texel or colour comes back as the bytes it went in as.
    private static byte[] ExpectedInstances(int x, int y) => (x, y) switch
    {
        // The region: x across the image is V, top to bottom in the texture, and y down the image is U, right to left.
        ( >= 8 and < 16, >= 6 and < 14) => [40, 180, 100, 255],
        ( >= 8 and < 16, >= 14 and < 22) => [200, 40, 80, 255],

        // Texel (100, 60, 20, 204): linear (0.12744, 0.04519, 0.00700), alpha 0.8, over 0.2 of the clear colour (0.05,
        // 0.1, 0.025, 0.05): (0.17744, 0.14519, 0.03200) encodes to (116.9, 106.4, 50.1), and alpha is 0.85, 216.75.
        ( >= 16 and < 24, >= 6 and < 14) => [117, 106, 50, 217],
        ( >= 16 and < 24, >= 14 and < 22) => [70, 90, 220, 255],

        // 0xC86432FF, opaque.
        ( >= 32 and < 56, >= 6 and < 14) => [200, 100, 50, 255],

        // 0xFF804080: decoded (1, 0.21586, 0.05127), times its alpha 128 / 255 = 0.50196: (0.50196, 0.10835, 0.02574).
        // Over 0.49804 of the clear colour (0.12451, 0.24902, 0.06225, 0.12451): (0.62647, 0.35737, 0.08799) encodes to
        // (207.4, 161.2, 83.7), and alpha is 0.62647, 159.75.
        ( >= 36 and < 52, >= 30 and < 46) => [207, 161, 84, 160],

        // That texel times that colour, channel by channel: (0.12744, 0.04519, 0.00700) times (0.50196, 0.10835, 0.02574)
        // is (0.06397, 0.00490, 0.00018), and alpha is 0.8 times 0.50196 = 0.40157. Over 0.59843 of the clear colour
        // (0.14961, 0.29922, 0.07480, 0.14961): (0.21358, 0.30411, 0.07498) encodes to (127.4, 149.8, 77.4), and alpha is
        // 0.55118, 140.55.
        ( >= 8 and < 24, >= 30 and < 46) => [127, 150, 77, 141],

        // The clear colour (0.25, 0.5, 0.125) encodes to (137.0, 187.5, 99.1), and alpha 0.25 is 63.75.
        _ => [137, 188, 99, 64],
    };

    // Clears a new target, draws into it if asked, and returns its pixels, 4 bytes each: R, G, B, A in either format.
    private static byte[] Render(GraphicsDevice device, SpriteGpuObjects objects, TextureFormat format, ColorValue clear, Draw? draw)
    {
        TextureHandle target = device.CreateTexture(new TextureDescription { Format = format, Width = Size, Height = Size, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource }).Value;
        BufferHandle readback = device.CreateBuffer(new BufferDescription { Size = Pitch * Size, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback }).Value;
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        ColorAttachment attachment = new(device.GetDefaultView(target), LoadOp.Clear, StoreOp.Store, clear);
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new ReadOnlySpan<ColorAttachment>(in attachment) });
        if (draw is not null)
        {
            Record(device, objects, commands, pass, draw);
        }

        pass.End();
        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(target), Region = new TextureRegion(0, 0, Size, Size), Buffer = readback, BytesPerRow = Pitch });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.True(device.WaitIdle().IsSuccess);
        byte[] pixels = new byte[Pitch * Size];
        Assert.True(device.TryReadBuffer(readback, 0, pixels));
        device.Destroy(readback);
        device.Destroy(target);
        if (format == TextureFormat.Bgra8UnormSrgb)
        {
            for (int i = 0; i < pixels.Length; i += 4)
            {
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            }
        }

        return pixels;
    }

    private static void Record(GraphicsDevice device, SpriteGpuObjects objects, CommandList commands, RenderPassEncoder pass, Draw draw)
    {
        BindGroupHandle group = device.CreateBindGroup(new BindGroupDescription
        {
            Layout = objects.BindGroupLayout,
            Entries = [BindGroupEntry.FromTexture(0, draw.Texture), BindGroupEntry.FromSampler(1, objects.NearestSampler)],
            Lifetime = BindGroupLifetime.Frame,
        }).Value;
        Assert.True(commands.AllocateTransient(draw.Instances.Length * SpriteInstance.Size, TransientUsage.Vertex, out TransientAllocation memory).IsSuccess);
        MemoryMarshal.AsBytes(draw.Instances.AsSpan()).CopyTo(memory.Data);
        pass.SetPipeline(draw.Pipeline);
        pass.SetBindGroup(0, group);
        pass.PushConstants(draw.Push);
        pass.SetVertexBuffer(0, memory.Buffer, memory.Offset);
        pass.Draw(new DrawArguments(6, draw.Instances.Length));
    }

    // Runs a row's body with a validated device and the renderer's objects on it, both disposed whatever fails, and then
    // checks that nothing leaked and that neither the device nor the validation layer had anything to say.
    private void OnDevice(Action<GraphicsDevice, SpriteGpuObjects> row)
    {
        List<(LogLevel Level, string Category, string Message)> log = [];
        using (Logger logger = new(new LoggerOptions { Sinks = [new RendererRig.ListSink(log)], MinimumLevel = LogLevel.Trace }))
        {
            VulkanBackend backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger }).Value;
            using GraphicsDevice device = GraphicsDevice.Create(backend, new GraphicsDeviceOptions { Logger = logger, Validation = true, ApplicationName = nameof(SpriteShaderGpuTests) }).Value;
            output.WriteLine($"Adapter: {device.Adapter.Name}");
            using (SpriteGpuObjects objects = SpriteGpuObjects.Create(device).Value)
            {
                row(device, objects);
            }

            GraphicsStatistics statistics = device.Statistics;
            Assert.True(statistics.ValidationErrors == 0 && statistics.ValidationWarnings == 0, $"{statistics}{Environment.NewLine}{string.Join(Environment.NewLine, log)}");
            device.ThrowIfLeaks();
        }

        Assert.DoesNotContain(log, entry => entry.Level >= LogLevel.Warning);
    }

    // One draw of sprite instances: 6 vertices each, sampled with the nearest sampler.
    private sealed record Draw(GraphicsPipelineHandle Pipeline, TextureViewHandle Texture, SpritePushData Push, SpriteInstance[] Instances);
}
