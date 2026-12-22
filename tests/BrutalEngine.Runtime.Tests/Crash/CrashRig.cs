using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Tests.Rendering;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Tests.Crash;

/// <summary>
/// Runs the real host with a window and the fake graphics backend (<see cref="GraphicsHarness"/>), with the crash
/// path's outputs captured: standard error (a <see cref="StringWriter"/> unless set), the <c>CI</c> variable the message-box rule
/// reads, every message box the platform was asked for, and the other-thread handler's registration. A throw point
/// calls <see cref="MarkThrow"/> first, so a row can assert that nothing reached the journal or the backend after it.
/// </summary>
internal sealed class CrashRig : IDisposable
{
    public CrashRig(Action<FakePlatform>? setup = null) => Harness = new GraphicsHarness { Setup = setup };

    public GraphicsHarness Harness { get; }

    public TextWriter StandardError { get; init; } = new StringWriter();

    // The CI variable's value for the run's message-box rule; null: not set.
    public string? Ci { get; init; }

    // What the platform reports as its headless mode; null: the fake platform's own (None).
    public HeadlessMode? PlatformHeadless { get; init; }

    // Thrown by the platform's ShowMessageBox and by its Dispose instead of their work.
    public Exception? BoxThrows { get; init; }

    public Exception? DisposeThrows { get; init; }

    // Run when the platform is asked for a box, before it records it.
    public Action? OnBox { get; set; }

    // The handlers the run registered and removed, in order.
    public List<UnhandledExceptionEventHandler> Added { get; } = [];

    public List<UnhandledExceptionEventHandler> Removed { get; } = [];

    // How many handlers were registered when the platform factory ran.
    public int AddedAtPlatform { get; private set; } = -1;

    // The boxes ShowFatalError was asked for ("title|message").
    public List<string> FatalErrorBoxes { get; } = [];

    // The journal length and the backend's call count when a throw point threw; null until one did.
    public (int Journal, int Calls)? AtThrow { get; private set; }

    // The crash folder of the platform's user data directory, once the platform exists.
    public string? CrashFolder => Harness.Platform is { } platform ? Path.Join(platform.GetUserDataDirectory().Value, CrashReportStoreNames.Folder) : null;

    public FakePlatform Platform => Harness.Platform!;

    // Options for a run of three frames with a window, the fake backend, a ShowFatalError that records and the splash
    // off, changed further by configure.
    public EngineOptions Options(Func<EngineOptions, EngineOptions>? configure = null) => Harness.Options(options =>
    {
        options = options with { FrameLimit = 3, Backends = options.Backends with { ShowFatalError = RecordFatalError } };
        return configure is null ? options : configure(options);
    });

    // A run through HostRun with the rig's standard error, CI variable and handler registration.
    public (HostRunResult Result, HostRun Run) Execute(IGame game, EngineOptions options)
    {
        FatalErrorReporter boxes = new(
            options,
            name => name == FatalErrorReporter.CiVariable ? Ci : null,
            (_, _) => throw new InvalidOperationException("SDL's fatal-error box is never asked for: the platform is custom."));
        HostRun run = new(game, options, (platformOptions, _) => CreatePlatform(platformOptions), Harness.CreateBackend, boxes)
        {
            StandardError = StandardError,
            AddUnhandledExceptionHandler = Added.Add,
            RemoveUnhandledExceptionHandler = Removed.Add,
        };
        return (run.Run(), run);
    }

    public void MarkThrow() => AtThrow = (Harness.Journal.Count, BackendCalls);

    public int BackendCalls => Harness.Backend.LastDevice?.Calls.Count ?? 0;

    // The reports in the crash folder, oldest name first, read while the platform is alive.
    public List<(string Path, string Text)> Reports() =>
        CrashFolder is not null && Directory.Exists(CrashFolder)
            ? [.. Directory.GetFiles(CrashFolder).Order(StringComparer.Ordinal).Select(file => (file, File.ReadAllText(file)))]
            : [];

    public List<string> ErrorLines() =>
        [.. (StandardError.ToString() ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r'))];

    public List<string> Boxes() => [.. Platform.MessageBoxes.Select(box => $"{box.Kind} {box.Title}|{box.Message}")];

    public string LoggerState()
    {
        try
        {
            Harness.PlatformOptions!.Logger!.Flush();
            return "alive";
        }
        catch (ObjectDisposedException)
        {
            return "disposed";
        }
    }

    // Disposes what a crash abandoned (the world the game saw), then the platform.
    public void Dispose()
    {
        try
        {
            Harness.Context?.World.Dispose();
        }
        finally
        {
            Harness.Dispose();
        }
    }

    private bool RecordFatalError(string title, string message)
    {
        OnBox?.Invoke();
        FatalErrorBoxes.Add(title + "|" + message);
        return true;
    }

    private Result<IPlatform> CreatePlatform(PlatformOptions options)
    {
        AddedAtPlatform = Added.Count;
        Result<IPlatform> created = Harness.CreatePlatform(options);
        return new BoxPlatform(created.Value, this);
    }

    /// <summary>
    /// The journalled platform, with the rig's headless mode, box hook and throws. Like the SDL platform's, its clock
    /// throws <see cref="ObjectDisposedException"/> once <see cref="Dispose"/> has been called, also when it throws.
    /// </summary>
    private sealed class BoxPlatform(IPlatform inner, CrashRig rig) : IPlatform
    {
        private bool _disposed;

        public string BackendName => inner.BackendName;

        public string VideoDriver => inner.VideoDriver;

        public HeadlessMode Headless => rig.PlatformHeadless ?? inner.Headless;

        public TimeProvider Clock => _disposed ? throw new ObjectDisposedException(nameof(BoxPlatform)) : inner.Clock;

        public string BaseDirectory => inner.BaseDirectory;

        public PlatformEventBatch Events => inner.Events;

        public IReadOnlyList<DisplayInfo> Displays => inner.Displays;

        public IReadOnlyList<GamepadInfo> Gamepads => inner.Gamepads;

        public Result RumbleGamepad(GamepadId gamepad, GamepadRumble rumble) => inner.RumbleGamepad(gamepad, rumble);

        public Result ShowMessageBox(MessageBoxRequest request)
        {
            rig.OnBox?.Invoke();
            return rig.BoxThrows is { } thrown ? throw thrown : inner.ShowMessageBox(request);
        }

        public Result<string> GetUserDataDirectory() => inner.GetUserDataDirectory();

        public PlatformEventBatch PumpEvents() => inner.PumpEvents();

        public bool WaitForEvents(TimeSpan timeout) => inner.WaitForEvents(timeout);

        public Result<IWindow> CreateWindow(WindowOptions options) => inner.CreateWindow(options);

        public Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display) => inner.GetFullscreenModes(display);

        public Result<string> GetClipboardText() => inner.GetClipboardText();

        public Result SetClipboardText(string text) => inner.SetClipboardText(text);

        public Result SetCursor(SystemCursor cursor) => inner.SetCursor(cursor);

        public Result SetCursorVisible(bool visible) => inner.SetCursorVisible(visible);

        public void Dispose()
        {
            _disposed = true;
            if (rig.DisposeThrows is { } thrown)
            {
                rig.MarkThrow();
                throw thrown;
            }

            inner.Dispose();
        }
    }
}

/// <summary>
/// A game for the crash rows: journals its callbacks like <see cref="GraphicsGame"/>, records the context, and throws
/// from <see cref="Initialize"/>, from an <c>Update</c> system at a given run, or from <see cref="Shutdown"/>.
/// </summary>
internal sealed class CrashGame(CrashRig rig, params IEngineModule[] modules) : IGame
{
    public Exception? InitializeThrows { get; init; }

    public Exception? ShutdownThrows { get; init; }

    // The Update system throws this at its UpdateThrowsAt-th run (from 1).
    public Exception? UpdateThrows { get; init; }

    public int UpdateThrowsAt { get; init; } = 2;

    public Result InitializeResult { get; init; } = Result.Success;

    public Action<EngineContext>? OnInitialize { get; init; }

    public void ConfigureModules(ModuleRegistry registry)
    {
        rig.Harness.Journal.Add("configure modules");
        foreach (IEngineModule module in modules)
        {
            registry.Add(module);
        }
    }

    public Result Initialize(EngineContext context)
    {
        rig.Harness.Context = context;
        rig.Harness.Journal.Add("initialize");
        if (UpdateThrows is { } thrown)
        {
            int runs = 0;
            context.World.Schedules[ScheduleLabel.Update].Add(
                new ThrowingSystem(() =>
                {
                    if (++runs == UpdateThrowsAt)
                    {
                        rig.MarkThrow();
                        throw thrown;
                    }
                }),
                new SystemOptions { Name = "throwing" });
        }

        OnInitialize?.Invoke(context);
        if (InitializeThrows is { } initializeThrown)
        {
            rig.MarkThrow();
            throw initializeThrown;
        }

        return InitializeResult;
    }

    public void Shutdown(EngineContext context)
    {
        rig.Harness.Journal.Add("shutdown");
        if (ShutdownThrows is { } thrown)
        {
            rig.MarkThrow();
            throw thrown;
        }
    }

    private sealed class ThrowingSystem(Action run) : ISystem
    {
        public void Configure(SystemBuilder builder)
        {
        }

        public void Run(in SystemContext context) => run();
    }
}

/// <summary>The crash folder's name, as the tests spell it (a literal, so a renamed folder fails here).</summary>
internal static class CrashReportStoreNames
{
    public const string Folder = "crashes";
}
