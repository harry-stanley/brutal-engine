using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.Runtime.Tests.Rendering;

/// <summary>
/// Runs the real host with a window and graphics over fakes: a <see cref="FakePlatform"/> that isn't headless, wrapped so
/// its window and disposal are journalled, and a <see cref="FakeGraphicsBackend"/> wrapped so device creation is
/// journalled. Entries that end a service's use record the device's state at that moment.
/// </summary>
internal sealed class GraphicsHarness : IDisposable
{
    private int _synced;

    public List<string> Journal { get; } = [];

    public FakeGraphicsBackend Backend { get; } = new(new FakeBackendScript());

    public FakePlatform? Platform { get; private set; }

    public PlatformOptions? PlatformOptions { get; private set; }

    // The options the platform's CreateWindow received.
    public WindowOptions? WindowOptions { get; set; }

    public EngineContext? Context { get; set; }

    // Set on the platform once it is created, before the host uses it.
    public Action<FakePlatform>? Setup { get; init; }

    // Options for a run of one frame with a window, the fake backend (unless configure removes it) and the leak check on.
    public EngineOptions Options(Func<EngineOptions, EngineOptions>? configure = null)
    {
        EngineOptions options = new()
        {
            Organization = "BrutalEngine",
            Application = "GraphicsTests",
            Headless = HeadlessMode.None,
            FrameLimit = 1,
            LeakCheck = true,
            Logging = new LoggingOptions { File = false }, // the fake platform deletes its folder at dispose, while a log file is open
            Graphics = new GraphicsSettings { Validation = true },
            Backends = new HostBackends { CreatePlatform = CreatePlatform, Graphics = new JournalBackend(this) },
            Splash = new SplashOptions { Enabled = false }, // these rows aren't about the splash (Splash/ tests it)
        };
        return configure is null ? options : configure(options);
    }

    // A run through HostRun, so the test can read its leak tracker; the default backend's factory is the stand-in.
    public (HostRunResult Result, HostRun Run) Execute(IGame game, EngineOptions options)
    {
        HostRun run = new(game, options, (platformOptions, _) => CreatePlatform(platformOptions), CreateBackend);
        return (run.Run(), run);
    }

    // The default backend's factory: journals the call and returns the journalled fake with no loader path.
    public Result<(IGraphicsBackend Backend, string? LoaderPath)> CreateBackend(VulkanBackendOptions options)
    {
        Journal.Add("backend");
        return (new JournalBackend(this), null);
    }

    public Result<IPlatform> CreatePlatform(PlatformOptions options)
    {
        PlatformOptions = options;
        Journal.Add("platform");
        Platform = new FakePlatform(new FakePlatformOptions { Headless = HeadlessMode.None });
        Setup?.Invoke(Platform);
        return new JournalPlatform(Platform, this);
    }

    // The device's teardown calls so far, in order, and whether it was disposed.
    public string DeviceState()
    {
        FakeBackendDevice? device = Backend.LastDevice;
        if (device is null)
        {
            return "none";
        }

        IEnumerable<FakeBackendOperation> teardown = device.Calls.Select(call => call.Operation)
            .Where(op => op is FakeBackendOperation.DestroySwapchain or FakeBackendOperation.DestroySurface or FakeBackendOperation.Dispose);
        return string.Join(" ", teardown);
    }

    // The log tail's entries as "Level Category Message".
    public static List<string> LogLines(MemoryLogSink tail)
    {
        var records = new MemoryLogRecord[tail.CapacityEntries];
        int count = tail.CopyTo(records, new byte[tail.CapacityBytes]);
        List<string> lines = [];
        for (int i = 0; i < count; i++)
        {
            lines.Add($"{records[i].Level} {records[i].Category} {Encoding.UTF8.GetString(records[i].Message.Span)}");
        }

        return lines;
    }

    // Journals the frame calls the fake backend received since the last sync ("backend BeginFrame"), so they interleave
    // with the frame hooks that call this before journalling themselves.
    public void SyncBackend()
    {
        IReadOnlyList<FakeBackendCall> calls = Backend.LastDevice?.Calls ?? [];
        for (; _synced < calls.Count; _synced++)
        {
            if (calls[_synced].Operation is FakeBackendOperation.BeginFrame or FakeBackendOperation.AcquireImage or FakeBackendOperation.Execute
                or FakeBackendOperation.Present or FakeBackendOperation.DestroySwapchain or FakeBackendOperation.CreateSwapchain)
            {
                Journal.Add("backend " + calls[_synced].Operation);
            }
        }
    }

    public void Dispose() => Platform?.Dispose();

    /// <summary>The fake backend, journalling each device it creates.</summary>
    private sealed class JournalBackend(GraphicsHarness harness) : IGraphicsBackend
    {
        public string Name => harness.Backend.Name;

        public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => harness.Backend.EnumerateAdapters(request);

        public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
        {
            harness.Journal.Add("device");
            return harness.Backend.CreateDevice(request, adapterIndex, objects);
        }
    }
}

/// <summary>A <see cref="FakePlatform"/> that journals its user data, window creation and disposal.</summary>
internal sealed class JournalPlatform(FakePlatform inner, GraphicsHarness harness) : IPlatform
{
    public string BackendName => inner.BackendName;

    public string VideoDriver => inner.VideoDriver;

    public HeadlessMode Headless => inner.Headless;

    public TimeProvider Clock => inner.Clock;

    public string BaseDirectory => inner.BaseDirectory;

    public PlatformEventBatch Events => inner.Events;

    public IReadOnlyList<DisplayInfo> Displays => inner.Displays;

    public IReadOnlyList<GamepadInfo> Gamepads => inner.Gamepads;

    public Result RumbleGamepad(GamepadId gamepad, GamepadRumble rumble) => inner.RumbleGamepad(gamepad, rumble);

    public Result<string> GetUserDataDirectory()
    {
        harness.Journal.Add("user data");
        return inner.GetUserDataDirectory();
    }

    public Result<IWindow> CreateWindow(WindowOptions options)
    {
        harness.Journal.Add($"window '{options.Title}'");
        harness.WindowOptions = options;
        Result<IWindow> created = inner.CreateWindow(options);
        return created.TryGetValue(out IWindow? window) ? new JournalWindow(window, harness) : created;
    }

    public PlatformEventBatch PumpEvents() => inner.PumpEvents();

    public bool WaitForEvents(TimeSpan timeout) => inner.WaitForEvents(timeout);

    public Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display) => inner.GetFullscreenModes(display);

    public Result<string> GetClipboardText() => inner.GetClipboardText();

    public Result SetClipboardText(string text) => inner.SetClipboardText(text);

    public Result SetCursor(SystemCursor cursor) => inner.SetCursor(cursor);

    public Result SetCursorVisible(bool visible) => inner.SetCursorVisible(visible);

    public Result ShowMessageBox(MessageBoxRequest request) => inner.ShowMessageBox(request);

    public void Dispose()
    {
        harness.Journal.Add($"dispose platform, device {harness.DeviceState()}");
        inner.Dispose();
    }
}

/// <summary>A window that journals its disposal with the device's state at that moment.</summary>
internal sealed class JournalWindow(IWindow inner, GraphicsHarness harness) : IWindow
{
    public WindowId Id => inner.Id;

    public WindowSize Size => inner.Size;

    public WindowSize PixelSize => inner.PixelSize;

    public WindowSize ContentSize => inner.ContentSize;

    public float PixelDensity => inner.PixelDensity;

    public float DisplayScale => inner.DisplayScale;

    public WindowState State => inner.State;

    public WindowMode Mode => inner.Mode;

    public DisplayId Display => inner.Display;

    public bool IsTextInputActive => inner.IsTextInputActive;

    public bool IsRelativeMouseMode => inner.IsRelativeMouseMode;

    public IVulkanSurfaceSource? VulkanSurface => inner.VulkanSurface;

    public Result SetTitle(string title) => inner.SetTitle(title);

    public Result SetContentSize(WindowSize contentSize) => inner.SetContentSize(contentSize);

    public Result SetMode(WindowMode mode) => inner.SetMode(mode);

    public Result SetExclusiveFullscreen(DisplayMode mode) => inner.SetExclusiveFullscreen(mode);

    public Result StartTextInput() => inner.StartTextInput();

    public Result StopTextInput() => inner.StopTextInput();

    public Result SetRelativeMouseMode(bool enabled) => inner.SetRelativeMouseMode(enabled);

    public void Dispose()
    {
        harness.Journal.Add($"dispose window, device {harness.DeviceState()}");
        inner.Dispose();
    }
}

/// <summary>A game that journals its callbacks, records the context, and runs an action at initialisation.</summary>
internal sealed class GraphicsGame(GraphicsHarness harness, params IEngineModule[] modules) : IGame
{
    public Func<EngineContext, Result>? OnInitialize { get; init; }

    public void ConfigureModules(ModuleRegistry registry)
    {
        harness.Journal.Add("configure modules");
        foreach (IEngineModule module in modules)
        {
            registry.Add(module);
        }
    }

    public Result Initialize(EngineContext context)
    {
        harness.Context = context;
        harness.Journal.Add($"initialize, device {(context.Graphics is null ? "none" : "live")}, swapchain {(context.Swapchain.IsNull ? "none" : "live")}");
        return OnInitialize?.Invoke(context) ?? Result.Success;
    }

    public void Shutdown(EngineContext context) => harness.Journal.Add("shutdown");
}
