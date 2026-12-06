using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;

namespace BrutalEngine.TestUtilities;

/// <summary>
/// Runs the real <see cref="GameHost.Execute(IGame, EngineOptions)"/> over a <see cref="FakePlatform"/>, its
/// <see cref="ManualTimeProvider"/> clock and, optionally, a fake graphics backend, so a test runs a whole game
/// deterministically in a few lines (docs/design/runtime.md section 8).
/// </summary>
/// <remarks>
/// <para>
/// <b>Which setting wins.</b> <see cref="Run(IGame, int)"/> replaces <see cref="EngineOptions.FrameLimit"/> with its frame
/// count and <see cref="EngineOptions.Backends"/> with the host's own, whatever <see cref="HeadlessHostOptions.Engine"/>
/// holds: <see cref="HostBackends.CreatePlatform"/> returns <see cref="Platform"/>, <see cref="HostBackends.Graphics"/> is
/// <see cref="HeadlessHostOptions.Graphics"/>, and <see cref="HostBackends.ShowFatalError"/> records the box in
/// <see cref="FakePlatform.MessageBoxes"/>. With <see cref="HeadlessHostOptions.Graphics"/> <see langword="null"/> the
/// runs are <see cref="HeadlessMode.NoSurface"/>; with a backend they keep <see cref="EngineOptions.Headless"/>, which the
/// fake platform only reports. The platform's mode is fixed when the host is created, so a <c>--headless</c> or
/// <c>--no-graphics</c> in <see cref="EngineOptions.CommandLine"/> doesn't change what it reports: set
/// <see cref="EngineOptions.Headless"/> instead.
/// </para>
/// <para>
/// <b>Time.</b> <see cref="Time"/> is the platform's clock. When the run has a surface, each event pump advances it by
/// <see cref="HeadlessHostOptions.FrameTime"/>; without one the pump leaves it alone and each wait for events advances it by
/// the wait's timeout and returns at once, so pacing costs no real time. Tests can advance it themselves too.
/// </para>
/// <para>
/// <b>Fatal errors</b> follow the host's message-box rule: a box is recorded in <see cref="FakePlatform.MessageBoxes"/>
/// only when the host would show one (the run isn't headless and the <c>CI</c> environment variable is empty), and never
/// reaches the OS.
/// </para>
/// <para>
/// <b>The platform</b> outlives the runs, so a test reads what it recorded after <see cref="Run(IGame, int)"/> returns.
/// The host's shutdown disposes the windows the run left, as the real platform's disposal does, but not the platform:
/// <see cref="Dispose"/> does, deleting its temporary directories. Each run starts the engine again over the same platform
/// and clock, and the recorded calls accumulate.
/// </para>
/// <para>
/// <b>Threads.</b> The thread that creates the host is its platform's main thread: run and dispose it there, or the
/// platform throws <see cref="WrongThreadException"/>. Hosts share no state, so hosts on different threads run in
/// parallel; none takes the host's one-run-per-process count of the default SDL platform. Creating a host and each run
/// allocate.
/// </para>
/// </remarks>
public sealed class HeadlessHost : IDisposable
{
    private readonly HeadlessHostOptions _options;
    private readonly HostPlatform _hostPlatform;
    private bool _disposed;

    /// <summary>Creates the host and its fake platform; the calling thread becomes the platform's main thread.</summary>
    /// <param name="options">The engine options the runs start from, the graphics backend and the frame time.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/>' engine options are <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="options"/>' frame time is negative, or, with a graphics backend, its engine options' headless mode
    /// isn't a <see cref="HeadlessMode"/> value.
    /// </exception>
    /// <exception cref="IOException">The platform's temporary directories can't be created.</exception>
    public HeadlessHost(HeadlessHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Engine is null)
        {
            throw new ArgumentException("HeadlessHostOptions.Engine must not be null.", nameof(options));
        }

        if (options.FrameTime < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.FrameTime, "HeadlessHostOptions.FrameTime must not be negative.");
        }

        _options = options;
        HeadlessMode headless = options.Graphics is null ? HeadlessMode.NoSurface : options.Engine.Headless;
        Platform = new FakePlatform(new FakePlatformOptions { Headless = headless });
        Platform.PumpAdvance = headless == HeadlessMode.NoSurface ? TimeSpan.Zero : options.FrameTime;
        Time = Platform.Clock;
        _hostPlatform = new HostPlatform(Platform);
    }

    /// <summary>
    /// The fake platform every run uses: script its events and windows before a run, read its recorded calls after.
    /// Disposed by <see cref="Dispose"/>; reading the property itself is safe on any thread.
    /// </summary>
    public FakePlatform Platform { get; }

    /// <summary>The platform's clock (<see cref="FakePlatform.Clock"/>); reading the property is safe on any thread, also after <see cref="Dispose"/>.</summary>
    public ManualTimeProvider Time { get; }

    /// <summary>Creates a <typeparamref name="TGame"/> and runs it for <paramref name="frames"/> frames (<see cref="Run(IGame, int)"/>).</summary>
    /// <typeparam name="TGame">The game type, created with its parameterless constructor.</typeparam>
    /// <param name="frames">The run's frame limit, from 1.</param>
    /// <returns>The host's result.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frames"/> is below 1, or as for <see cref="GameHost.Execute(IGame, EngineOptions)"/>.</exception>
    /// <exception cref="ArgumentException">As for <see cref="GameHost.Execute(IGame, EngineOptions)"/>.</exception>
    /// <exception cref="ObjectDisposedException">The host has been disposed.</exception>
    public HostRunResult Run<TGame>(int frames)
        where TGame : IGame, new() => Run(new TGame(), frames);

    /// <summary>
    /// Runs <paramref name="game"/> with <see cref="GameHost.Execute(IGame, EngineOptions)"/> on the calling thread, over
    /// <see cref="HeadlessHostOptions.Engine"/> with the frame limit and backends replaced (see the class remarks).
    /// </summary>
    /// <param name="game">The game. Not owned.</param>
    /// <param name="frames">The run's frame limit, from 1: the run ends after that many frames, or sooner if an exit is requested.</param>
    /// <returns>The host's result, unchanged.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="game"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frames"/> is below 1, or as for <see cref="GameHost.Execute(IGame, EngineOptions)"/>.</exception>
    /// <exception cref="ArgumentException">An engine option breaks its rule, as for <see cref="GameHost.Execute(IGame, EngineOptions)"/>.</exception>
    /// <exception cref="ObjectDisposedException">The host has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the one that created the host.</exception>
    /// <remarks>An exception from the game, a module or the engine propagates unchanged, as from the host itself.</remarks>
    public HostRunResult Run(IGame game, int frames)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentOutOfRangeException.ThrowIfLessThan(frames, 1);
        EngineOptions engine = _options.Engine;
        return GameHost.Execute(game, engine with
        {
            FrameLimit = frames,
            Headless = _options.Graphics is null ? HeadlessMode.NoSurface : engine.Headless,
            Backends = new HostBackends
            {
                CreatePlatform = _ => new Result<IPlatform>(_hostPlatform),
                Graphics = _options.Graphics,
                ShowFatalError = _hostPlatform.ShowFatalError,
            },
        });
    }

    /// <summary>Disposes the platform, deleting its temporary directories; a second call does nothing.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the one that created the host.</exception>
    /// <exception cref="IOException">A file in the platform's folder is still open (Windows). The host is disposed anyway.</exception>
    public void Dispose()
    {
        try
        {
            Platform.Dispose();
            _disposed = true;
        }
        catch (IOException)
        {
            _disposed = true;
            throw;
        }
    }

    /// <summary>
    /// The <see cref="IPlatform"/> a run gets: the fake platform, except that the host's disposal at shutdown disposes the
    /// windows the run left (as the real platform does) and keeps the platform, so the test can still read it.
    /// </summary>
    private sealed class HostPlatform(FakePlatform inner) : IPlatform
    {
        public string BackendName => inner.BackendName;

        public string VideoDriver => inner.VideoDriver;

        public HeadlessMode Headless => inner.Headless;

        public TimeProvider Clock => inner.Clock;

        public string BaseDirectory => inner.BaseDirectory;

        public PlatformEventBatch Events => inner.Events;

        public IReadOnlyList<DisplayInfo> Displays => inner.Displays;

        // The fatal-error box with no live platform: recorded like any message box, never shown.
        public bool ShowFatalError(string title, string message) =>
            inner.ShowMessageBox(new MessageBoxRequest(MessageBoxKind.Error, title, message)).IsSuccess;

        public Result<string> GetUserDataDirectory() => inner.GetUserDataDirectory();

        public Result<IWindow> CreateWindow(WindowOptions options) => inner.CreateWindow(options);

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
            foreach (FakePlatformWindow window in inner.Windows)
            {
                window.Dispose();
            }
        }
    }
}
