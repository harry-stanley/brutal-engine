using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Conformance.FrameGraph;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Sdl3;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Swapchain;

/// <summary>
/// A window the suite presents to, in the order a host builds it: an <c>SdlPlatform</c> on the backend's loader, a
/// <see cref="MinimisableWindow"/> with a Vulkan surface, a validated device on the fixture's backend through a
/// <see cref="StatusBackend"/> with the window as its compatible window, and the window's swapchain.
/// <see cref="Dispose"/> takes it down in reverse, applying the fixture's device rules to the device first.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Open"/> gives a desktop window where the host has a desktop session (always on Windows; on Linux when
/// <c>WAYLAND_DISPLAY</c> or <c>DISPLAY</c> is set and <c>SDL_VIDEO_DRIVER</c> forces no other driver), otherwise a
/// headless one (SDL's offscreen driver, presenting through <c>VK_EXT_headless_surface</c>), and fails the test when
/// that can't present: it never skips (the suite's rule). It writes which mode, SDL driver and adapter ran.
/// </para>
/// <para>
/// SDL's video subsystem is process-wide, so every test that opens one runs in <see cref="SwapchainGroup"/>. Made, used
/// and disposed on the test's thread.
/// </para>
/// </remarks>
internal sealed class PresentingWindow : IDisposable
{
    /// <summary>The window's first content size.</summary>
    public static readonly WindowSize ContentSize = new(320, 240);

    private const string Name = "BrutalEngine.Graphics.Conformance";

    private bool _disposed;

    private PresentingWindow(SdlPlatform platform, MinimisableWindow window, GraphicsDevice device, StatusBackendDevice backend)
    {
        Platform = platform;
        Window = window;
        Device = device;
        Backend = backend;
    }

    /// <summary>Gets the platform.</summary>
    public SdlPlatform Platform { get; }

    /// <summary>Gets the window.</summary>
    public MinimisableWindow Window { get; }

    /// <summary>Gets the device, which presents to the window.</summary>
    public GraphicsDevice Device { get; }

    /// <summary>Gets the device's backend wrapper, which forces swapchain statuses.</summary>
    public StatusBackendDevice Backend { get; }

    /// <summary>Gets or sets the window's swapchain; <see cref="Dispose"/> destroys it unless it is the null handle.</summary>
    public SwapchainHandle Swapchain { get; set; }

    /// <summary>Opens a desktop window, or a headless one where the host has no desktop session (see the remarks).</summary>
    public static PresentingWindow Open(ConformanceFixture fixture, ITestOutputHelper output)
    {
        string noDesktop = NoDesktopReason();
        HeadlessMode mode = noDesktop.Length == 0 ? HeadlessMode.None : HeadlessMode.Offscreen;
        SdlPlatform platform = StartPlatform(fixture, mode);
        try
        {
            Result<IWindow> window = CreateWindow(platform);
            Assert.True(window.IsSuccess, $"No window can present here ({(noDesktop.Length == 0 ? "a desktop session" : noDesktop)}): {window}");
            PresentingWindow opened = Create(fixture, platform, window.Value);
            output.WriteLine($"Mode: {mode}, SDL driver: {platform.VideoDriver}, adapter: {opened.Device.Adapter.Name}");
            return opened;
        }
        catch
        {
            platform.Dispose();
            throw;
        }
    }

    /// <summary>Starts SDL for <paramref name="mode"/> on the fixture backend's loader; the start must succeed.</summary>
    public static SdlPlatform StartPlatform(ConformanceFixture fixture, HeadlessMode mode)
    {
        Result<SdlPlatform> platform = SdlPlatform.Create(
            new PlatformOptions { Organization = "BrutalEngine", Application = "Conformance", Headless = mode, Logger = fixture.Logger },
            new SdlPlatformOptions { VulkanLibraryPath = (fixture.Backend as VulkanBackend)?.LoaderPath });
        Assert.True(platform.IsSuccess, platform.ToString());
        Assert.Equal(mode, platform.Value.Headless);
        return platform.Value;
    }

    /// <summary>Creates a resizable window with a Vulkan surface, as the platform returns it.</summary>
    public static Result<IWindow> CreateWindow(SdlPlatform platform) =>
        platform.CreateWindow(new WindowOptions { Title = Name, ContentSize = ContentSize });

    /// <summary>
    /// Opens the device and the swapchain on a window <see cref="CreateWindow"/> made; takes the window. When it throws,
    /// the window is disposed, and the platform may be (disposing it again does nothing): the caller disposes it.
    /// </summary>
    public static PresentingWindow Create(ConformanceFixture fixture, SdlPlatform platform, IWindow window)
    {
        var minimisable = new MinimisableWindow(window);
        var backend = new StatusBackend(fixture.Backend);
        Result<GraphicsDevice> device = GraphicsDevice.Create(backend, fixture.Options with { CompatibleWindow = minimisable });
        if (!device.TryGetValue(out GraphicsDevice? created))
        {
            window.Dispose();
            Assert.Fail(device.ToString());
        }

        var opened = new PresentingWindow(platform, minimisable, created, backend.Device!);
        try
        {
            opened.Swapchain = opened.CreateSwapchain();
            return opened;
        }
        catch
        {
            opened.Dispose();
            throw;
        }
    }

    /// <summary>Creates a swapchain for the window; creation must succeed.</summary>
    public SwapchainHandle CreateSwapchain()
    {
        Result<SwapchainHandle> created = Device.CreateSwapchain(Window, new SwapchainOptions { DebugName = "conformance" });
        Assert.True(created.IsSuccess, created.ToString());
        return created.Value;
    }

    /// <summary>
    /// Runs one frame: pumps the platform's events, acquires an image of <see cref="Swapchain"/> and, when one comes,
    /// records <paramref name="render"/> (by default a render pass clearing it), then submits; the frame must be
    /// <see cref="FrameStatus.Ready"/>.
    /// </summary>
    /// <returns>The acquire's status and the image (<c>default</c> without one).</returns>
    public (AcquireStatus Status, SwapchainImage Image) Frame(Action<CommandList, SwapchainImage>? render = null)
    {
        _ = Platform.PumpEvents();
        Assert.Equal(FrameStatus.Ready, Device.BeginFrame(out CommandList commands));
        AcquireStatus status = commands.AcquireSwapchainImage(Swapchain, out SwapchainImage image);
        if (status is AcquireStatus.Acquired or AcquireStatus.Recreated)
        {
            (render ?? Clear)(commands, image);
        }

        Assert.Equal(FrameStatus.Ready, Device.SubmitFrame(commands));
        return (status, image);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (!Swapchain.IsNull)
            {
                Device.Destroy(Swapchain);
            }

            FrameGraphTests.CloseCounted(Device);
        }
        finally
        {
            // A device CloseCounted refused (or never reached) still goes before its window and platform; Dispose after
            // CloseCounted does nothing.
            try
            {
                Device.Dispose();
            }
            finally
            {
                try
                {
                    Window.Dispose();
                }
                finally
                {
                    Platform.Dispose();
                }
            }
        }
    }

    // A render pass that clears the image to a dark blue.
    private static void Clear(CommandList commands, SwapchainImage image) =>
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(image.View, LoadOp.Clear, StoreOp.Store, new ColorValue(0, 0.2f, 0.4f, 1))] }).End();

    // Why this host has no desktop session, or empty when it has one. Every OS but Linux has one. On Linux there is none
    // when SDL_VIDEO_DRIVER names a driver other than wayland or x11, or when neither WAYLAND_DISPLAY nor DISPLAY is set
    // (Linux CI); unset and empty read the same.
    private static string NoDesktopReason()
    {
        if (!OperatingSystem.IsLinux())
        {
            return string.Empty;
        }

        string? driver = Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER");
        foreach (string name in (driver ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!name.Equals("wayland", StringComparison.OrdinalIgnoreCase) && !name.Equals("x11", StringComparison.OrdinalIgnoreCase))
            {
                return $"SDL_VIDEO_DRIVER={driver} forces a driver that isn't a desktop one";
            }
        }

        return string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
            ? "neither WAYLAND_DISPLAY nor DISPLAY is set"
            : string.Empty;
    }
}
