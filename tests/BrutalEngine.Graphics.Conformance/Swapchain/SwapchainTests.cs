using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Sdl3;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Swapchain;

/// <summary>
/// The Swapchain category (docs/design/graphics.md section 15, section 3 for the rules): headless windows (presenting
/// through <c>VK_EXT_headless_surface</c>, or refused as the platform note documents where no driver offers it), a
/// presenting window (desktop where the host has a desktop session, else headless: <see cref="PresentingWindow"/>) with
/// frames, a resize, a minimise and stale and foreign handles of a real swapchain, and out-of-date, suboptimal and surface
/// lost forced at an acquire and at a present through <see cref="StatusBackendDevice"/>.
/// </summary>
[Collection(SwapchainGroup.Name)]
[Trait("Category", "Gpu")]
public sealed class SwapchainTests(ITestOutputHelper output)
{
    // Frames a fresh window may need before its size settles (SDL reports a resize right after creation).
    private const int SettleFrames = 10;

    public static TheoryData<SwapchainStatus, bool> Forced => new()
    {
        { SwapchainStatus.OutOfDate, false }, { SwapchainStatus.Suboptimal, false }, { SwapchainStatus.SurfaceLost, false },
        { SwapchainStatus.OutOfDate, true }, { SwapchainStatus.Suboptimal, true }, { SwapchainStatus.SurfaceLost, true },
    };

    // An offscreen window either presents 30 frames, each image the window's pixel size, or (no installed Vulkan driver
    // offers VK_EXT_headless_surface: every Windows driver, NVIDIA's alone) is refused at CreateWindow with Unsupported
    // naming the extension (docs/design/platform.md section 3).
    [Fact]
    public void Headless_PresentsFrames_OrUnsupported() => ConformanceFixture.Run(fixture =>
    {
        SdlPlatform platform = PresentingWindow.StartPlatform(fixture, HeadlessMode.Offscreen);
        PresentingWindow presenting;
        try
        {
            Result<IWindow> window = PresentingWindow.CreateWindow(platform);
            if (!window.IsSuccess)
            {
                platform.Dispose();
                output.WriteLine($"Headless windows unsupported here: {window.Error}");
                Assert.Equal(ErrorKind.Unsupported, window.Error.Kind);
                Assert.Contains("VK_EXT_headless_surface", window.Error.Message, StringComparison.Ordinal);
                return;
            }

            presenting = PresentingWindow.Create(fixture, platform, window.Value);
        }
        catch
        {
            // A failed window, device or swapchain creation never leaves SDL started for the rows after this one.
            platform.Dispose();
            throw;
        }

        using PresentingWindow opened = presenting;
        output.WriteLine($"Headless on {presenting.Device.Adapter.Name}");
        AssertPresents(presenting, 30);
    });

    // The presenting window shows 60 frames: every acquire comes with an image of the window's size (a recreation only
    // while the first size settles, at most two skipped), and the swapchain reports that size.
    [Fact]
    public void Windowed_PresentsFrames() => ConformanceFixture.Run(fixture =>
    {
        using var window = PresentingWindow.Open(fixture, output);
        AssertPresents(window, 60);
    });

    // After SetContentSize the next acquire recreates the swapchain at the new pixel size (one creation), and the
    // following frames acquire at that size without recreating.
    [Fact]
    public void Windowed_Resize_Recreates() => ConformanceFixture.Run(fixture =>
    {
        using var window = PresentingWindow.Open(fixture, output);
        Settle(window);
        WindowSize before = window.Window.PixelSize;
        int creations = window.Backend.SwapchainCreations;

        Assert.True(window.Window.SetContentSize(new WindowSize(400, 300)).IsSuccess);
        AcquireStatus status = AcquireStatus.Acquired;
        SwapchainImage image = default;
        for (int frame = 0; frame < SettleFrames && status == AcquireStatus.Acquired; frame++)
        {
            (status, image) = window.Frame();
        }

        WindowSize after = window.Window.PixelSize;
        Assert.Equal(AcquireStatus.Recreated, status);
        Assert.NotEqual(before, after);
        Assert.Equal((after.Width, after.Height), (image.Width, image.Height));
        Assert.Equal(creations + 1, window.Backend.SwapchainCreations);
        Assert.Equal(AcquireStatus.Acquired, window.Frame().Status);
        SwapchainInfo info = window.Device.GetSwapchainInfo(window.Swapchain);
        Assert.Equal((after.Width, after.Height), (info.Width, info.Height));
        Assert.Equal(creations + 1, window.Backend.SwapchainCreations);
    });

    // A minimised window's acquire returns Minimised with no image and no backend acquire, and the frame still submits;
    // restored at the same size, the next acquire gets an image without recreating.
    [Fact]
    public void Windowed_Minimise_ReturnsMinimisedWithoutAcquiring() => ConformanceFixture.Run(fixture =>
    {
        using var window = PresentingWindow.Open(fixture, output);
        Settle(window);
        int acquires = window.Backend.AcquireCalls;
        int creations = window.Backend.SwapchainCreations;

        window.Window.Minimised = true;
        (AcquireStatus status, SwapchainImage image) = window.Frame();
        Assert.Equal(AcquireStatus.Minimised, status);
        Assert.Equal(default, image);
        Assert.Equal(acquires, window.Backend.AcquireCalls);
        window.Window.Minimised = false;

        Assert.Equal(AcquireStatus.Acquired, window.Frame().Status);
        Assert.Equal(acquires + 1, window.Backend.AcquireCalls);
        Assert.Equal(creations, window.Backend.SwapchainCreations);
    });

    // A destroyed swapchain's handle, and its images' handles, are stale on every entry point that takes them; a live
    // swapchain's handle used on another device is foreign there. The window then takes a new swapchain that presents.
    [Fact]
    public void Windowed_StaleAndForeignSwapchainHandles_Throw() => ConformanceFixture.Run(fixture =>
    {
        using var window = PresentingWindow.Open(fixture, output);
        GraphicsDevice device = window.Device;
        SwapchainHandle live = window.Swapchain;
        Assert.Equal(live.Value, Assert.Throws<StaleHandleException>(() => fixture.Device.GetSwapchainInfo(live)).Handle);
        Assert.Equal(live.Value, Assert.Throws<StaleHandleException>(() => fixture.Device.Destroy(live)).Handle);

        SwapchainImage image = Settle(window);
        device.Destroy(live);
        window.Swapchain = default;
        Assert.Equal(live.Value, Assert.Throws<StaleHandleException>(() => device.GetSwapchainInfo(live)).Handle);
        Assert.Equal(live.Value, Assert.Throws<StaleHandleException>(() => device.Destroy(live)).Handle);
        Assert.Equal(image.Texture.Value, Assert.Throws<StaleHandleException>(() => device.GetDefaultView(image.Texture)).Handle);
        Assert.Equal(image.View.Value, Assert.Throws<StaleHandleException>(() => device.Destroy(image.View)).Handle);
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        Assert.Equal(live.Value, Assert.Throws<StaleHandleException>(() => commands.AcquireSwapchainImage(live, out _)).Handle);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        window.Swapchain = window.CreateSwapchain();
        Settle(window);
    });

    // Each status forced once at an acquire or a present, handled as section 3 says: an out-of-date acquire recreates and
    // retries at once (Recreated, two backend acquires); a suboptimal acquire keeps its image (Acquired) and an
    // out-of-date or suboptimal present presents it, and either marks the swapchain, so the next acquire is Recreated; a
    // surface-lost acquire or present makes every later acquire SurfaceLost without a backend acquire, until the
    // swapchain is destroyed and created again. Every recreation is one backend creation, and the swapchain then
    // acquires without recreating again.
    [Theory]
    [MemberData(nameof(Forced))]
    public void Forced_StatusIsHandled(SwapchainStatus status, bool atPresent) => ConformanceFixture.Run(fixture =>
    {
        using var window = PresentingWindow.Open(fixture, output);
        Settle(window);
        StatusBackendDevice backend = window.Backend;
        int acquires = backend.AcquireCalls;
        int creations = backend.SwapchainCreations;
        backend.Force(status, atPresent ? ForcedAt.Present : ForcedAt.Acquire);

        AcquireStatus first = window.Frame().Status;
        Assert.False(backend.IsArmed);
        if (status == SwapchainStatus.SurfaceLost)
        {
            Assert.Equal(atPresent ? AcquireStatus.Acquired : AcquireStatus.SurfaceLost, first);
            Assert.Equal(AcquireStatus.SurfaceLost, window.Frame().Status);
            Assert.Equal(acquires + 1, backend.AcquireCalls);
            Assert.Equal(AcquireStatus.SurfaceLost, window.Frame().Status);
            Assert.Equal(acquires + 1, backend.AcquireCalls);
            window.Device.Destroy(window.Swapchain);
            window.Swapchain = default;
            window.Swapchain = window.CreateSwapchain();
        }
        else if (status == SwapchainStatus.OutOfDate && !atPresent)
        {
            Assert.Equal(AcquireStatus.Recreated, first);
            Assert.Equal(acquires + 2, backend.AcquireCalls);
        }
        else
        {
            Assert.Equal(AcquireStatus.Acquired, first);
            Assert.Equal(creations, backend.SwapchainCreations);
            Assert.Equal(AcquireStatus.Recreated, window.Frame().Status);
        }

        Assert.Equal(creations + 1, backend.SwapchainCreations);
        _ = Settle(window);
        Assert.Equal(creations + 1, backend.SwapchainCreations);
    });

    // Runs frames until two in a row are Acquired with an image of the window's size (bounded), and returns the last image.
    private static SwapchainImage Settle(PresentingWindow window)
    {
        int acquired = 0;
        SwapchainImage image = default;
        for (int frame = 0; frame < SettleFrames && acquired < 2; frame++)
        {
            (AcquireStatus status, image) = window.Frame();
            WindowSize size = window.Window.PixelSize;
            acquired = status == AcquireStatus.Acquired && (image.Width, image.Height) == (size.Width, size.Height) ? acquired + 1 : 0;
        }

        Assert.True(acquired == 2, $"The swapchain didn't settle in {SettleFrames} frames.");
        return image;
    }

    // Presents `frames` frames: no status but Acquired, Recreated (only while the first size settles) or at most two
    // Skipped; every image the window's pixel size; the swapchain's info that size at the end; every frame submitted.
    private static void AssertPresents(PresentingWindow window, int frames)
    {
        long first = window.Device.FrameNumber;
        int skipped = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            (AcquireStatus status, SwapchainImage image) = window.Frame();
            Assert.True(status == AcquireStatus.Acquired || (status == AcquireStatus.Recreated && frame < SettleFrames) || status == AcquireStatus.Skipped, $"frame {frame}: {status}");
            skipped += status == AcquireStatus.Skipped ? 1 : 0;
            WindowSize size = window.Window.PixelSize;
            Assert.True(status == AcquireStatus.Skipped || (image.Width, image.Height) == (size.Width, size.Height), $"frame {frame}: image {image}, window {size}");
        }

        Assert.True(skipped <= 2, $"{skipped} frames had no image");
        Assert.Equal(first + frames, window.Device.FrameNumber);
        SwapchainInfo info = window.Device.GetSwapchainInfo(window.Swapchain);
        Assert.Equal((window.Window.PixelSize.Width, window.Window.PixelSize.Height), (info.Width, info.Height));
    }
}
