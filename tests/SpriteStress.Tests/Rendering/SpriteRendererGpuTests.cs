using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Runtime;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;
using SpriteStress.Components;
using SpriteStress.Rendering;
using Xunit;

namespace SpriteStress.Tests.Rendering;

/// <summary>
/// The sprite renderer on a real device: validation on, offscreen (no window, so no surface), drawn into a 64x64 target
/// of each swapchain format and read back. One device for the class: the device belongs to the thread that made it, so
/// the class's one row draws every format on it.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class SpriteRendererGpuTests(ITestOutputHelper output)
{
    private const int Size = 64;
    private const int Pitch = 256;

    // Four sprites at known positions: two stretched 2:1 (16x8 and 8x16 view units), so a world matrix read with its rows
    // swapped covers other pixels; two at unit scale. Every channel of every tint differs.
    private static readonly (Matrix3x2 World, uint Rgba)[] _sprites =
    [
        (new Matrix3x2(2f, 0f, 0f, 1f, 16f, 16f), 0xC86432FF),
        (new Matrix3x2(1f, 0f, 0f, 2f, 48f, 16f), 0x3296C8FF),
        (Matrix3x2.CreateTranslation(16f, 48f), 0x20E040FF),
        (Matrix3x2.CreateTranslation(48f, 48f), 0xF0B010FF),
    ];

    [Fact]
    public void FourSprites_ReadBack()
    {
        List<(LogLevel Level, string Message)> log = [];
        using Logger logger = new(new LoggerOptions { Sinks = [new SpriteRig.ListSink(log)], MinimumLevel = LogLevel.Trace });
        TrackingAllocator memory = new(new HeapAllocator(), nameof(SpriteRendererGpuTests));
        Result<VulkanBackend> backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger });
        Assert.True(backend.IsSuccess, backend.ToString());
        Result<GraphicsDevice> created = GraphicsDevice.Create(backend.Value, new GraphicsDeviceOptions { Logger = logger, Allocator = memory, Validation = true, ApplicationName = "SpriteStress.Tests" });
        Assert.True(created.IsSuccess, created.ToString());
        GraphicsDevice device = created.Value;

        // Disposed whatever happens: a failed assertion must not leave a live VkDevice, which on NVIDIA Linux can crash
        // the test host at exit and hide the failure.
        try
        {
            output.WriteLine($"Adapter: {device.Adapter.Name}");
            using (EcsWorld world = new(new WorldOptions { Allocator = memory }))
            {
                foreach ((Matrix3x2 matrix, uint rgba) in _sprites)
                {
                    _ = world.Spawn(new WorldTransform2D { Matrix = matrix }, new SpriteTint { Rgba = rgba });
                }

                SpriteRenderer renderer = new(_sprites.Length);
                try
                {
                    Assert.True(renderer.Initialize(device, world, memory, new SceneBounds(Size, Size), logger.CreateCategory(SpriteRenderer.ModuleName)).IsSuccess);
                    foreach (TextureFormat format in (TextureFormat[])[TextureFormat.Rgba8Unorm, TextureFormat.Rgba8UnormSrgb, TextureFormat.Bgra8Unorm, TextureFormat.Bgra8UnormSrgb])
                    {
                        AssertSprites(format, Render(device, renderer, format));
                    }
                }
                finally
                {
                    renderer.Release();
                }
            }

            GraphicsStatistics statistics = device.Statistics;
            Assert.True(statistics.ValidationErrors == 0 && statistics.ValidationWarnings == 0, statistics.ToString());
            device.ThrowIfLeaks();
        }
        finally
        {
            device.Dispose();
        }

        memory.ThrowIfLeaks();

        Assert.DoesNotContain(log, entry => entry.Level >= LogLevel.Warning);
    }

    // Draws one frame into a new target of the format and returns its rows, Pitch bytes apart, in the format's byte order.
    private static byte[] Render(GraphicsDevice device, SpriteRenderer renderer, TextureFormat format)
    {
        TextureHandle target = device.CreateTexture(new TextureDescription { Format = format, Width = Size, Height = Size, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource }).Value;
        BufferHandle readback = device.CreateBuffer(new BufferDescription { Size = Pitch * Size, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback }).Value;
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        renderer.Extract(default);
        renderer.Record(default, commands, new RenderTarget(AcquireStatus.Acquired, new SwapchainImage(target, device.GetDefaultView(target), Size, Size, format)));
        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(target), Region = new TextureRegion(0, 0, Size, Size), Buffer = readback, BytesPerRow = Pitch });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.True(device.WaitIdle().IsSuccess);
        byte[] rows = new byte[Pitch * Size];
        Assert.True(device.TryReadBuffer(readback, 0, rows));
        device.Destroy(readback);
        device.Destroy(target);
        return rows;
    }

    private static void AssertSprites(TextureFormat format, byte[] rows)
    {
        bool srgb = format is TextureFormat.Rgba8UnormSrgb or TextureFormat.Bgra8UnormSrgb;

        // The clear colour is linear (0.0625, 0.0625, 0.125): an sRGB target stores it encoded.
        int Clear(float linear) => (int)MathF.Round((srgb ? Encode(linear) : linear) * 255f);
        int[] clear = [Clear(0.0625f), Clear(0.0625f), Clear(0.125f), 255];
        int[] Tint(int sprite) => [(int)(_sprites[sprite].Rgba >> 24), (int)((_sprites[sprite].Rgba >> 16) & 0xFF), (int)((_sprites[sprite].Rgba >> 8) & 0xFF), 255];

        // Each sprite's centre, and a point 5 units along each stretched sprite's long axis, is its tint: the texture is
        // opaque there, so blending leaves the tint as it is. On an sRGB target the shader decodes the tint and the target
        // encodes it again.
        (int X, int Y, int[] Expected)[] samples =
        [
            (16, 16, Tint(0)), (48, 16, Tint(1)), (16, 48, Tint(2)), (48, 48, Tint(3)), (21, 16, Tint(0)), (48, 21, Tint(1)),

            // Between the sprites, the corners of the image, and a unit sprite's corner, where the disc is transparent.
            (32, 16, clear), (32, 48, clear), (16, 32, clear), (48, 32, clear), (32, 32, clear), (0, 0, clear), (63, 63, clear), (12, 44, clear),
        ];
        foreach ((int x, int y, int[] expected) in samples)
        {
            ReadOnlySpan<byte> texel = rows.AsSpan((y * Pitch) + (x * 4), 4);
            int[] rgba = format is TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb ? [texel[2], texel[1], texel[0], texel[3]] : [texel[0], texel[1], texel[2], texel[3]];

            // Tolerance 1 per channel (the conformance suite's default): Vulkan allows the float-to-UNORM conversion and
            // the sRGB transfer functions an error below one step, and nothing else here moves a channel.
            Assert.True(
                rgba.Zip(expected).All(pair => Math.Abs(pair.First - pair.Second) <= 1),
                $"{format}: pixel ({x}, {y}) is ({string.Join(", ", rgba)}), expected ({string.Join(", ", expected)}) within 1");
        }
    }

    // The sRGB transfer function (IEC 61966-2-1): linear to encoded.
    private static float Encode(float linear) => linear <= 0.0031308f ? linear * 12.92f : (1.055f * MathF.Pow(linear, 1f / 2.4f)) - 0.055f;
}
