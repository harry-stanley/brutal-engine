using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Rendering2D.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Gpu;

/// <summary>
/// What the tests on a real device share: a device with validation on and no window, and a 64 x 64 target that a row draws
/// into and reads back. A class that uses it belongs to the collection <see cref="DriverResidency"/>.
/// </summary>
internal static class GpuRig
{
    /// <summary>The target's sides in pixels.</summary>
    public const int Size = 64;

    private const int Pitch = Size * 4;

    /// <summary>
    /// Runs a row's body with a device of its own, which is disposed whatever fails, and then checks that nothing leaked and
    /// that neither the device nor the validation layer had anything to say.
    /// </summary>
    public static void OnDevice(ITestOutputHelper output, Action<GraphicsDevice, Logger> row)
    {
        List<(LogLevel Level, string Category, string Message)> log = [];
        using (Logger logger = new(new LoggerOptions { Sinks = [new RendererRig.ListSink(log)], MinimumLevel = LogLevel.Trace }))
        {
            VulkanBackend backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger }).Value;
            using GraphicsDevice device = GraphicsDevice.Create(backend, new GraphicsDeviceOptions { Logger = logger, Validation = true, ApplicationName = nameof(GpuRig) }).Value;
            output.WriteLine($"Adapter: {device.Adapter.Name}");
            row(device, logger);
            GraphicsStatistics statistics = device.Statistics;
            Assert.True(statistics.ValidationErrors == 0 && statistics.ValidationWarnings == 0, $"{statistics}{Environment.NewLine}{string.Join(Environment.NewLine, log)}");
            device.ThrowIfLeaks();
        }

        Assert.DoesNotContain(log, entry => entry.Level >= LogLevel.Warning);
    }

    /// <summary>Makes an sRGB texture of premultiplied texels, R, G, B, A each; the caller destroys it.</summary>
    public static TextureHandle NewTexture(GraphicsDevice device, int side, byte[] texels)
    {
        TextureHandle texture = device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8UnormSrgb, Width = side, Height = side, Usage = TextureUsage.Sampled | TextureUsage.CopyDestination }).Value;
        Assert.True(device.WriteTexture(new TextureWrite { Target = new TextureLocation(texture), Region = new TextureRegion(0, 0, side, side) }, texels).IsSuccess);
        return texture;
    }

    /// <summary>
    /// Has a row record into a new target, whose contents are undefined, and returns its pixels: R, G, B, A in either format.
    /// </summary>
    public static byte[] ReadBack(GraphicsDevice device, TextureFormat format, Action<CommandList, SwapchainImage> record)
    {
        TextureHandle target = device.CreateTexture(new TextureDescription { Format = format, Width = Size, Height = Size, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource }).Value;
        BufferHandle readback = device.CreateBuffer(new BufferDescription { Size = Pitch * Size, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback }).Value;
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        record(commands, new SwapchainImage(target, device.GetDefaultView(target), Size, Size, format));
        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(target), Region = new TextureRegion(0, 0, Size, Size), Buffer = readback, BytesPerRow = Pitch });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.True(device.WaitIdle().IsSuccess);
        byte[] pixels = new byte[Pitch * Size];
        Assert.True(device.TryReadBuffer(readback, 0, pixels));
        device.Destroy(readback);
        device.Destroy(target);
        for (int i = 0; format == TextureFormat.Bgra8UnormSrgb && i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        }

        return pixels;
    }

    /// <summary>
    /// Compares every pixel, within 1 per channel: Vulkan allows the sRGB transfer functions and the conversion to 8 bits an
    /// error below one step.
    /// </summary>
    public static void AssertPixels(Func<int, int, byte[]> expected, byte[] pixels)
    {
        List<string> wrong = [];
        for (int i = 0; i < Size * Size; i++)
        {
            byte[] want = expected(i % Size, i / Size);
            byte[] got = pixels[(i * 4)..][..4];
            if (want.Zip(got).Any(channel => Math.Abs(channel.First - channel.Second) > 1))
            {
                wrong.Add($"({i % Size}, {i / Size}) is ({string.Join(", ", got)}), expected ({string.Join(", ", want)})");
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} pixels are wrong: {string.Join("; ", wrong.Take(8))}");
    }
}
