using System;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.EndToEnd;

/// <summary>
/// The Vulkan backend driven end to end through the public <see cref="GraphicsDevice"/> API, as a host drives it: real
/// frames with a clear and a draw on an <c>SdlPlatform</c> window (desktop and headless), an offscreen render read back,
/// and steady frames that allocate nothing (docs/design/graphics-vulkan.md section 15). Every device is validated with
/// synchronization validation, and every row checks the device's validation counters and its log.
/// </summary>
/// <remarks>
/// Where they run: the windowed row needs a desktop video driver (the RTX host's Wayland or X11 session; the Windows CI
/// runner's desktop), and skips with the reason elsewhere (Linux CI has no display). The headless row needs SDL's
/// <c>offscreen</c> driver and a Vulkan driver offering <c>VK_EXT_headless_surface</c> (lavapipe on Linux), and skips
/// with the reason where none does (NVIDIA alone, every Windows driver). The steady-frame row uses a desktop window
/// when there is one, otherwise a headless one.
/// </remarks>
[Collection(EndToEndGroup.Name)]
[Trait("Category", "Gpu")]
public sealed class EndToEndTests(ITestOutputHelper output)
{
    private const int TargetSize = 64;
    private const int BytesPerRow = TextureBufferCopy.RowPitchAlignment;
    private const int WarmUpFrames = 60;
    private const int SteadyFrames = 1_000;

    // Exact in UNORM8: bytes 0, 51, 102, 255.
    private static readonly ColorValue _clear = new(0f, 0.2f, 0.4f, 1f);

    [Fact]
    public void Windowed_600FramesWithResize_IsClean() => RunWindowed(HeadlessMode.None, 600);

    [Fact]
    public void Headless_240Frames_IsClean() => RunWindowed(HeadlessMode.Offscreen, 240);

    [Fact]
    public void Offscreen_Readback_Matches()
    {
        using var session = GpuSession.Offscreen();
        GraphicsDevice device = session.Device;
        output.WriteLine($"Adapter: {device.Adapter.Name}");
        TextureHandle target = Created(device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = TargetSize, Height = TargetSize, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource, DebugName = "end-to-end target" }));
        BufferHandle readback = Created(device.CreateBuffer(new BufferDescription { Size = BytesPerRow * TargetSize, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback, DebugName = "end-to-end readback" }));
        TriangleDraw draw = new(device, TextureFormat.Rgba8Unorm);

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(device.GetDefaultView(target), LoadOp.Clear, StoreOp.Store, _clear)] });
        draw.Record(pass);
        pass.End();
        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(target), Region = new TextureRegion(0, 0, TargetSize, TargetSize), Buffer = readback, BytesPerRow = BytesPerRow });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.True(device.WaitIdle().IsSuccess);
        byte[] pixels = new byte[BytesPerRow * TargetSize];
        Assert.True(device.TryReadBuffer(readback, 0, pixels));

        int compared = AssertPixels(pixels);
        output.WriteLine($"Compared {compared} of {TargetSize * TargetSize} pixels.");
        Assert.True(compared > TargetSize * TargetSize * 3 / 4, $"only {compared} pixels are clear of a triangle edge");
        draw.Dispose();
        device.Destroy(readback);
        device.Destroy(target);
        session.AssertNoValidationMessages();
        session.AssertClean();
    }

    [Fact]
    public void SteadyFrames_DoNotAllocate()
    {
        using var session = GpuSession.AnyWindowed();
        output.WriteLine($"Adapter: {session.Device.Adapter.Name}, SDL driver: {session.Platform!.VideoDriver}");
        GraphicsDevice device = session.Device;
        TriangleDraw draw = new(device, device.GetSwapchainInfo(session.Swapchain).Format);
        int failures = 0;
        for (int i = 0; i < WarmUpFrames; i++)
        {
            _ = session.Platform.PumpEvents();
            failures += SteadyFrame(device, session.Swapchain, draw) ? 0 : 1;
        }

        // Each frame's window covers only the device's calls; the platform's event pump runs between windows.
        long allocated = 0;
        for (int i = 0; i < SteadyFrames; i++)
        {
            _ = session.Platform.PumpEvents();
            long before = GC.GetAllocatedBytesForCurrentThread();
            failures += SteadyFrame(device, session.Swapchain, draw) ? 0 : 1;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, failures);
        Assert.Equal(0L, allocated);
        Assert.True(device.WaitIdle().IsSuccess);
        draw.Dispose();
        session.AssertNoValidationMessages();
        session.AssertClean();
    }

    // One frame that acquires, clears and draws the swapchain image and presents it; false unless every step succeeded
    // with an image. Asserts nothing, so a passing frame allocates nothing of its own.
    private static bool SteadyFrame(GraphicsDevice device, SwapchainHandle swapchain, TriangleDraw draw)
    {
        bool ready = device.BeginFrame(out CommandList commands) == FrameStatus.Ready;
        bool acquired = commands.AcquireSwapchainImage(swapchain, out SwapchainImage image) == AcquireStatus.Acquired;
        if (acquired)
        {
            Render(commands, image, draw);
        }

        return device.SubmitFrame(commands) == FrameStatus.Ready && ready && acquired;
    }

    private static void Render(CommandList commands, SwapchainImage image, TriangleDraw draw)
    {
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(image.View, LoadOp.Clear, StoreOp.Store, _clear)] });
        draw.Record(pass);
        pass.End();
    }

    // Every pixel more than 1.5 pixels inside a triangle has its color, every pixel more than 1.5 pixels outside both
    // has the clear color; pixels on an edge are skipped. Returns how many were compared.
    private static int AssertPixels(byte[] pixels)
    {
        const float Margin = 1.5f / (TargetSize / 2);
        int compared = 0;
        for (int y = 0; y < TargetSize; y++)
        {
            for (int x = 0; x < TargetSize; x++)
            {
                // Pixel centre in clip space; y is up, row 0 is the top.
                float px = ((x + 0.5f) / (TargetSize / 2)) - 1f;
                float py = 1f - ((y + 0.5f) / (TargetSize / 2));
                float red = Inside(px, py, 0);
                float green = Inside(px, py, 3);
                (byte R, byte G, byte B)? expected = red > Margin ? (255, 0, 0)
                    : green > Margin ? (0, 255, 0)
                    : red < -Margin && green < -Margin ? (0, 51, 102)
                    : null;
                if (expected is not { } rgb)
                {
                    continue;
                }

                int offset = (y * BytesPerRow) + (x * 4);
                (byte R, byte G, byte B, byte A) actual = (pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
                Assert.True(actual == (rgb.R, rgb.G, rgb.B, 255), $"pixel ({x}, {y}) is {actual}, expected {(rgb.R, rgb.G, rgb.B, 255)}");
                compared++;
            }
        }

        return compared;
    }

    // The signed distance from a point to the nearest edge of the triangle whose vertices start at vertex first:
    // positive inside, negative outside.
    private static float Inside(float px, float py, int first)
    {
        ReadOnlySpan<float> v = TriangleDraw.Vertices;
        float distance = float.MaxValue;
        float area = Cross(v[(first + 1) * 6] - v[first * 6], v[((first + 1) * 6) + 1] - v[(first * 6) + 1], v[(first + 2) * 6] - v[first * 6], v[((first + 2) * 6) + 1] - v[(first * 6) + 1]);
        for (int i = 0; i < 3; i++)
        {
            int a = (first + i) * 6;
            int b = (first + ((i + 1) % 3)) * 6;
            float ex = v[b] - v[a];
            float ey = v[b + 1] - v[a + 1];
            float edge = Cross(ex, ey, px - v[a], py - v[a + 1]) / MathF.Sqrt((ex * ex) + (ey * ey));
            distance = MathF.Min(distance, MathF.Sign(area) * edge);
        }

        return distance;
    }

    private static float Cross(float ax, float ay, float bx, float by) => (ax * by) - (ay * bx);

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }

    // The frames a host runs on a window, with a resize halfway: each frame pumps the platform's events (which refresh
    // the window's size), acquires, clears and draws the image and presents it.
    private void RunWindowed(HeadlessMode mode, int frames)
    {
        using var session = GpuSession.TryWindowed(mode, out string skipReason);
        if (session is null)
        {
            Assert.Skip(skipReason);
        }

        GraphicsDevice device = session.Device;
        IWindow window = session.Window!;
        output.WriteLine($"Adapter: {device.Adapter.Name}, SDL driver: {session.Platform!.VideoDriver}");
        SwapchainInfo first = device.GetSwapchainInfo(session.Swapchain);
        TriangleDraw draw = new(device, first.Format);
        int resizeAt = frames / 2;
        int firstRecreation = -1;
        int skipped = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            if (frame == resizeAt)
            {
                Assert.True(window.SetContentSize(GpuSession.ResizedContentSize).IsSuccess);
            }

            _ = session.Platform.PumpEvents();
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            AcquireStatus status = commands.AcquireSwapchainImage(session.Swapchain, out SwapchainImage image);
            Assert.True(status is AcquireStatus.Acquired or AcquireStatus.Recreated or AcquireStatus.Skipped, $"frame {frame}: {status}");
            if (status == AcquireStatus.Skipped)
            {
                skipped++;
            }
            else
            {
                firstRecreation = firstRecreation < 0 && status == AcquireStatus.Recreated ? frame : firstRecreation;
                Assert.Equal(first.Format, image.Format);
                Render(commands, image, draw);
            }

            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        }

        Assert.True(device.WaitIdle().IsSuccess);
        SwapchainInfo last = device.GetSwapchainInfo(session.Swapchain);
        output.WriteLine($"First: {first}\nLast: {last}\nFirst recreation at frame {firstRecreation}, {skipped} frames skipped.");
        Assert.True(firstRecreation >= resizeAt, $"the swapchain was first recreated at frame {firstRecreation}, the resize was at {resizeAt}");
        Assert.True(skipped <= 2, $"{skipped} frames had no image");
        Assert.Equal(frames, device.FrameNumber);
        Assert.Equal((window.PixelSize.Width, window.PixelSize.Height), (last.Width, last.Height));
        Assert.NotEqual((first.Width, first.Height), (last.Width, last.Height));
        draw.Dispose();
        session.AssertNoValidationMessages();
        session.AssertClean();
    }
}
