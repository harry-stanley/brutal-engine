using System;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Core.Memory;
using BrutalEngine.DebugOverlay.Tests.Context;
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
    private readonly OwnerThread? _deviceThread;
    private readonly OwnerThread? _windowThread;

    public OverlayFixture(OwnerThread? deviceThread = null, OwnerThread? windowThread = null)
    {
        _deviceThread = deviceThread;
        _windowThread = windowThread;
        Logger = new Logger(new LoggerOptions { Sinks = [Sink] });
        Backend = new FakeGraphicsBackend(new FakeBackendScript());
        (Platform, Window) = OnThread(windowThread, () =>
        {
            var platform = new FakePlatform(new FakePlatformOptions());
            IWindow window = platform.CreateWindow(new WindowOptions { Surface = WindowSurface.None }).Value;
            return (platform, window);
        });
        Device = OnThread(deviceThread, () => GraphicsDevice.Create(Backend, new GraphicsDeviceOptions { Logger = Logger }).Value);
    }

    public MemoryLogSink Sink { get; } = new(64, 64 * 1024);

    public Logger Logger { get; }

    public FakeGraphicsBackend Backend { get; }

    public FakePlatform Platform { get; }

    public IWindow Window { get; }

    public GraphicsDevice Device { get; }

    public TrackingAllocator Allocator { get; } = new(new HeapAllocator(), "debug-overlay-tests");

    public CountingImGuiNative Native { get; } = new();

    /// <summary>Options naming this fixture's device, platform, window and logger.</summary>
    public OverlayOptions Options() => new() { Device = Device, Platform = Platform, Window = Window, Logger = Logger };

    /// <summary>Creates an overlay through the seam with this fixture's native calls and allocator, asserting success.</summary>
    public Overlay Create() => Overlay.Create(Options(), Native, Allocator).Value;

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
