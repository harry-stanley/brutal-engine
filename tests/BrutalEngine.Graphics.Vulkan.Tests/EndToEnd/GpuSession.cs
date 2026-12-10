using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Sdl3;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.EndToEnd;

/// <summary>
/// The stack a host builds, in the runtime's order: the public <see cref="VulkanBackend"/>, then (for a window) an
/// <see cref="SdlPlatform"/> told the backend's loader, a resizable window with a Vulkan surface, then a validated
/// <see cref="GraphicsDevice"/> on a tracking allocator, with the window as its compatible window, and the window's
/// swapchain. Everything logs into one <see cref="ValidationLog"/>.
/// </summary>
/// <remarks>
/// Made, used and disposed on one thread, the test's: the platform and the device check their owner thread, which is
/// why each row opens its own session rather than sharing one through a class fixture. <see cref="Dispose"/> takes the
/// stack down in reverse and checks the allocator for leaks; <see cref="AssertClean"/> then checks the log.
/// </remarks>
internal sealed class GpuSession : IDisposable
{
    /// <summary>The window's first content size; a resize sets <see cref="ResizedContentSize"/>.</summary>
    public static readonly WindowSize ContentSize = new(320, 240);

    /// <summary>The content size a resize in the middle of a run asks for.</summary>
    public static readonly WindowSize ResizedContentSize = new(400, 300);

    // The application, window and device name every session uses.
    private const string Name = "EndToEndTests";

    private readonly Logger _logger;
    private bool _disposed;

    private GpuSession(ValidationLog log, Logger logger, VulkanBackend backend)
    {
        Log = log;
        _logger = logger;
        Backend = backend;
    }

    public ValidationLog Log { get; }

    public VulkanBackend Backend { get; }

    public TrackingAllocator Allocator { get; } = new(new HeapAllocator(), nameof(GpuSession));

    public SdlPlatform? Platform { get; private set; }

    public IWindow? Window { get; private set; }

    public GraphicsDevice Device { get; private set; } = null!;

    public SwapchainHandle Swapchain { get; private set; }

    /// <summary>A session with a device and no window: offscreen rendering only.</summary>
    public static GpuSession Offscreen()
    {
        GpuSession session = Start();
        session.CreateDevice(null);
        return session;
    }

    /// <summary>
    /// A session with a window on the SDL driver <paramref name="mode"/> asks for, or <see langword="null"/> with the
    /// reason when the environment proves this machine can't give one. For <see cref="HeadlessMode.None"/>, only on
    /// Linux: <c>SDL_VIDEO_DRIVER</c> names a driver other than wayland or x11, or neither <c>WAYLAND_DISPLAY</c> nor
    /// <c>DISPLAY</c> is set (Linux CI); Windows never skips. For <see cref="HeadlessMode.Offscreen"/>: a driver forced by
    /// <c>SDL_VIDEO_DRIVER</c>, or no installed Vulkan driver offering <c>VK_EXT_headless_surface</c> (NVIDIA's, and every
    /// Windows driver), both reported as <see cref="ErrorKind.Unsupported"/>. Any other failure fails the test.
    /// </summary>
    public static GpuSession? TryWindowed(HeadlessMode mode, out string skipReason)
    {
        GpuSession session = Start();
        try
        {
            skipReason = session.TryOpenWindow(mode);
            if (skipReason.Length != 0)
            {
                session.Dispose();
                return null;
            }

            session.CreateDevice(session.Window);
            Result<SwapchainHandle> swapchain = session.Device.CreateSwapchain(session.Window!, new SwapchainOptions { DebugName = "end-to-end" });
            session.Swapchain = Created(swapchain);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A session with a desktop window when this machine has one (by <see cref="TryWindowed"/>'s rule, so always on
    /// Windows), otherwise a headless one; when neither can present, skips the test with both reasons (never in CI:
    /// Windows has a desktop, Linux lavapipe offers headless surfaces).
    /// </summary>
    public static GpuSession AnyWindowed()
    {
        GpuSession? session = TryWindowed(HeadlessMode.None, out string desktop);
        if (session is not null)
        {
            return session;
        }

        session = TryWindowed(HeadlessMode.Offscreen, out string headless);
        if (session is null)
        {
            Assert.Skip($"No window can present here. Desktop: {desktop} Headless: {headless}");
        }

        return session;
    }

    /// <summary>Asserts the device's validation counters are 0; call before <see cref="Dispose"/>.</summary>
    public void AssertNoValidationMessages()
    {
        GraphicsStatistics statistics = Device.Statistics;
        Assert.True(statistics.ValidationErrors == 0 && statistics.ValidationWarnings == 0, $"{statistics}\n{Warnings()}");
    }

    /// <summary>
    /// Disposes the session, then asserts nothing logged at Warning or above in its whole life: validation messages
    /// (teardown included), backend leaks or failures.
    /// </summary>
    public void AssertClean()
    {
        Dispose();
        Assert.True(!Log.Entries.Any(e => e.Level >= LogLevel.Warning), Warnings());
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
            if (Device is not null)
            {
                if (!Swapchain.IsNull)
                {
                    Device.Destroy(Swapchain);
                }

                Device.Dispose();
            }

            Window?.Dispose();
            Platform?.Dispose();
            Allocator.ThrowIfLeaks();
        }
        finally
        {
            _logger.Dispose();
        }
    }

    private static GpuSession Start()
    {
        ValidationLog log = new();
        (Logger logger, _) = ValidationLog.Create(log);
        Result<VulkanBackend> backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger });
        if (!backend.IsSuccess)
        {
            logger.Dispose();
            Assert.Fail(backend.ToString());
        }

        return new GpuSession(log, logger, backend.Value);
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }

    // Why this machine has no desktop session, or empty when it has one and a desktop window must open. Every OS but
    // Linux has one (Windows always runs windowed, as Platform.Sdl3's VulkanWindowHarness assumes). On Linux there is
    // none when SDL_VIDEO_DRIVER names a driver other than wayland or x11, or when neither WAYLAND_DISPLAY nor DISPLAY is
    // set (Linux CI); unset and empty read the same.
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
                return $"SDL_VIDEO_DRIVER={driver} forces a video driver that isn't a desktop one.";
            }
        }

        return string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
            ? "Neither WAYLAND_DISPLAY nor DISPLAY is set: there is no desktop session."
            : string.Empty;
    }

    // Empty when the window is open; otherwise why this machine can't give one. A desktop request skips only for
    // NoDesktopReason; past it, every failure fails the test.
    private string TryOpenWindow(HeadlessMode mode)
    {
        if (mode == HeadlessMode.None && NoDesktopReason() is { Length: > 0 } noDesktop)
        {
            return noDesktop;
        }

        Result<SdlPlatform> platform = SdlPlatform.Create(
            new PlatformOptions { Organization = "BrutalEngine", Application = Name, Headless = mode, Logger = _logger },
            new SdlPlatformOptions { VulkanLibraryPath = Backend.LoaderPath });
        if (!platform.TryGetValue(out SdlPlatform? started))
        {
            // Only a headless request may fail, as Unsupported: SDL_VIDEO_DRIVER forces another driver.
            Assert.True(mode == HeadlessMode.Offscreen && platform.Error.Kind == ErrorKind.Unsupported, platform.ToString());
            return "SDL can't start its offscreen driver: " + platform.Error.Message;
        }

        Platform = started;
        Assert.True(started.Headless == mode, $"SDL runs its '{started.VideoDriver}' driver for HeadlessMode.{mode}.");

        Result<IWindow> window = started.CreateWindow(new WindowOptions { Title = Name, ContentSize = ContentSize });
        if (!window.TryGetValue(out IWindow? created))
        {
            Assert.True(mode == HeadlessMode.Offscreen && window.Error.Kind == ErrorKind.Unsupported, window.ToString());
            return "No installed Vulkan driver offers headless surfaces: " + window.Error.Message;
        }

        Window = created;
        return string.Empty;
    }

    private void CreateDevice(IWindow? window) =>
        Device = Created(GraphicsDevice.Create(Backend, new GraphicsDeviceOptions
        {
            Logger = _logger,
            Allocator = Allocator,
            CompatibleWindow = window,
            Validation = true,
            ApplicationName = Name,
        }));

    private string Warnings() => string.Join('\n', Log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message));
}
