using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Conformance.FrameGraph;
using BrutalEngine.Graphics.Conformance.Swapchain;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Sdl3;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.DeviceLost;

/// <summary>
/// Two presenting windows on one validated device, for the Device lost category: an <c>SdlPlatform</c> (desktop windows
/// where the host has a desktop session, else headless ones, decided as <see cref="PresentingWindow"/> decides), two
/// windows, a device on the fixture's backend and allocator with the first as its compatible window, and a Mailbox
/// swapchain on each (FIFO where Mailbox isn't offered, so a covered window's compositor never holds a present back).
/// </summary>
/// <remarks>
/// <para>
/// The device logs to a <see cref="LossLog"/> rather than the fixture's logger, because a loss logs one <c>Error</c>
/// line by design. The rig applies the fixture's rules itself in <see cref="Finish"/>, the test's last step: the
/// validation counters and leaks (<see cref="FrameGraphTests.CloseCounted"/>), then <see cref="LossLog.Check"/>. A
/// failed test only releases everything (<see cref="Dispose"/>), so its own failure isn't hidden. The platform logs to
/// the fixture's logger.
/// </para>
/// <para>Made, used and disposed on the test's thread; every test that opens one runs in <see cref="SwapchainGroup"/>.</para>
/// </remarks>
internal sealed class LossRig : IDisposable
{
    private readonly List<IWindow> _windows = [];
    private bool _disposed;

    private LossRig(SdlPlatform platform) => Platform = platform;

    /// <summary>Gets the log the device logs to; announce each loss the test causes with <see cref="LossLog.ExpectLossLine"/>.</summary>
    public LossLog Log { get; } = new();

    /// <summary>Gets the platform.</summary>
    public SdlPlatform Platform { get; }

    /// <summary>Gets the device.</summary>
    public GraphicsDevice Device { get; private set; } = null!;

    /// <summary>Gets the windows' swapchains, in window order.</summary>
    public SwapchainHandle[] Swapchains { get; } = new SwapchainHandle[2];

    /// <summary>Gets every <see cref="GraphicsDevice.DeviceLost"/> event the device raised, in order.</summary>
    public List<DeviceLostEventArgs> Losses { get; } = [];

    /// <summary>Opens the rig; every step must succeed.</summary>
    public static LossRig Open(ConformanceFixture fixture, ITestOutputHelper output)
    {
        bool desktop = HasDesktop();
        LossRig rig = new(PresentingWindow.StartPlatform(fixture, desktop ? HeadlessMode.None : HeadlessMode.Offscreen));
        try
        {
            rig.Start(fixture);
            output.WriteLine($"Desktop: {desktop}, SDL driver: {rig.Platform.VideoDriver}, adapter: {rig.Device.Adapter.Name}");
            return rig;
        }
        catch
        {
            rig.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs one frame: pumps events, begins it, acquires both swapchains (images nothing writes, so the front end clears
    /// them) and submits it.
    /// </summary>
    public (FrameStatus Begun, AcquireStatus First, AcquireStatus Second, FrameStatus Submitted, SwapchainImage[] Images) Frame()
    {
        _ = Platform.PumpEvents();
        FrameStatus begun = Device.BeginFrame(out CommandList commands);
        AcquireStatus first = commands.AcquireSwapchainImage(Swapchains[0], out SwapchainImage image0);
        AcquireStatus second = commands.AcquireSwapchainImage(Swapchains[1], out SwapchainImage image1);
        return (begun, first, second, Device.SubmitFrame(commands), [image0, image1]);
    }

    /// <summary>
    /// Releases the device (whose <c>Dispose</c> destroys the swapchains), the windows, the platform and the logger,
    /// without checking anything: the path of a failed test. Idempotent.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            Device?.Dispose();
        }
        finally
        {
            try
            {
                foreach (IWindow window in _windows)
                {
                    window.Dispose();
                }

                Platform.Dispose();
            }
            finally
            {
                Log.Dispose();
            }
        }
    }

    /// <summary>
    /// The test's last step: destroys the swapchains, applies the device rules (validation counters and leaks) and
    /// disposes the device, releases the rest (<see cref="Dispose"/>), then applies the log rule to the device's records.
    /// </summary>
    public void Finish()
    {
        foreach (SwapchainHandle swapchain in Swapchains)
        {
            Device.Destroy(swapchain);
        }

        FrameGraphTests.CloseCounted(Device);
        Dispose();
        Log.Check();
    }

    // As PresentingWindow decides: Linux has a desktop session when SDL_VIDEO_DRIVER names only wayland or x11 (or
    // nothing) and WAYLAND_DISPLAY or DISPLAY is set; every other OS has one.
    private static bool HasDesktop()
    {
        if (!OperatingSystem.IsLinux())
        {
            return true;
        }

        foreach (string name in (Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!name.Equals("wayland", StringComparison.OrdinalIgnoreCase) && !name.Equals("x11", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return !(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")));
    }

    private void Start(ConformanceFixture fixture)
    {
        for (int i = 0; i < 2; i++)
        {
            Result<IWindow> window = PresentingWindow.CreateWindow(Platform);
            Assert.True(window.IsSuccess, window.ToString());
            _windows.Add(window.Value);
        }

        Result<GraphicsDevice> device = GraphicsDevice.Create(fixture.Backend, fixture.Options with { Logger = Log.Logger, CompatibleWindow = _windows[0] });
        Assert.True(device.IsSuccess, device.ToString());
        Device = device.Value;
        Device.DeviceLost += (_, e) => Losses.Add(e);
        for (int i = 0; i < 2; i++)
        {
            SwapchainOptions options = new() { PresentMode = PresentMode.Mailbox, DebugName = $"loss {i}" };
            Swapchains[i] = Created(Device.CreateSwapchain(_windows[i], options));
            if (Device.GetSwapchainInfo(Swapchains[i]).PresentMode != PresentMode.Mailbox)
            {
                // Not offered (lavapipe on Windows): the fallback to FIFO logged a warning that every recreation would
                // log again, so ask for FIFO itself. Before the first frame the swapchain goes at once.
                Device.Destroy(Swapchains[i]);
                Swapchains[i] = default;
                Swapchains[i] = Created(Device.CreateSwapchain(_windows[i], options with { PresentMode = PresentMode.Fifo }));
            }
        }
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }
}
