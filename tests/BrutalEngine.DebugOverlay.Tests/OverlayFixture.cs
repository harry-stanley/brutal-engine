using System;
using Brutal.ImGuiApi;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Core.Memory;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.DebugOverlay.Tests.Context;
using BrutalEngine.DebugOverlay.Tests.Input;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.DebugOverlay.Tests;

/// <summary>
/// What an overlay needs, without a GPU or a display: a device on the fake graphics backend, a fake platform with one
/// window (no surface), a logger, a tracking allocator that must end with no live allocations, and a counting native seam
/// over the real ImGui library. One per test, never shared. The device and the platform are created, and later disposed,
/// on the given owner threads, or on the constructing thread when none is given.
/// </summary>
internal sealed class OverlayFixture : IDisposable
{
    /// <summary>The delta the frame helpers pass unless told otherwise: 1/60 s.</summary>
    public static readonly TimeSpan FrameDelta = TimeSpan.FromSeconds(1.0 / 60);

    private readonly OwnerThread? _deviceThread;
    private readonly OwnerThread? _windowThread;

    /// <param name="deviceThread">The device's owner thread; null: the constructing thread.</param>
    /// <param name="windowThread">The platform's main thread; null: the constructing thread.</param>
    /// <param name="pixelDensity">
    /// The <see cref="IWindow.PixelDensity"/> the overlay sees. The fake window always reports 1, so any other value wraps
    /// it in a <see cref="DensityWindow"/>.
    /// </param>
    public OverlayFixture(OwnerThread? deviceThread = null, OwnerThread? windowThread = null, float pixelDensity = 1f)
    {
        _deviceThread = deviceThread;
        _windowThread = windowThread;
        Logger = new Logger(new LoggerOptions { Sinks = [Sink] });
        Backend = new FakeGraphicsBackend(new FakeBackendScript());
        (Platform, FakeWindow) = OnThread(windowThread, () =>
        {
            var platform = new FakePlatform(new FakePlatformOptions());
            var window = (FakePlatformWindow)platform.CreateWindow(new WindowOptions { Surface = WindowSurface.None }).Value;
            return (platform, window);
        });
        Window = pixelDensity == 1f ? FakeWindow : new DensityWindow(FakeWindow, pixelDensity);
        Device = OnThread(deviceThread, () => GraphicsDevice.Create(Backend, new GraphicsDeviceOptions { Logger = Logger }).Value);
    }

    public MemoryLogSink Sink { get; } = new(64, 64 * 1024);

    public Logger Logger { get; }

    public FakeGraphicsBackend Backend { get; }

    public FakePlatform Platform { get; }

    /// <summary>The fake window itself, for changing its snapshots; <see cref="Window"/> may wrap it.</summary>
    public FakePlatformWindow FakeWindow { get; }

    /// <summary>The window the overlay is given.</summary>
    public IWindow Window { get; }

    public GraphicsDevice Device { get; }

    public TrackingAllocator Allocator { get; } = new(new HeapAllocator(), "debug-overlay-tests");

    public CountingImGuiNative Native { get; } = new();

    /// <summary>Options naming this fixture's device, platform, window and logger.</summary>
    public OverlayOptions Options() => new() { Device = Device, Platform = Platform, Window = Window, Logger = Logger };

    /// <summary>Creates an overlay through the seam with this fixture's native calls and allocator, asserting success.</summary>
    public Overlay Create() => Overlay.Create(Options(), Native, Allocator).Value;

    /// <summary>Pumps the platform and passes the new batch to <paramref name="overlay"/>'s <c>BeginFrame</c>.</summary>
    /// <param name="overlay">The overlay.</param>
    /// <param name="delta">The frame's delta; null: <see cref="FrameDelta"/>.</param>
    public void Frame(Overlay overlay, TimeSpan? delta = null) =>
        overlay.BeginFrame(new OverlayInput { Events = Platform.PumpEvents(), Delta = delta ?? FrameDelta });

    /// <summary>Reads the overlay's ImGui IO inside its scope.</summary>
    public static T ReadIO<T>(Overlay overlay, Func<ImGuiIOPtr, T> read)
    {
        using ImGuiScope scope = overlay.EnterScope();
        return read(ImGui.GetIO());
    }

    /// <summary>Reads the overlay's ImGui context inside its scope.</summary>
    public static T ReadContext<T>(Overlay overlay, Func<ImGuiContextPtr, T> read)
    {
        using ImGuiScope scope = overlay.EnterScope();
        return read(ImGui.GetCurrentContext());
    }

    public void Dispose()
    {
        OnThread(_deviceThread, Device.Dispose);
        OnThread(_windowThread, Platform.Dispose);
        Logger.Dispose();
        Allocator.ThrowIfLeaks();
    }

    private static T OnThread<T>(OwnerThread? thread, Func<T> work) => thread is null ? work() : thread.Run(work);

    private static void OnThread(OwnerThread? thread, Action work)
    {
        if (thread is null)
        {
            work();
        }
        else
        {
            thread.Run(work);
        }
    }
}
